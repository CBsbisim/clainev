using System.IO;

namespace Clainev.Services;

public static class AppPaths
{
    /// <summary>%LOCALAPPDATA%\Clainev — state, generated wallpapers.</summary>
    public static string DataDir
    {
        get
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clainev");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string StateFile => Path.Combine(DataDir, "state.json");

    /// <summary>%APPDATA%\Rainmeter\Rainmeter.ini — Rainmeter's own settings (active skins, positions).</summary>
    public static string RainmeterIni =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rainmeter", "Rainmeter.ini");

    /// <summary>Rainmeter's skins folder (reads SkinPath from Rainmeter.ini, falls back to Documents\Rainmeter\Skins).</summary>
    public static string SkinsRoot
    {
        get
        {
            try
            {
                if (File.Exists(RainmeterIni))
                {
                    foreach (string line in File.ReadAllLines(RainmeterIni))
                    {
                        if (line.StartsWith("SkinPath=", StringComparison.OrdinalIgnoreCase))
                        {
                            string p = line["SkinPath=".Length..].Trim();
                            if (p.Length > 0) return p.TrimEnd('\\');
                        }
                    }
                }
            }
            catch { /* fall through to default */ }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rainmeter", "Skins");
        }
    }

    public static string OurSkinDir => Path.Combine(SkinsRoot, "Clainev");

    /// <summary>Shared look-and-feel variables every Clainev skin includes.</summary>
    public static string VariablesInc => Path.Combine(OurSkinDir, "@Resources", "Variables.inc");

    /// <summary>The skins bundled next to Clainev.exe.</summary>
    public static string BundledSkinDir => Path.Combine(AppContext.BaseDirectory, "Skins", "Clainev");
}
