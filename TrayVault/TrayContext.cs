using Microsoft.Win32;

namespace TrayVault;

sealed class TrayContext : ApplicationContext
{
    const int ClipboardClearSeconds = 20;
    static readonly TimeSpan IdleLockAfter = TimeSpan.FromMinutes(5);

    readonly Vault _vault;
    readonly NotifyIcon _tray;
    readonly HotkeyWindow _hotkey;
    readonly System.Windows.Forms.Timer _idleTimer;
    readonly ToolStripMenuItem _lockItem, _startupItem;
    DateTime _lastActivity = DateTime.UtcNow;
    bool _busy;

    public TrayContext(string vaultPath)
    {
        _vault = new Vault(vaultPath);

        var menu = new ContextMenuStrip();
        var openItem = menu.Items.Add("Open TrayVault      Ctrl+Alt+P", null, (_, _) => Guarded(ShowPicker));
        menu.Items.Add("Add password…", null, (_, _) => Guarded(AddEntry));
        menu.Items.Add("Manage passwords…", null, (_, _) => Guarded(Manage));
        menu.Items.Add("Import from CSV file…", null, (_, _) => Guarded(Import));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Change master password…", null, (_, _) => Guarded(ChangeMaster));
        _lockItem = new ToolStripMenuItem("Lock now", null, (_, _) => Lock());
        menu.Items.Add(_lockItem);
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit TrayVault", null, (_, _) => ExitApp());
        menu.Opening += (_, _) =>
        {
            _lockItem.Enabled = _vault.IsUnlocked;
            _startupItem.Checked = Startup.IsEnabled();
        };
        _startupItem.Checked = Startup.IsEnabled();
        Theme.StyleMenu(menu);
        menu.ShowCheckMargin = true;
        openItem.Font = Theme.Semibold(10);

        _tray = new NotifyIcon { Icon = Theme.AppIcon(SystemInformation.SmallIconSize.Width), ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Guarded(ShowPicker); };
        UpdateTrayText();

        _hotkey = new HotkeyWindow();
        _hotkey.Pressed += () => Guarded(ShowPicker);
        if (!_hotkey.Register(HotkeyWindow.MOD_CONTROL | HotkeyWindow.MOD_ALT, Keys.P))
            Notify("Ctrl+Alt+P is used by another app. Click the shield icon in the tray instead.", ToolTipIcon.Warning);

        _idleTimer = new System.Windows.Forms.Timer { Interval = 15_000 };
        _idleTimer.Tick += (_, _) =>
        {
            if (_vault.IsUnlocked && !_busy && DateTime.UtcNow - _lastActivity > IdleLockAfter) Lock();
        };
        _idleTimer.Start();

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        if (!_vault.Exists)
            Notify("Welcome! Click the shield icon (or press Ctrl+Alt+P) to create your master password.", ToolTipIcon.Info);
    }

    // ---------- actions ----------

    DateTime _flyoutClosedAt = DateTime.MinValue;

    void ShowPicker()
    {
        // A click on the tray icon while the flyout is open first closes it (focus loss); don't reopen it.
        if ((DateTime.UtcNow - _flyoutClosedAt).TotalMilliseconds < 350) return;

        if (!_vault.Exists && !EnsureUnlocked()) return;   // first run: create the master password

        FlyoutForm.Outcome outcome;
        Entry? target;
        using (var flyout = new FlyoutForm(_vault, ClipboardClearSeconds))
        {
            flyout.Unlocked += UpdateTrayText;
            Dialogs.Run(flyout);
            outcome = flyout.Result;
            target = flyout.ResultEntry;
        }
        _flyoutClosedAt = DateTime.UtcNow;
        UpdateTrayText();

        switch (outcome)
        {
            case FlyoutForm.Outcome.Add: AddEntry(); break;
            case FlyoutForm.Outcome.Manage: Manage(); break;
            case FlyoutForm.Outcome.Import: Import(); break;
            case FlyoutForm.Outcome.ChangeMaster: ChangeMaster(); break;
            case FlyoutForm.Outcome.Lock: Lock(); Notify("TrayVault is locked.", ToolTipIcon.Info); break;
            case FlyoutForm.Outcome.Exit: ExitApp(); break;
            case FlyoutForm.Outcome.Reveal when target != null && _vault.IsUnlocked: Dialogs.RevealPassword(_vault, target); break;
            case FlyoutForm.Outcome.Edit when target != null && _vault.IsUnlocked:
                if (Dialogs.EditEntry(target, _vault.Entries, out _)) _vault.Save();
                break;
        }
    }

