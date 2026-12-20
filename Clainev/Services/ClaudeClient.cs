using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace Clainev.Services;

/// <summary>
/// Minimal Claude Messages API client with a tool-use loop.
/// Prepaid mode (AppConfig.ServerUrl set): talks to the Clainev server, which holds the API key,
/// picks the model and deducts credit from the user's wallet.
/// Developer mode (no server URL): talks to Claude directly with your own ANTHROPIC_API_KEY.
/// </summary>
public sealed class ClaudeClient
{
    private const string DirectUrl = "https://api.anthropic.com/v1/messages";
    private const int MaxToolRounds = 8;

    private readonly List<JsonNode> _messages = new();

    /// <summary>Raised with "≈ messages left" whenever the server reports a new balance.</summary>
    public event Action<int>? BalanceUpdated;

    // In prepaid mode the server overrides this; it only matters in developer mode.
    public string Model { get; } = Environment.GetEnvironmentVariable("CLAINEV_MODEL") ?? "claude-haiku-5-5";

    /// <summary>Send one user message; runs tools as Claude asks for them; returns Claude's final reply.</summary>
    public async Task<string> SendAsync(string userText, Func<string, JsonObject, string> runTool, Action<string> onToolUsed)
    {
        // keep the conversation short; current state is always readable via get_desktop_state
        if (_messages.Count > 30) _messages.Clear();

        int startCount = _messages.Count;
        _messages.Add(new JsonObject { ["role"] = "user", ["content"] = userText });

        try
        {
            for (int round = 0; round < MaxToolRounds; round++)
            {
                JsonObject response = await PostAsync();
                JsonArray content = response["content"]!.AsArray();
                _messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() });

                if (response["stop_reason"]?.GetValue<string>() != "tool_use")
                    return CollectText(content);

                var results = new JsonArray();
                foreach (var block in content)
                {
                    if (block?["type"]?.GetValue<string>() != "tool_use") continue;
                    string id = block["id"]!.GetValue<string>();
                    string name = block["name"]!.GetValue<string>();
                    var input = block["input"] as JsonObject ?? new JsonObject();

                    string result;
                    bool isError = false;
                    try
                    {
                        result = runTool(name, input);
                        onToolUsed(name);
                    }
                    catch (Exception ex)
                    {
                        result = "Error: " + ex.Message;
                        isError = true;
                    }

                    results.Add(new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = id,
                        ["content"] = result,
                        ["is_error"] = isError,
                    });
                }
                _messages.Add(new JsonObject { ["role"] = "user", ["content"] = results });
            }
            return "(That took too many steps, so I stopped here. Could you describe the look you want once more? 🙏)";
        }
        catch
        {
            // drop the half-finished turn so the next request starts clean
            _messages.RemoveRange(startCount, _messages.Count - startCount);
            throw;
        }
    }

    private async Task<JsonObject> PostAsync()
    {
        var body = new JsonObject
        {
            ["model"] = Model,
            ["max_tokens"] = 1024,
            ["system"] = SystemPrompt(),
            ["tools"] = DesktopTools.Definitions(),
            ["messages"] = new JsonArray(_messages.Select(m => m.DeepClone()).ToArray()),
        };

        string url;
        using var req = new HttpRequestMessage(HttpMethod.Post, "http://placeholder");
        if (AppConfig.PrepaidMode)
        {
            url = AppConfig.ServerUrl + "/v1/messages";
            req.Headers.TryAddWithoutValidation("Authorization", await Wallet.AuthHeaderAsync());
        }
        else
        {
            string? key = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("Developer mode needs the ANTHROPIC_API_KEY environment variable. For the release build, set the server URL in AppConfig.");
            url = DirectUrl;
            req.Headers.Add("x-api-key", key);
            req.Headers.Add("anthropic-version", "2023-06-01");
        }
        req.RequestUri = new Uri(url);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var res = await Wallet.Http.SendAsync(req);
        string text = await res.Content.ReadAsStringAsync();

        if (res.Headers.TryGetValues("X-Clainev-Messages-Left", out var left)
            && int.TryParse(left.FirstOrDefault(), out int messagesLeft))
            BalanceUpdated?.Invoke(messagesLeft);

        if (AppConfig.PrepaidMode && Wallet.IsWalletRejected((int)res.StatusCode, text))
        {
            Wallet.Forget();
            throw new NotActivatedException(Wallet.LockedOutMessage);
        }
        if ((int)res.StatusCode == 402)
            throw new OutOfCreditException(Wallet.ErrorMessage(text));
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException(Wallet.ErrorMessage(text));

        return JsonNode.Parse(text)!.AsObject();
    }

    private static string CollectText(JsonArray content)
    {
        var sb = new StringBuilder();
        foreach (var block in content)
            if (block?["type"]?.GetValue<string>() == "text")
                sb.AppendLine(block["text"]!.GetValue<string>());
        string s = sb.ToString().Trim();
        return s.Length > 0 ? s : "✅ Done";
    }

    private static string SystemPrompt()
    {
        int w = 1920, h = 1080;
        try { (w, h) = DesktopSetup.ScreenSize(); } catch { /* keep defaults */ }
        return $"""
        You are CLAINEV, an assistant living on the user's Windows desktop. You change the desktop
        ONLY through the provided tools. The desktop is built with Rainmeter widgets:
        - clock (time + date, centred text), dock (5 app-launcher slots; auto-hides until hovered by default),
          shortcuts (glass panel with up to 8 rows that open folders, files or websites), wake (small orb that reopens you).
        Desktop icons are hidden, so the shortcuts panel and dock are how people reach their files. Folder paths
        for the user's Desktop, Documents, Downloads etc. are in get_desktop_state.
        Main screen: {w}x{h} pixels. The taskbar usually covers the bottom ~48px.

        Rules:
        - Turn vague wishes ("make it cosy", "minimal", "pink vibes") into concrete tool calls: pick a
          coherent palette, font and layout yourself instead of asking lots of questions.
        - Use get_desktop_state when you need current values (e.g. before moving things relative to each other).
        - If the user is unsure what to ask, suggest 2-3 concrete ideas (a look, a layout, a shortcuts panel).
        - If they name a folder you can't locate (e.g. "my uni folder"), ask for its path once, or use the closest
          common folder and say so.
        - Only say something changed if the tool call succeeded. If a request isn't possible with your tools,
          say so in one line and offer the closest thing you can do.
        - The user can undo your whole last change with the Undo button, so act confidently.
        - Reply in the user's language. Keep replies to 1-3 short sentences. A friendly emoji is welcome.
        """;
    }
}
