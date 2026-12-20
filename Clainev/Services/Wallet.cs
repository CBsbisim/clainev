using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clainev.Services;

public static class AppConfig
{
    /// <summary>
    /// ⚠️ After deploying the server, paste its URL here (e.g. "https://clainev.yourname.workers.dev").
    /// Can also be overridden with the CLAINEV_SERVER environment variable.
    /// Empty = developer mode: talks to Claude directly with your own ANTHROPIC_API_KEY.
    /// </summary>
    private const string DefaultServerUrl = "https://clainev.clainevofficial.workers.dev";

    public static string ServerUrl =>
        (Environment.GetEnvironmentVariable("CLAINEV_SERVER") ?? DefaultServerUrl).TrimEnd('/');

    public static bool PrepaidMode => ServerUrl.Length > 0;
}

/// <summary>Thrown when this PC has no activated wallet (never activated, or the code was used on another PC).</summary>
public sealed class NotActivatedException : Exception
{
    public NotActivatedException(string message) : base(message) { }
}

/// <summary>Thrown when the wallet has no credit left (server returns HTTP 402).</summary>
public sealed class OutOfCreditException : Exception
{
    public OutOfCreditException(string message) : base(message) { }
}

public sealed class WalletInfo
{
    public string Id { get; set; } = "";
    public string Secret { get; set; } = "";
}

/// <summary>
/// The user's prepaid wallet. Created by entering the activation code from the £1 purchase,
/// then kept in %LOCALAPPDATA%\Clainev\wallet.json. The id is public (used in payment links);
/// the secret never leaves this machine except to authenticate with the Clainev server.
/// </summary>
public static class Wallet
{
    internal static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    private static string FilePath => Path.Combine(AppPaths.DataDir, "wallet.json");
    private static WalletInfo? _cached;

    public static bool IsActivated => _cached is not null || File.Exists(FilePath);

    /// <summary>Where people buy Clainev (£1) and get an activation code.</summary>
    public static string PurchaseUrl => AppConfig.ServerUrl + "/get";

    public static async Task<WalletInfo> GetAsync()
    {
        if (_cached is not null) return _cached;
        if (File.Exists(FilePath))
        {
            var saved = JsonSerializer.Deserialize<WalletInfo>(await File.ReadAllTextAsync(FilePath));
            if (saved is { Id.Length: > 0, Secret.Length: > 0 }) return _cached = saved;
        }
        throw new NotActivatedException("Not activated yet. Please enter the activation code from your purchase.");
    }

    /// <summary>
    /// Looks like CLNV-XXXX-XXXX-XXXX? Spaces, dashes and case don't matter; ASCII only (so a short
    /// Chinese sentence is never mistaken for a code). With requirePrefix the text must start with CLNV.
    /// </summary>
    public static bool LooksLikeCode(string text, bool requirePrefix = false)
    {
        string t = text.Trim().ToUpperInvariant();
        if (t.Any(c => !(c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or ' '))) return false;
        string raw = t.Replace("-", "").Replace(" ", "");
        bool hasPrefix = raw.StartsWith("CLNV");
        if (requirePrefix && !hasPrefix) return false;
        if (hasPrefix) raw = raw[4..];
        return raw.Length == 12;
    }

    /// <summary>Redeems an activation code. Returns ≈ messages available.</summary>
    public static async Task<int> ActivateAsync(string code)
    {
        var payload = new JsonObject { ["code"] = code.Trim() };
        using var res = await Http.PostAsync(AppConfig.ServerUrl + "/v1/activate",
            new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
        string text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException(ErrorMessage(text));

        var node = JsonNode.Parse(text)!;
        var wallet = new WalletInfo
        {
            Id = node["id"]!.GetValue<string>(),
            Secret = node["secret"]!.GetValue<string>(),
        };
        await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(wallet));
        _cached = wallet;
        return node["messages_left"]!.GetValue<int>();
    }

    /// <summary>Called when the server no longer accepts this PC's secret (code re-used on another PC).</summary>
    public static void Forget()
    {
        _cached = null;
        try { File.Delete(FilePath); } catch { /* ignore */ }
    }

    public static async Task<string> AuthHeaderAsync()
    {
        var w = await GetAsync();
        return $"Bearer {w.Id}.{w.Secret}";
    }

    /// <summary>Returns roughly how many messages the balance still covers.</summary>
    public static async Task<int> GetMessagesLeftAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, AppConfig.ServerUrl + "/v1/balance");
        req.Headers.TryAddWithoutValidation("Authorization", await AuthHeaderAsync());
        using var res = await Http.SendAsync(req);
        string text = await res.Content.ReadAsStringAsync();
        if (IsWalletRejected((int)res.StatusCode, text)) { Forget(); throw new NotActivatedException(LockedOutMessage); }
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException("Couldn't check your balance: " + ErrorMessage(text));
        return JsonNode.Parse(text)!["messages_left"]!.GetValue<int>();
    }

    /// <summary>The top-up page for this wallet (opens in the browser).</summary>
    public static async Task<string> TopUpUrlAsync()
    {
        var w = await GetAsync();
        return $"{AppConfig.ServerUrl}/buy?wallet={Uri.EscapeDataString(w.Id)}";
    }

    internal const string LockedOutMessage =
        "This PC was signed out (your code may have been used on another PC). Enter your activation code again to continue. Your balance is safe.";

    /// <summary>
    /// True only when OUR server says this PC's wallet secret is no longer valid (code used on another PC).
    /// Any other error (AI unavailable, network, etc.) must never sign the user out.
    /// </summary>
    internal static bool IsWalletRejected(int status, string body)
    {
        if (status != 401) return false;
        try { return JsonNode.Parse(body)?["error"]?["type"]?.GetValue<string>() == "invalid_wallet"; }
        catch { return false; }
    }

    internal static string ErrorMessage(string body)
    {
        try { return JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>() ?? body; }
        catch { return body; }
    }
}
