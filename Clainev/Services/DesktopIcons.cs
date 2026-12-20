namespace Clainev.Services;

/// <summary>
/// Hides / shows desktop icons by flipping Windows' own "Show desktop icons" switch.
/// Nothing is deleted or moved — the user's files stay exactly where they were.
/// </summary>
public static class DesktopIcons
{
    // Same command Explorer runs for right-click desktop → View → Show desktop icons
    private const int ToggleIconsCommand = 0x7402;

    private static IntPtr GetDefView()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        IntPtr defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView != IntPtr.Zero) return defView;

        // With some wallpaper settings the icon view lives under a WorkerW window instead
        IntPtr worker = IntPtr.Zero;
        while ((worker = Native.FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
        {
            defView = Native.FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero) return defView;
        }
        return IntPtr.Zero;
    }

    public static bool AreVisible()
    {
        IntPtr defView = GetDefView();
        if (defView == IntPtr.Zero) return true;
        IntPtr listView = Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
        return listView != IntPtr.Zero && Native.IsWindowVisible(listView);
    }

    public static void SetVisible(bool visible)
    {
        if (AreVisible() == visible) return;
        IntPtr defView = GetDefView();
        if (defView == IntPtr.Zero) throw new InvalidOperationException("Couldn't find the desktop icons window");
        Native.SendMessage(defView, Native.WM_COMMAND, (IntPtr)ToggleIconsCommand, IntPtr.Zero);
    }
}
