using Microsoft.Win32;

namespace TrayVault;

/// <summary>
/// Tray icon + hotkey. Clicking the icon (left or right) or pressing Ctrl+Alt+P opens the one panel;
/// everything else happens inside it. No menus, message boxes or balloon notifications.
/// </summary>
sealed class TrayContext : ApplicationContext, IMessageFilter
{
    const int ClipboardClearSeconds = 20;
    static readonly TimeSpan IdleLockAfter = TimeSpan.FromMinutes(5);

    readonly Vault _vault;
    readonly NotifyIcon _tray;
    readonly HotkeyWindow _hotkey;
    readonly System.Windows.Forms.Timer _idleTimer;
    DateTime _lastActivity = DateTime.UtcNow;
    DateTime _panelClosedAt = DateTime.MinValue;
    FlyoutForm? _panel;
    string? _pendingMessage;
    bool _hotkeyOk;

    public TrayContext(string vaultPath, EventWaitHandle? showSignal = null)
    {
        _vault = new Vault(vaultPath);

        // Starting TrayVault again (e.g. from the Start menu) opens the panel of the running copy.
        if (showSignal != null)
        {
            var ui = new WindowsFormsSynchronizationContext();
            ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => ui.Post(_ => { if (_panel == null) TogglePanel(); }, null),
                null, Timeout.Infinite, executeOnlyOnce: false);
        }

        _tray = new NotifyIcon { Icon = Theme.AppIcon(SystemInformation.SmallIconSize.Width), Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button is MouseButtons.Left or MouseButtons.Right) TogglePanel(); };

        _hotkey = new HotkeyWindow();
        _hotkey.Pressed += TogglePanel;
        _hotkeyOk = _hotkey.Register(HotkeyWindow.MOD_CONTROL | HotkeyWindow.MOD_ALT, Keys.P);
        if (!_hotkeyOk)
            _pendingMessage = "Ctrl+Alt+P is used by another app, so open TrayVault from its tray icon.";
        UpdateTrayText();

        _idleTimer = new System.Windows.Forms.Timer { Interval = 15_000 };
        _idleTimer.Tick += (_, _) =>
        {
            if (_vault.IsUnlocked && DateTime.UtcNow - _lastActivity > IdleLockAfter) Lock();
        };
        _idleTimer.Start();
        Application.AddMessageFilter(this);

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>Any keyboard or mouse input in the panel counts as activity for the idle lock.</summary>
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg is 0x0100 or 0x0201 or 0x0204 or 0x020A) _lastActivity = DateTime.UtcNow; // keydown, l/r button down, wheel
        return false;
    }

    void TogglePanel()
    {
        if (_panel != null) { _panel.Dismiss(); return; }
        // A click on the tray icon while the panel is open first closes it (focus loss); don't reopen it.
        if ((DateTime.UtcNow - _panelClosedAt).TotalMilliseconds < 350) return;

        _lastActivity = DateTime.UtcNow;
        bool exit = false;
        try
        {
            using var panel = new FlyoutForm(_vault, ClipboardClearSeconds);
            _panel = panel;
            panel.VaultStateChanged += UpdateTrayText;
            if (_pendingMessage != null)
            {
                string msg = _pendingMessage;
                _pendingMessage = null;
                panel.Shown += (_, _) => panel.ShowMessage(msg, Toast.Kind.Error);
            }
            panel.ShowDialog();
            exit = panel.ExitRequested;
        }
        catch (Exception ex)
        {
            _pendingMessage = "Something went wrong: " + ex.Message;
        }
        finally
        {
            _panel = null;
            _panelClosedAt = DateTime.UtcNow;
            _lastActivity = DateTime.UtcNow;
            UpdateTrayText();
        }
        if (exit) ExitApp();
    }

    void Lock()
    {
        _vault.Lock();
        _panel?.ShowLocked();
        UpdateTrayText();
    }

    void ExitApp()
    {
        SecureClipboard.ClearNow();
        _vault.Lock();
        _idleTimer.Stop();
        Application.RemoveMessageFilter(this);
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _hotkey.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        ExitThread();
    }

    void UpdateTrayText()
    {
        string state = !_vault.Exists ? "click to set up" : _vault.IsUnlocked ? "unlocked" : "locked";
        _tray.Text = _hotkeyOk ? $"TrayVault ({state})  Ctrl+Alt+P" : $"TrayVault ({state})";
    }

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            SecureClipboard.ClearNow();
            Lock();
        }
    }

    void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        bool wasDark = Theme.Dark;
        var oldAccent = Theme.Accent;
        Theme.Load();
        if (wasDark == Theme.Dark && oldAccent == Theme.Accent) return;
        _tray.Icon = Theme.AppIcon(SystemInformation.SmallIconSize.Width);
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { SecureClipboard.ClearNow(); Lock(); }
    }
}
