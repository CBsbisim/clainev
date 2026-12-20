using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clainev.Services;

/// <summary>
/// The ONLY things Claude is allowed to do to the desktop. Claude picks tools + arguments;
/// this class validates them and does the actual work. Claude never runs arbitrary code.
/// </summary>
public static class DesktopTools
{
    /// <summary>Tools that only read state — they don't create an undo step.</summary>
    public static readonly HashSet<string> ReadOnly = new() { "get_desktop_state" };

    public static JsonArray Definitions() => JsonNode.Parse("""
    [
      {
        "name": "get_desktop_state",
        "description": "Read the current desktop: screen size, theme colours, font, widget list, dock apps, shortcuts, wallpaper, whether desktop icons are visible, and the real paths of the user's common folders (desktop, documents, downloads, pictures, music, videos, home). Call this first when you need current values or a folder path.",
        "input_schema": { "type": "object", "properties": {} }
      },
      {
        "name": "set_theme",
        "description": "Change the look of all widgets. Only include the fields you want to change.",
        "input_schema": {
          "type": "object",
          "properties": {
            "accent_color": { "type": "string", "description": "Hex colour like #FF8CC8 (dates, dock highlights, wake orb)" },
            "text_color":   { "type": "string", "description": "Hex colour like #FFFFFF, optional alpha #FFFFFFCC" },
            "font_face":    { "type": "string", "description": "A font installed on Windows, e.g. Segoe UI, Bahnschrift, Georgia, Microsoft YaHei" },
            "clock_size":   { "type": "integer", "minimum": 24, "maximum": 200, "description": "Clock font size in pt" }
          }
        }
      },
      {
        "name": "show_widget",
        "description": "Show or hide a widget.",
        "input_schema": {
          "type": "object",
          "properties": {
            "widget":  { "type": "string", "enum": ["clock", "dock", "shortcuts"] },
            "visible": { "type": "boolean" }
          },
          "required": ["widget", "visible"]
        }
      },
      {
        "name": "set_shortcuts",
        "description": "Fill the Shortcuts panel: a glass card on the desktop with up to 8 clickable rows. Each row opens a folder, file, website or shell: link. This REPLACES the whole list, so include the rows to keep. Use real paths from get_desktop_state (or shell:Desktop, shell:Personal, shell:Downloads, shell:My Pictures). Shows the panel if hidden.",
        "input_schema": {
          "type": "object",
          "properties": {
            "title": { "type": "string", "description": "Short panel title, e.g. Shortcuts, Uni, Projects" },
            "items": {
              "type": "array", "maxItems": 8,
              "items": {
                "type": "object",
                "properties": {
                  "label":  { "type": "string", "description": "What the row says, max ~24 characters" },
                  "target": { "type": "string", "description": "Full folder/file path, https:// URL or shell: link" }
                },
                "required": ["label", "target"]
              }
            }
          },
          "required": ["items"]
        }
      },
      {
        "name": "set_dock_autohide",
        "description": "Turn the dock's auto-hide on or off. On: the dock fades almost completely away until the mouse moves over it. Off: always visible. (To remove the dock completely, use show_widget instead.)",
        "input_schema": {
          "type": "object",
          "properties": { "enabled": { "type": "boolean" } },
          "required": ["enabled"]
        }
      },
      {
        "name": "move_widget",
        "description": "Move a widget's top-left corner to screen pixel coordinates (0,0 = top-left of the main screen). Clock is about 600px wide, dock about 500px wide, shortcuts panel 260px wide, wake orb 56px.",
        "input_schema": {
          "type": "object",
          "properties": {
            "widget": { "type": "string", "enum": ["clock", "dock", "shortcuts", "wake"] },
            "x": { "type": "integer" },
            "y": { "type": "integer" }
          },
          "required": ["widget", "x", "y"]
        }
      },
      {
        "name": "set_dock_app",
        "description": "Set one of the 5 dock slots. target can be an .exe name/path (notepad.exe), a URL (https://...), or a Windows shell link (ms-settings:, shell:RecycleBinFolder). Use an empty label to leave the slot blank.",
        "input_schema": {
          "type": "object",
          "properties": {
            "slot":   { "type": "integer", "minimum": 1, "maximum": 5 },
            "label":  { "type": "string", "description": "Short label, max ~10 characters" },
            "target": { "type": "string" }
          },
          "required": ["slot", "label", "target"]
        }
      },
      {
        "name": "set_wallpaper_color",
        "description": "Set the wallpaper to a solid colour, or a vertical gradient if bottom_color is given.",
        "input_schema": {
          "type": "object",
          "properties": {
            "top_color":    { "type": "string", "description": "Hex like #1B1B24" },
            "bottom_color": { "type": "string", "description": "Optional hex for a gradient" }
          },
          "required": ["top_color"]
        }
      },
      {
        "name": "set_wallpaper_file",
        "description": "Set the wallpaper to an image file the user named (full Windows path to .jpg/.png/.bmp).",
        "input_schema": {
          "type": "object",
          "properties": { "path": { "type": "string" } },
          "required": ["path"]
        }
      },
      {
        "name": "set_desktop_icons",
        "description": "Show or hide the normal Windows desktop icons (files are never deleted).",
        "input_schema": {
          "type": "object",
          "properties": { "visible": { "type": "boolean" } },
          "required": ["visible"]
        }
      },
      {
        "name": "reset_layout",
        "description": "Move all widgets back to their default positions.",
        "input_schema": { "type": "object", "properties": {} }
      }
    ]
    """)!.AsArray();