    void AddEntry()
    {
        if (!EnsureUnlocked()) return;
        if (!Dialogs.EditEntry(null, _vault.Entries, out var entry)) return;
        _vault.Entries.Add(entry);
        _vault.Save();
        Notify($"\"{entry.Name}\" saved.", ToolTipIcon.Info);
    }

    void Manage()
    {
        if (!EnsureUnlocked()) return;
        using var form = new ManageForm(_vault);
        Dialogs.Run(form);
    }

    void Import()
    {
        if (!EnsureUnlocked()) return;
        using var ofd = new OpenFileDialog
        {
            Title = "Import passwords (name,username,password[,category] per line, or a browser CSV export)",
            Filter = "CSV / text files|*.csv;*.txt|All files|*.*",
        };
        if (ofd.ShowDialog() != DialogResult.OK) return;

        var (entries, skipped) = Importer.Parse(File.ReadLines(ofd.FileName));
        _vault.Entries.AddRange(entries);
        _vault.Save();
        MessageBox.Show(
            $"Imported {entries.Count} password(s)" + (skipped > 0 ? $", skipped {skipped} incomplete line(s)." : ".") +
            "\n\nImportant: the file you imported from still contains your passwords in plain text. " +
            "Delete it now (Shift+Delete, or empty the Recycle Bin afterwards).",
            "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void ChangeMaster()
    {
        if (!EnsureUnlocked()) return;
        var current = Dialogs.AskPassword("Change master password", "Enter your CURRENT master password:");
        if (current == null) return;
        if (!WithWaitCursor(() => _vault.VerifyMaster(current)))
        {
            MessageBox.Show("That is not the current master password.", "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var next = Dialogs.NewMasterPassword("Change master password", "Choose your NEW master password:");
        if (next == null) return;
        WithWaitCursor(() => { _vault.ChangeMaster(next); return true; });
        Notify("Master password changed.", ToolTipIcon.Info);
    }

    void ToggleStartup()
    {
        try { Startup.Set(!Startup.IsEnabled()); }
        catch (Exception ex) { ShowError(ex); }
    }

    void Lock()
    {
        Dialogs.Current?.Close();
        _vault.Lock();
        UpdateTrayText();
    }

    void ExitApp()
    {
        SecureClipboard.ClearNow();
        _vault.Lock();
        _idleTimer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _hotkey.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        ExitThread();
    }

    // ---------- helpers ----------

    bool EnsureUnlocked()
    {
        if (_vault.IsUnlocked) return true;

        if (!_vault.Exists)
        {
            var pw = Dialogs.NewMasterPassword("Welcome to TrayVault",
                "Create a master password. You'll type it to unlock your passwords. " +
                "Your passwords are stored only on this PC, encrypted with this master password.");
            if (pw == null) return false;
            WithWaitCursor(() => { _vault.Create(pw); return true; });
        }
        else
        {
            int failures = 0;
            while (true)
            {
                var pw = Dialogs.AskPassword("Unlock TrayVault",
                    failures == 0 ? "Enter your master password:" : "Wrong master password. Try again:");
                if (pw == null) return false;
                if (WithWaitCursor(() => _vault.TryUnlock(pw))) break;
                failures++;
                Thread.Sleep(Math.Min(failures, 5) * 1000); // slow down guessing
            }
        }
        UpdateTrayText();
        return true;
    }

    void Guarded(Action action)
    {
        if (_busy)
        {
            if (Dialogs.Current is FlyoutForm flyout) flyout.Dismiss();   // hotkey toggles the flyout
            else Dialogs.Current?.Activate();
            return;
        }
        _busy = true;
        try { action(); }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            _busy = false;
            _lastActivity = DateTime.UtcNow;
        }
    }

    static T WithWaitCursor<T>(Func<T> f)
    {
        var old = Cursor.Current;
        Cursor.Current = Cursors.WaitCursor;
        try { return f(); }
        finally { Cursor.Current = old; }
    }

    void UpdateTrayText() =>
        _tray.Text = _vault.IsUnlocked ? "TrayVault (unlocked)  Ctrl+Alt+P" : "TrayVault (locked)  Ctrl+Alt+P";

    void Notify(string text, ToolTipIcon icon) => _tray.ShowBalloonTip(3000, "TrayVault", text, icon);

    static void ShowError(Exception ex) =>
        MessageBox.Show(ex.Message, "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Error);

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
        if (_tray.ContextMenuStrip != null) _tray.ContextMenuStrip.BackColor = Theme.Window;
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) { SecureClipboard.ClearNow(); Lock(); }
    }
}
