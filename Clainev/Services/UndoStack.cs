using System.IO;

namespace Clainev.Services;

/// <summary>
/// One snapshot = the whole desktop state before one AI request.
/// Undo puts every piece back, so one click undoes everything the AI did for that message.
/// </summary>
public sealed class DesktopSnapshot
{
    public byte[]? VariablesInc { get; init; }
    public byte[]? RainmeterIni { get; init; }   // holds which widgets are on + their positions
    public string WallpaperPath { get; init; } = "";
    public bool IconsVisible { get; init; }

    public static DesktopSnapshot Capture() => new()
    {
        VariablesInc = File.Exists(AppPaths.VariablesInc) ? File.ReadAllBytes(AppPaths.VariablesInc) : null,
        RainmeterIni = File.Exists(AppPaths.RainmeterIni) ? File.ReadAllBytes(AppPaths.RainmeterIni) : null,
        WallpaperPath = Wallpaper.GetCurrent(),
        IconsVisible = DesktopIcons.AreVisible(),
    };

    public void Restore()
    {
        if (VariablesInc is not null) File.WriteAllBytes(AppPaths.VariablesInc, VariablesInc);
        if (RainmeterIni is not null) File.WriteAllBytes(AppPaths.RainmeterIni, RainmeterIni);
        if (!string.IsNullOrEmpty(WallpaperPath)
            && !string.Equals(WallpaperPath, Wallpaper.GetCurrent(), StringComparison.OrdinalIgnoreCase))
            Wallpaper.SetFile(WallpaperPath);
        DesktopIcons.SetVisible(IconsVisible);
        Rainmeter.RefreshApp(); // re-reads Rainmeter.ini + all skins
    }
}

public sealed class UndoStack
{
    private const int MaxSteps = 30;
    private readonly List<DesktopSnapshot> _steps = new();

    public int Count => _steps.Count;

    public void Push(DesktopSnapshot s)
    {
        _steps.Add(s);
        if (_steps.Count > MaxSteps) _steps.RemoveAt(0);
    }

    public bool Undo()
    {
        if (_steps.Count == 0) return false;
        var last = _steps[^1];
        _steps.RemoveAt(_steps.Count - 1);
        last.Restore();
        return true;
    }
}
