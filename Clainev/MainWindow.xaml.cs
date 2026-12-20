using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Clainev.Services;

namespace Clainev;

public partial class MainWindow : Window
{
    private const int HotkeyId = 1;
    private const uint VK_G = 0x47;

    private readonly ClaudeClient _claude = new();
    private readonly UndoStack _undo = new();
    private bool _busy;
    private bool _exiting;

    public MainWindow()
    {
        InitializeComponent();

        if (AppConfig.PrepaidMode)
        {
            WalletGroup.Visibility = Visibility.Visible;
            _claude.BalanceUpdated += left => Dispatcher.Invoke(() => ShowBalance(left));
        }

        if (AppConfig.PrepaidMode && !Wallet.IsActivated)
        {
            ShowNotActivated();
            AddBubble("Hi, I'm CLAINEV ✨\nPaste the activation code from your purchase below (it looks like CLNV-XXXX-XXXX-XXXX).\n" +
                      "No code yet? Click Get a code at the top.", fromUser: false);
        }
        else
        {
            if (AppConfig.PrepaidMode) _ = RefreshBalanceAsync();
            AddBubble(WelcomeText, fromUser: false);
            AddIdeas();
        }
    }

    private const string WelcomeText =
        "Hi, I'm CLAINEV ✨ Just tell me what you want on your desktop. I can:\n" +
        "• restyle everything: colours, fonts, wallpaper\n" +
        "• move, resize or hide the clock, dock and panels\n" +
        "• build a shortcuts panel for your folders, files and websites\n" +
        "• put any app, folder or link in the dock\n" +
        "Not sure where to start? Pick an idea 👇";

    /// <summary>Clickable starter ideas: they show people what's possible.</summary>
    private static readonly string[] Ideas =
    {
        "🗂 A shortcuts panel with my Desktop, Documents and Downloads",
        "🎨 Make it dark, pink and a bit rock-chic",
        "🕰 A huge clock in the top-left corner",
        "🌅 A soft pink-to-purple gradient wallpaper",
        "🎵 Put Spotify and my Documents folder in the dock",
    };

    private void AddIdeas()
    {
        var panel = new WrapPanel { Margin = new Thickness(0, 2, 60, 6) };
        foreach (var idea in Ideas)
        {
            var chip = new Button { Content = idea, Style = (Style)FindResource("ChipButton") };
            chip.Click += (_, _) =>
            {
                if (_busy) return;
                InputBox.Text = idea;
                _ = SendAsync();
            };
            panel.Children.Add(chip);
        }
        Transcript.Children.Add(panel);
        Scroller.ScrollToEnd();
    }

    // ---------- show / hide / hotkey ----------

    public void ShowPanel()
    {
        Show();
        WindowState = WindowState.Normal;
        // A normal (not always-on-top) window: briefly go topmost so it comes to the front when woken,
        // then drop back, so other windows can cover it again once the user clicks them.
        Topmost = true;
        Activate();
        Topmost = false;
        InputBox.Focus();
        if (AppConfig.PrepaidMode && Wallet.IsActivated) _ = RefreshBalanceAsync(); // picks up a top-up made while hidden
    }

    // ---------- prepaid wallet ----------

    private void ShowBalance(int messagesLeft)
    {
        BalanceButton.Content = $"≈ {messagesLeft} left";
        TopUpButton.Content = "＋ Top up";
    }

    private void ShowNotActivated()
    {
        BalanceButton.Content = "Not activated";
        TopUpButton.Content = "Get a code";
    }

    private async Task RefreshBalanceAsync()
    {
        try { ShowBalance(await Wallet.GetMessagesLeftAsync()); }
        catch (NotActivatedException ex) { ShowNotActivated(); AddBubble("🔑 " + ex.Message, fromUser: false); }
        catch { BalanceButton.Content = "? left"; }
    }

    private void Balance_Click(object sender, RoutedEventArgs e)
    {
        if (Wallet.IsActivated) _ = RefreshBalanceAsync();
    }

