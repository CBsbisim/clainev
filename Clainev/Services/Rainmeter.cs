using System.Diagnostics;
using System.IO;
using System.Text;

namespace Clainev.Services;

/// <summary>Talks to Rainmeter by running Rainmeter.exe with "bang" commands.
/// If Rainmeter is already running, the new process just hands the bang to it and exits.</summary>
public static class Rainmeter
{
    /// <summary>Our widgets: short name → (config folder, ini file).</summary>
    public static readonly Dictionary<string, (string Config, string File)> Widgets = new()
    {
        ["clock"] = (@"Clainev\Clock", "Clock.ini"),
        ["dock"]  = (@"Clainev\Dock", "Dock.ini"),
        ["wake"]  = (@"Clainev\Wake", "Wake.ini"),
        ["shortcuts"] = (@"Clainev\Shortcuts", "Shortcuts.ini"),
    };

    public static string ExePath
    {
        get
        {
            string? custom = Environment.GetEnvironmentVariable("CLAINEV_RAINMETER");
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(custom)) candidates.Add(custom);
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Rainmeter", "Rainmeter.exe"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Rainmeter", "Rainmeter.exe"));
            foreach (var c in candidates)
                if (File.Exists(c)) return c;
            throw new FileNotFoundException(
                "Couldn't find Rainmeter.exe. Please install Rainmeter (default: C:\\Program Files\\Rainmeter), " +
                "or set the CLAINEV_RAINMETER environment variable to point at Rainmeter.exe.");
        }
    }

    public static bool IsRunning => Process.GetProcessesByName("Rainmeter").Length > 0;

    public static void EnsureRunning()
    {
        if (IsRunning) return;
        Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = true });
        for (int i = 0; i < 50 && !IsRunning; i++) Thread.Sleep(100);
        Thread.Sleep(1500); // give it a moment to finish loading before we send bangs
    }

    /// <summary>Run one bang, e.g. Bang("!Refresh", "*") or Bang("!Move", "100", "200", @"Clainev\Clock").</summary>
    public static void Bang(string bang, params string[] args)
    {
        var sb = new StringBuilder(bang);
        foreach (var a in args) sb.Append(" \"").Append(a.Replace("\"", "")).Append('"');

        var psi = new ProcessStartInfo(ExePath, sb.ToString())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi);
        p?.WaitForExit(5000);
        Thread.Sleep(150); // let the running instance process it, keeps bangs in order
    }

    public static void Activate(string widget)
    {
        var (config, file) = Widgets[widget];
        Bang("!ActivateConfig", config, file);
    }

    public static void Deactivate(string widget)
    {
        var (config, _) = Widgets[widget];
        Bang("!DeactivateConfig", config);
    }

    public static void Move(string widget, int x, int y)
    {
        var (config, _) = Widgets[widget];
        Bang("!Move", x.ToString(), y.ToString(), config);
    }

    public static void RefreshAllSkins() => Bang("!Refresh", "*");

    /// <summary>Reloads Rainmeter.ini and every skin (needed after editing Rainmeter.ini by hand).</summary>
    public static void RefreshApp()
    {
        Bang("!RefreshApp");
        Thread.Sleep(800);
    }

    // ---------- Variables.inc (shared colours / fonts / dock apps) ----------

    public static Dictionary<string, string> ReadVariables()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(AppPaths.VariablesInc)) return dict;
        foreach (var line in File.ReadAllLines(AppPaths.VariablesInc))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0 || line.TrimStart().StartsWith(';') || line.TrimStart().StartsWith('[')) continue;
            dict[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return dict;
    }

    public static void SetVariables(IDictionary<string, string> values)
    {
        var lines = File.Exists(AppPaths.VariablesInc)
            ? File.ReadAllLines(AppPaths.VariablesInc).ToList()
            : new List<string> { "[Variables]" };

        foreach (var (key, value) in values)
        {
            string clean = value.Replace("\r", "").Replace("\n", " ");
            int idx = lines.FindIndex(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) lines[idx] = $"{key}={clean}";
            else lines.Add($"{key}={clean}");
        }
        // Rainmeter needs UTF-16 LE to show non-English text (e.g. Chinese dock labels) correctly
        File.WriteAllLines(AppPaths.VariablesInc, lines, Encoding.Unicode);
    }
}