    /// <summary>Runs a tool. Returns a short text result that goes back to Claude.</summary>
    public static string Execute(string name, JsonObject input)
    {
        switch (name)
        {
            case "get_desktop_state":
            {
                var (w, h) = DesktopSetup.ScreenSize();
                var vars = Rainmeter.ReadVariables();
                vars.Remove("AppPath");
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return JsonSerializer.Serialize(new
                {
                    screen = new { width = w, height = h },
                    folders = new
                    {
                        home,
                        desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        downloads = System.IO.Path.Combine(home, "Downloads"),
                        pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                        music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                        videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                    },
                    widgets = Rainmeter.Widgets.Keys,
                    variables = vars,
                    wallpaper = Wallpaper.GetCurrent(),
                    desktop_icons_visible = DesktopIcons.AreVisible(),
                });
            }

            case "set_theme":
            {
                var changes = new Dictionary<string, string>();
                if (Str(input, "accent_color") is { } a) changes["AccentColor"] = ToRainmeterColor(a);
                if (Str(input, "text_color") is { } t) changes["TextColor"] = ToRainmeterColor(t);
                if (Str(input, "font_face") is { } f) changes["FontFace"] = f.Trim();
                if (input["clock_size"] is JsonNode cs) changes["ClockSize"] = Math.Clamp(cs.GetValue<int>(), 24, 200).ToString();
                if (changes.Count == 0) return "Nothing to change.";
                Rainmeter.SetVariables(changes);
                Rainmeter.RefreshAllSkins();
                return "Theme updated: " + string.Join(", ", changes.Keys);
            }

            case "show_widget":
            {
                string widget = RequireWidget(input, allowWake: false);
                bool visible = input["visible"]!.GetValue<bool>();
                if (visible) Rainmeter.Activate(widget); else Rainmeter.Deactivate(widget);
                return $"{widget} is now {(visible ? "shown" : "hidden")}.";
            }

            case "set_shortcuts":
            {
                var items = input["items"] as JsonArray ?? new JsonArray();
                if (items.Count > 8) throw new ArgumentException("The panel holds at most 8 rows.");
                var changes = new Dictionary<string, string>();
                if (Str(input, "title") is { } title && title.Trim().Length > 0)
                    changes["ShortcutsTitle"] = title.Trim().Length > 24 ? title.Trim()[..24] : title.Trim();
                for (int i = 1; i <= 8; i++)
                {
                    var item = i <= items.Count ? items[i - 1] as JsonObject : null;
                    string label = (item is null ? "" : Str(item, "label") ?? "").Trim();
                    string target = (item is null ? "" : Str(item, "target") ?? "").Trim().Replace("\"", "");
                    if (label.Length > 28) label = label[..28];
                    changes[$"Short{i}Label"] = label;
                    changes[$"Short{i}Target"] = target;
                }
                changes["ShortcutsCount"] = items.Count.ToString();
                Rainmeter.SetVariables(changes);
                Rainmeter.Activate("shortcuts");
                Rainmeter.Bang("!Refresh", Rainmeter.Widgets["shortcuts"].Config);
                return $"Shortcuts panel now has {items.Count} rows.";
            }

            case "set_dock_autohide":
            {
                bool on = input["enabled"]!.GetValue<bool>();
                Rainmeter.SetVariables(new Dictionary<string, string> { ["DockAutoHide"] = on ? "1" : "0" });
                Rainmeter.Bang("!Refresh", Rainmeter.Widgets["dock"].Config);
                return on ? "Dock auto-hide is on: it appears when the mouse moves over it." : "Dock auto-hide is off: always visible.";
            }

            case "move_widget":
            {
                string widget = RequireWidget(input, allowWake: true);
                var (w, h) = DesktopSetup.ScreenSize();
                int x = Math.Clamp(input["x"]!.GetValue<int>(), 0, Math.Max(0, w - 40));
                int y = Math.Clamp(input["y"]!.GetValue<int>(), 0, Math.Max(0, h - 40));
                Rainmeter.Move(widget, x, y);
                return $"{widget} moved to ({x},{y}).";
            }

            case "set_dock_app":
            {
                int slot = input["slot"]!.GetValue<int>();
                if (slot < 1 || slot > 5) throw new ArgumentException("slot must be 1-5");
                string label = (Str(input, "label") ?? "").Trim();
                if (label.Length > 12) label = label[..12];
                string target = (Str(input, "target") ?? "").Trim().Replace("\"", "");
                Rainmeter.SetVariables(new Dictionary<string, string>
                {
                    [$"App{slot}Label"] = label,
                    [$"App{slot}Target"] = target,
                });
                Rainmeter.RefreshAllSkins();
                return $"Dock slot {slot} set to '{label}' → {target}.";
            }

            case "set_wallpaper_color":
            {
                string top = Str(input, "top_color") ?? throw new ArgumentException("top_color required");
                string file = Wallpaper.SetColor(top, Str(input, "bottom_color"));
                return "Wallpaper set: " + file;
            }

            case "set_wallpaper_file":
            {
                string path = Str(input, "path") ?? throw new ArgumentException("path required");
                Wallpaper.SetFile(path);
                return "Wallpaper set: " + path;
            }

            case "set_desktop_icons":
            {
                bool visible = input["visible"]!.GetValue<bool>();
                DesktopIcons.SetVisible(visible);
                return $"Desktop icons {(visible ? "shown" : "hidden")}.";
            }

            case "reset_layout":
                DesktopSetup.ApplyDefaultPositions();
                return "Widgets moved back to default positions.";

            default:
                throw new ArgumentException("Unknown tool: " + name);
        }
    }

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonNode n && n.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null;

    private static string RequireWidget(JsonObject input, bool allowWake)
    {
        string w = Str(input, "widget") ?? throw new ArgumentException("widget required");
        if (!Rainmeter.Widgets.ContainsKey(w) || (!allowWake && w == "wake"))
            throw new ArgumentException("Unknown or protected widget: " + w);
        return w;
    }

    /// <summary>#RRGGBB / #RRGGBBAA → Rainmeter's hex format (no #). Validates first.</summary>
    private static string ToRainmeterColor(string hex)
    {
        Wallpaper.ParseHex(hex); // throws on bad input
        return hex.Trim().TrimStart('#').ToUpperInvariant();
    }
}