    private static void OpenInBrowser(string url) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });

    /// <summary>Treats the message as an activation code.</summary>
    private async Task ActivateAsync(string code)
    {
        try
        {
            int left = await Wallet.ActivateAsync(code);
            ShowBalance(left);
            AddBubble($"🎉 You're activated! You have about {left} conversations.\n\n" + WelcomeText, fromUser: false);
            AddIdeas();
        }
        catch (Exception ex)
        {
            AddBubble("⚠️ Activation failed: " + ex.Message, fromUser: false);
        }
    }

    private async void TopUp_Click(object sender, RoutedEventArgs e)
    {
        if (!Wallet.IsActivated)
        {
            OpenInBrowser(Wallet.PurchaseUrl);
            AddBubble("Opened the purchase page in your browser 🛍️ After paying you'll see your activation code. Copy it and paste it here.", fromUser: false);
            return;
        }
        try
        {
            string url = await Wallet.TopUpUrlAsync();
            OpenInBrowser(url);
            AddBubble("Opened the top-up page in your browser 💳 Once you've paid, click your balance at the top to refresh it.", fromUser: false);
        }
        catch (Exception ex)
        {
            AddBubble("⚠️ Couldn't open the top-up page: " + ex.Message, fromUser: false);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
        Native.RegisterHotKey(handle, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT, VK_G);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            if (IsVisible) Hide(); else ShowPanel();
            handled = true;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Alt+F4 just hides the panel; only "Restore & quit" really quits
        if (!_exiting) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Native.UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
        base.OnClosed(e);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Hide();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Hide_Click(object sender, RoutedEventArgs e) => Hide();

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "Restoring your original desktop…";
        DesktopSetup.Restore();
        _exiting = true;
        Application.Current.Shutdown();
    }

    // ---------- chat ----------

    private void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; _ = SendAsync(); }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

    private async Task SendAsync()
    {
        string text = InputBox.Text.Trim();
        if (_busy || text.Length == 0) return;

        SetBusy(true, "Thinking…");
        InputBox.Clear();
        AddBubble(text, fromUser: true);

        // Not activated yet: any code-shaped text is a code. Already activated: only "CLNV-…" (e.g. moving PCs).
        bool isCode = AppConfig.PrepaidMode && Wallet.LooksLikeCode(text, requirePrefix: Wallet.IsActivated);
        if (AppConfig.PrepaidMode && (isCode || !Wallet.IsActivated))
        {
            if (isCode)
            {
                StatusText.Text = "Activating…";
                await ActivateAsync(text);
            }
            else
            {
                AddBubble("Enter your activation code first 🔑 (it looks like CLNV-XXXX-XXXX-XXXX)", fromUser: false);
            }
            SetBusy(false, "");
            return;
        }

        // snapshot BEFORE anything changes → one undo step per message
        DesktopSnapshot before = DesktopSnapshot.Capture();
        bool changed = false;

        try
        {
            string reply = await _claude.SendAsync(
                text,
                runTool: (name, input) =>
                {
                    StatusText.Text = "Working on it: " + name;
                    return DesktopTools.Execute(name, input);
                },
                onToolUsed: name => { if (!DesktopTools.ReadOnly.Contains(name)) changed = true; });

            AddBubble(reply, fromUser: false);
        }
        catch (NotActivatedException ex)
        {
            ShowNotActivated();
            AddBubble("🔑 " + ex.Message, fromUser: false);
        }
        catch (OutOfCreditException)
        {
            AddBubble("You're out of credit. Click ＋ Top up at the top and you can carry on straight away ✨", fromUser: false);
            ShowBalance(0);
        }
        catch (Exception ex)
        {
            AddBubble("⚠️ " + ex.Message, fromUser: false);
        }
        finally
        {
            if (changed) _undo.Push(before);
            UndoButton.IsEnabled = _undo.Count > 0;
            SetBusy(false, "");
        }
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true, "Undoing…");
        try
        {
            if (_undo.Undo()) AddBubble("↩ Undid the last change", fromUser: false);
        }
        catch (Exception ex)
        {
            AddBubble("⚠️ Undo failed: " + ex.Message, fromUser: false);
        }
        finally
        {
            UndoButton.IsEnabled = _undo.Count > 0;
            SetBusy(false, "");
        }
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        SendButton.IsEnabled = !busy;
        InputBox.IsEnabled = !busy;
        StatusText.Text = status;
        if (!busy) InputBox.Focus();
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e) =>
        Placeholder.Visibility = InputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x14));
    private static readonly Brush Paper = new SolidColorBrush(Color.FromRgb(0xF3, 0xF1, 0xEC));
    private static readonly Brush FrostCard = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    private static readonly Brush FrostEdge = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

    /// <summary>CLAINEV replies: frosted glass cards. The user's messages: paper-white pills.</summary>
    private void AddBubble(string text, bool fromUser)
    {
        var bubble = new Border
        {
            CornerRadius = fromUser ? new CornerRadius(16, 16, 4, 16) : new CornerRadius(16, 16, 16, 4),
            Padding = new Thickness(14, 9, 14, 10),
            Margin = new Thickness(fromUser ? 80 : 0, 5, fromUser ? 0 : 80, 5),
            HorizontalAlignment = fromUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = fromUser ? Paper : FrostCard,
            BorderBrush = fromUser ? Paper : FrostEdge,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = text,
                Foreground = fromUser ? Ink : Paper,
                FontSize = 14,
                LineHeight = 21,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        Transcript.Children.Add(bubble);
        Scroller.ScrollToEnd();
    }
}
