using System.IO;
using System.Text.Json;

namespace Clainev.Services;

/// <summary>What the desktop looked like before Clainev touched it — used by "Restore & quit".</summary>
public sealed class OriginalState
{
    public bool IconsVisible { get; set; } = true;
    public string Wallpaper { get; set; } = "";
}

public static class DesktopSetup
{
    /// <summary>Runs on every launch: install skins (first time), start Rainmeter, show the layout, hide icons.</summary>
    public static void Run()
    {
        // 1. Remember the user's original desktop (only the very first time)
        if (!File.Exists(AppPaths.StateFile))
        {
            var original = new OriginalState
            {
                IconsVisible = DesktopIcons.AreVisible(),
                Wallpaper = Wallpaper.GetCurrent(),
            };
            File.WriteAllText(AppPaths.StateFile, JsonSerializer.Serialize(original));
        }

        // 2. Copy our skins into Rainmeter's Skins folder. Skin files are refreshed on every launch
        //    (so app updates reach users); the user's Variables.inc (their look, dock apps) is kept,
        //    and any NEW settings from this version are added to it with their defaults.
        bool firstInstall = !Directory.Exists(AppPaths.OurSkinDir);
        CopyDir(AppPaths.BundledSkinDir, AppPaths.OurSkinDir, keepExisting: AppPaths.VariablesInc);
        AddMissingVariables();

        // The wake orb needs to know where Clainev.exe lives
        Rainmeter.SetVariables(new Dictionary<string, string>
        {
            ["AppPath"] = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Clainev.exe"),
        });

        // 3. Start Rainmeter and make it notice the new skins
        Rainmeter.EnsureRunning();
        Rainmeter.RefreshApp();

        // 4. Turn on the widgets. Widgets Rainmeter has never seen (first install, or added in an
        //    app update) get their default position; the rest keep wherever the user put them.
        string rainmeterIni = File.Exists(AppPaths.RainmeterIni) ? File.ReadAllText(AppPaths.RainmeterIni) : "";
        var newWidgets = Rainmeter.Widgets
            .Where(w => !rainmeterIni.Contains("[" + w.Value.Config + "]", StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Key).ToList();
        foreach (var w in Rainmeter.Widgets.Keys) Rainmeter.Activate(w);

        // 5. Default positions
        if (firstInstall) ApplyDefaultPositions();
        else foreach (var w in newWidgets) ApplyDefaultPosition(w);

        // The wake button must always be reachable: on top of every window, on every launch
        Rainmeter.Bang("!ZPos", "2", Rainmeter.Widgets["wake"].Config);

        // 6. Clear the desktop (hide, never delete)
        DesktopIcons.SetVisible(false);
    }

    public static void ApplyDefaultPositions()
    {
        foreach (var w in Rainmeter.Widgets.Keys) ApplyDefaultPosition(w);
    }

    public static void ApplyDefaultPosition(string widget)
    {
        var (w, h) = ScreenSize();
        switch (widget)
        {
            case "clock": Rainmeter.Move("clock", w / 2 - 300, (int)(h * 0.12)); break;
            case "dock": Rainmeter.Move("dock", w / 2 - 250, h - 170); break;
            case "shortcuts": Rainmeter.Move("shortcuts", 60, (int)(h * 0.30)); break;
            case "wake":
                // docked to the right edge, a bit above the taskbar (the skin keeps itself on the edge and on top)
                Rainmeter.Move("wake", w - 64, h - 200);
                Rainmeter.Bang("!ZPos", "2", Rainmeter.Widgets["wake"].Config);
                break;
        }
    }

    public static (int Width, int Height) ScreenSize() =>
        (Native.GetSystemMetrics(Native.SM_CXSCREEN), Native.GetSystemMetrics(Native.SM_CYSCREEN));

    /// <summary>Put the desktop back the way it was and switch our widgets off.</summary>
    public static void Restore()
    {
        var original = new OriginalState();
        try
        {
            if (File.Exists(AppPaths.StateFile))
                original = JsonSerializer.Deserialize<OriginalState>(File.ReadAllText(AppPaths.StateFile)) ?? original;
        }
        catch { /* use defaults */ }

        try { foreach (var w in Rainmeter.Widgets.Keys) Rainmeter.Deactivate(w); } catch { }
        try { DesktopIcons.SetVisible(original.IconsVisible); } catch { }
        try { if (!string.IsNullOrEmpty(original.Wallpaper)) Wallpaper.SetFile(original.Wallpaper); } catch { }
    }

    private static void CopyDir(string src, string dest, string keepExisting)
    {
        if (!Directory.Exists(src))
            throw new DirectoryNotFoundException("Couldn't find the bundled skins folder: " + src);
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(src))
        {
            string target = Path.Combine(dest, Path.GetFileName(file));
            if (File.Exists(target) && string.Equals(Path.GetFullPath(target), Path.GetFullPath(keepExisting), StringComparison.OrdinalIgnoreCase))
                continue; // never overwrite the user's own settings
            File.Copy(file, target, overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(src))
            CopyDir(dir, Path.Combine(dest, Path.GetFileName(dir)), keepExisting);
    }

    /// <summary>Adds settings that are new in this app version to the user's Variables.inc.</summary>
    private static void AddMissingVariables()
    {
        string bundled = Path.Combine(AppPaths.BundledSkinDir, "@Resources", "Variables.inc");
        if (!File.Exists(bundled)) return;
        var current = Rainmeter.ReadVariables();
        var missing = new Dictionary<string, string>();
        foreach (var line in File.ReadAllLines(bundled))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0 || line.TrimStart().StartsWith(';') || line.TrimStart().StartsWith('[')) continue;
            string key = line[..eq].Trim();
            if (!current.ContainsKey(key)) missing[key] = line[(eq + 1)..].Trim();
        }
        if (missing.Count > 0) Rainmeter.SetVariables(missing);
    }
}
