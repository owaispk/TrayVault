using System.Diagnostics;

namespace TrayVault;

/// <summary>
/// The one and only TrayVault window: a Windows 11–style panel that slides up from the taskbar.
/// Everything happens inside it — unlock / first-run setup, the password list, add / edit,
/// show password, settings, change master password, import and rename category.
/// It never opens other windows, message boxes or menus.
/// </summary>
sealed class FlyoutForm : Form
{
    public bool ExitRequested { get; private set; }
    public bool NoAnimation;   // for screenshots/tests
    public bool NoAutoClose;   // for screenshots/tests
    /// <summary>Raised when the vault is unlocked, locked or created from inside the panel.</summary>
    public event Action? VaultStateChanged;

    const int RevealSeconds = 30;

    readonly Vault _vault;
    readonly int _clipboardSeconds;
    readonly ToolTip _tips = new() { InitialDelay = 400 };
    readonly Toast _toast = new();
    readonly List<Control> _views = new();
    Control _current = null!;

    // list view
    readonly Panel _listView = new() { Dock = DockStyle.Fill };
    Canvas _header = null!;
    InputBox _search = null!;
    CategoryRail _rail = null!;
    EntryList _list = null!;

    // locked / first-run view
    readonly Canvas _lockedView = new() { Dock = DockStyle.Fill };
    InputBox _password = null!, _confirm = null!;
    PillButton _unlockButton = null!, _helloButton = null!, _restoreButton = null!;
    const string GHello = "\uE928";   // fingerprint
    const string GSave = "\uE74E", GRestore = "\uE81C", GFolder = "\uE8B7", GFile = "\uE8E5";
    string _lockError = "";
    int _failures;
    bool _working;   // a slow (PBKDF2) operation is running

    // pages
    Page _editPage = null!, _revealPage = null!, _settingsPage = null!, _changePage = null!, _importPage = null!, _renamePage = null!, _helloPage = null!, _backupPage = null!, _restorePage = null!;

    // animation
    readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 8 };
    readonly Stopwatch _animClock = new();
    Point _finalLocation, _hiddenLocation;
    bool _closing, _activatedOnce;

    int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);
    bool Setup => !_vault.Exists;

    public FlyoutForm(Vault vault, int clipboardSeconds)
    {
        _vault = vault;
        _clipboardSeconds = clipboardSeconds;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        Font = Theme.Ui(10);
        Text = "TrayVault";
        Icon = Theme.WindowIcon;

        // Full height of the screen (minus the taskbar and a small margin).
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(640), area.Width - S(24)), area.Height - S(24));

        BuildListView();
        BuildLockedView();
        BuildEditPage();
        BuildRevealPage();
        BuildSettingsPage();
        BuildChangePage();
        BuildImportPage();
        BuildRenamePage();
        BuildHelloPage();
        BuildBackupPage();
        BuildRestorePage();

        Controls.Add(_toast);
        foreach (var v in new Control[] { _listView, _lockedView, _editPage, _revealPage, _settingsPage, _changePage, _importPage, _renamePage, _helloPage, _backupPage, _restorePage })
        {
            _views.Add(v);
            Controls.Add(v);
        }
        if (_vault.IsUnlocked) ShowList(); else ShowLocked();

        _animTimer.Tick += (_, _) => AnimateStep();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
            cp.ExStyle |= 0x80;         // WS_EX_TOOLWINDOW (no Alt+Tab entry)
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindow(Handle, round: true, border: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _animTimer.Dispose(); _tips.Dispose(); _revealTimer.Dispose(); _deleteTimer.Dispose(); }
        base.Dispose(disposing);
    }

    // =====================================================================
    // Navigation and messages
    // =====================================================================

    void Show(Control view, Control? focus = null)
    {
        _toast.Visible = false;
        foreach (var v in _views) v.Visible = v == view;
        _current = view;
        if (focus != null && IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) focus.Focus(); });
    }

    /// <summary>Shows a short message at the bottom of the panel (instead of a message box).</summary>
    public void ShowMessage(string text, Toast.Kind kind = Toast.Kind.Info)
    {
        int bottom = _current is Page p ? p.FooterHeight : _current == _listView ? S(64) : S(48);
        _toast.Show(this, text, kind, bottom);
    }

    void ShowList(Entry? keep = null)
    {
        ClearSecrets();
        Show(_listView, _search.Box);
        UpdateRail();
        ApplyFilter(keep);
        _header.Invalidate();
    }

    /// <summary>Switches to the lock screen (also used when TrayVault locks itself while open).</summary>
    public void ShowLocked()
    {
        ClearSecrets();
        _password.Box.Clear();
        _confirm.Box.Clear();
        _lockError = "";
        _unlockButton.Text = Setup ? "Create vault" : "Unlock";
        LayoutLocked();
        Show(_lockedView, _password.Box);
        _lockedView.Invalidate();
    }

    /// <summary>Wipes anything sensitive typed into or shown on a page.</summary>
    void ClearSecrets()
    {
        _revealTimer.Stop();
        _revealPass.Text = "";
        _revealUser.Text = "";
        _revealPin.Text = "";
        _revealNotes.Text = "";
        _revealMaster.Box.Clear();
        _editPass.Box.Clear();
        _editPin.Box.Clear();
        _editNotes.Box.Clear();
        _changeCurrent.Box.Clear();
        _changeNew.Box.Clear();
        _changeConfirm.Box.Clear();
        _helloMaster.Box.Clear();
        _restoreMaster.Box.Clear();
        _importArea.Box.Clear();
        DisarmDelete();
    }

    bool TrySave()
    {
        try { _vault.Save(); return true; }
        catch (Exception ex) { ShowMessage("Couldn't save your passwords: " + ex.Message, Toast.Kind.Error); return false; }
    }

    static Panel ButtonRow(int height, params PillButton[] buttons)
    {
        var row = new Panel { BackColor = Theme.Window, Height = height };
        foreach (var b in buttons) row.Controls.Add(b);
        row.Resize += (_, _) =>
        {
            int x = 0;
            foreach (var b in buttons) { b.Location = new Point(x, (row.Height - b.Height) / 2); x += b.Width + 8; }
        };
        return row;
    }

    PillButton Button(string text, bool primary, int width, string? glyph = null) =>
        new(text, primary, glyph) { Size = new Size(S(width), S(34)) };

    // =====================================================================
    // List view
    // =====================================================================

    void BuildListView()
    {
        _header = new Canvas { Dock = DockStyle.Top, Height = S(68) };
        _header.Painter = PaintHeader;
        var settingsButton = new IconButton("\uE713", "Settings", _tips) { Size = new Size(S(36), S(36)) };
        var lockButton = new IconButton(Theme.GLock, "Lock now", _tips) { Size = new Size(S(36), S(36)) };
        settingsButton.Click += (_, _) => OpenSettings();
        lockButton.Click += (_, _) => LockNow();
        _header.Controls.Add(lockButton);
        _header.Controls.Add(settingsButton);
        _header.Resize += (_, _) =>
        {
            settingsButton.Location = new Point(_header.Width - S(14) - settingsButton.Width, S(16));
            lockButton.Location = new Point(settingsButton.Left - S(4) - lockButton.Width, S(16));
        };

        var searchWrap = new Panel { Dock = DockStyle.Top, Height = S(52), Padding = new Padding(S(16), S(2), S(16), S(12)), BackColor = Theme.Window };
        _search = new InputBox(Theme.GSearch, "Search passwords") { Dock = DockStyle.Fill };
        searchWrap.Controls.Add(_search);

        var separatorTop = new Canvas { Dock = DockStyle.Top, Height = 1 };
        separatorTop.Painter = (g, c) => { using var p = new Pen(Theme.Stroke); g.DrawLine(p, 0, 0, c.Width, 0); };

        _rail = new CategoryRail { Dock = DockStyle.Left, Width = S(196) };
        _list = new EntryList(_tips) { Dock = DockStyle.Fill };

        var hint = new Canvas { Dock = DockStyle.Bottom, Height = S(28) };
        hint.Painter = (g, c) => TextRenderer.DrawText(g, "Enter  copy     Shift+Enter  username     Ctrl+Enter  PIN     Ctrl+E  edit",
            Theme.Ui(8.5f), c.ClientRectangle, Theme.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        var footer = new Canvas { Dock = DockStyle.Bottom, Height = S(64) };
        footer.Painter = PaintFooter;
        var add = Button("Add password", true, 160, Theme.GAdd);
        add.Click += (_, _) => OpenEdit(null);
        footer.Controls.Add(add);
        footer.Resize += (_, _) => add.Location = new Point(footer.Width - S(16) - add.Width, (footer.Height - add.Height) / 2);

        var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
        right.Controls.Add(_list);
        right.Controls.Add(hint);
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Window };
        body.Controls.Add(right);
        body.Controls.Add(_rail);

        // Dock order: Fill first, outermost edges last
        _listView.Controls.Add(body);
        _listView.Controls.Add(footer);
        _listView.Controls.Add(separatorTop);
        _listView.Controls.Add(searchWrap);
        _listView.Controls.Add(_header);

        _search.Box.TextChanged += (_, _) => ApplyFilter();
        _rail.SelectionChanged += ApplyFilter;
        _list.EntryActivated += (entry, part) =>
        {
            switch (part)
            {
                case 3: ToggleFavorite(entry); break;
                case 4: OpenEdit(entry); break;
                case 5: OpenReveal(entry); break;
                default: Copy(entry, part == 1 ? CopyWhat.Username : CopyWhat.Password); break;
            }
        };
        _list.EntryMenu += (entry, _) => OpenEdit(entry);   // right-click edits (no pop-up menus)
    }

    void PaintFooter(Graphics g, Canvas c)
    {
        using var back = new SolidBrush(Theme.Dark ? Theme.Blend(Theme.Window, Color.Black, 0.18f) : Theme.Blend(Theme.Window, Color.Black, 0.025f));
        g.FillRectangle(back, c.ClientRectangle);
        using var p = new Pen(Theme.Stroke);
        g.DrawLine(p, 0, 0, c.Width, 0);
    }

    void PaintHeader(Graphics g, Canvas c)
    {
        var badge = new Rectangle(c.S(18), c.S(18), c.S(34), c.S(34));
        Theme.FillRound(g, Theme.Accent, new RectangleF(badge.X, badge.Y, badge.Width, badge.Height), c.S(8));
        Theme.Glyph(g, Theme.GLock, 13f, badge, Theme.OnAccent);

        int x = badge.Right + c.S(12);
        TextRenderer.DrawText(g, "TrayVault", Theme.Display(13), new Rectangle(x, c.S(15), c.Width - x - c.S(100), c.S(24)), Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        int n = _vault.Entries.Count;
        string sub = n == 1 ? "1 password · unlocked" : $"{n} passwords · unlocked";
        TextRenderer.DrawText(g, sub, Theme.Ui(9), new Rectangle(x, c.S(38), c.Width - x - c.S(100), c.S(18)), Theme.SubText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    void UpdateRail()
    {
        var categories = Categories.Sorted(_vault.Entries)
            .GroupBy(e => e.Category, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (g.Key, g.Count()));
        _rail.SetItems(categories, _vault.Entries.Count, _vault.Entries.Count(e => e.Favorite));
    }

    void ApplyFilter() => ApplyFilter(null);

    void ApplyFilter(Entry? keep)
    {
        string q = _search.Box.Text.Trim();
        string? cat = _rail.SelectedCategory;
        // Searching from the Favorites screen looks through all passwords.
        bool favOnly = _rail.FavoritesSelected && q.Length == 0;
        bool Match(string s) => s.Contains(q, StringComparison.CurrentCultureIgnoreCase);

        var items = Categories.Sorted(_vault.Entries).Where(e =>
            (cat == null || string.Equals(e.Category, cat, StringComparison.CurrentCultureIgnoreCase)) &&
            (!favOnly || e.Favorite) &&
            (q.Length == 0 || Match(e.Name) || Match(e.Username) || Match(e.Category) || Match(e.Notes)));

        bool empty = _vault.Entries.Count == 0;
        _list.EmptyTitle = empty ? "No passwords yet" : "No matches";
        _list.EmptyHint = empty ? "Click “Add password” below to save your first one." : "Try a different search or category.";
        // First screen (no search, "All"): favorites are pinned in their own group at the top.
        _list.SetEntries(items, groupHeaders: cat == null, favoritesFirst: q.Length == 0 && !favOnly, keep: keep);
    }

    void ToggleFavorite(Entry entry)
    {
        entry.Favorite = !entry.Favorite;
        if (!TrySave()) entry.Favorite = !entry.Favorite;
        UpdateRail();
        ApplyFilter(entry);
    }

    enum CopyWhat { Password, Username, Pin }

    void Copy(Entry entry, CopyWhat what)
    {
        string value = what switch { CopyWhat.Username => entry.Username, CopyWhat.Pin => entry.Pin, _ => entry.Password };
        if (value.Length == 0)
        {
            ShowMessage(what == CopyWhat.Pin ? "This entry has no PIN. Add one on its edit page (Ctrl+E)." : "This entry has no username.");
            return;
        }
        try
        {
            SecureClipboard.Copy(value, _clipboardSeconds);
        }
        catch (Exception ex)
        {
            ShowMessage("Couldn't copy to the clipboard: " + ex.Message, Toast.Kind.Error);
            return;
        }
        _list.ShowCopied(entry, what switch { CopyWhat.Username => "Username copied", CopyWhat.Pin => "PIN copied", _ => "Copied" });
        var t = new System.Windows.Forms.Timer { Interval = 700 };
        t.Tick += (_, _) => { t.Dispose(); Dismiss(); };
        t.Start();
    }

    void LockNow()
    {
        _vault.Lock();
        VaultStateChanged?.Invoke();
        ShowLocked();
    }

    // =====================================================================
    // Locked / first-run view
    // =====================================================================

    void BuildLockedView()
    {
        _password = new InputBox(Theme.GKey, "Master password", secret: true);
        _confirm = new InputBox(Theme.GKey, "Type it again", secret: true);
        _unlockButton = new PillButton("Unlock", primary: true);
        _unlockButton.Click += (_, _) => TryUnlock();
        _helloButton = new PillButton("Unlock with Windows Hello", primary: false, GHello);
        _helloButton.Click += (_, _) => UnlockWithHello(auto: false);
        _lockedView.Controls.Add(_helloButton);
        _restoreButton = new PillButton("Restore from a backup", primary: false, GRestore);
        _restoreButton.Click += (_, _) => OpenRestore();
        _lockedView.Controls.Add(_restoreButton);
        var exit = new IconButton("\uE7E8", "Exit TrayVault", _tips) { Size = new Size(S(36), S(36)) };
        exit.Click += (_, _) => { ExitRequested = true; Dismiss(); };
        _lockedView.Controls.Add(_password);
        _lockedView.Controls.Add(_confirm);
        _lockedView.Controls.Add(_unlockButton);
        _lockedView.Controls.Add(exit);
        _lockedView.Painter = PaintLocked;
        _lockedView.Resize += (_, _) => { LayoutLocked(); exit.Location = new Point(_lockedView.Width - S(14) - exit.Width, S(16)); };
    }

    int LockedTop => Math.Max(S(40), (_lockedView.Height - S(Setup ? 470 : 400)) / 2);
    int LockedWidth => Math.Min(S(360), _lockedView.Width - S(72));
    int ButtonY => Setup ? S(350) : S(280);
    bool HelloOnLock => !Setup && _vault.HelloEnabled;
    int ErrorY => ButtonY + S(HelloOnLock || Setup ? 102 : 52);

    void LayoutLocked()
    {
        int w = LockedWidth, x = (_lockedView.Width - w) / 2, top = LockedTop;
        _confirm.Visible = Setup;
        _password.SetBounds(x, top + S(Setup ? 246 : 226), w, S(40));
        _confirm.SetBounds(x, top + S(296), w, S(40));
        _unlockButton.SetBounds(x, top + ButtonY, w, S(40));
        _helloButton.Visible = HelloOnLock;
        _helloButton.SetBounds(x, top + ButtonY + S(50), w, S(40));
        _restoreButton.Visible = Setup;
        _restoreButton.SetBounds(x, top + ButtonY + S(50), w, S(40));
    }

    void PaintLocked(Graphics g, Canvas c)
    {
        int top = LockedTop;
        int d = S(84);
        var circle = new Rectangle((c.Width - d) / 2, top + S(20), d, d);
        using (var b = new SolidBrush(Theme.Alpha(Theme.Accent, Theme.Dark ? 38 : 28))) g.FillEllipse(b, circle);
        var inner = Rectangle.Inflate(circle, -S(12), -S(12));
        using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, inner);
        Theme.Glyph(g, Setup ? Theme.GShield : Theme.GLock, 22f, inner, Theme.OnAccent);

        string title = Setup ? "Welcome to TrayVault" : "TrayVault is locked";
        string text = Setup
            ? "Create a master password (at least 10 characters). You'll type it to unlock your passwords. If you forget it, they can't be recovered."
            : HelloOnLock
                ? "Use Windows Hello, or enter your master password, to see your passwords."
                : "Enter your master password to see your passwords.";
        TextRenderer.DrawText(g, title, Theme.Display(16), new Rectangle(0, top + S(124), c.Width, S(34)), Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        int w = Math.Max(LockedWidth, S(380));
        TextRenderer.DrawText(g, text, Theme.Ui(10), new Rectangle((c.Width - w) / 2, top + S(162), w, S(70)), Theme.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);

        if (_lockError.Length > 0)
            TextRenderer.DrawText(g, _lockError, Theme.Ui(9.5f), new Rectangle((c.Width - w) / 2, top + ErrorY, w, S(70)), Theme.Danger,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);

        var foot = new Rectangle(0, c.Height - S(44), c.Width, S(24));
        string ft = "Stored only on this PC · AES-256 encrypted";
        int tw = TextRenderer.MeasureText(ft, Theme.Ui(8.5f)).Width;
        int gx = (c.Width - tw - S(20)) / 2;
        Theme.Glyph(g, Theme.GShield, 9f, new Rectangle(gx, foot.Y, S(16), foot.Height), Theme.SubText);
        TextRenderer.DrawText(g, ft, Theme.Ui(8.5f), new Rectangle(gx + S(20), foot.Y, tw + 4, foot.Height), Theme.SubText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
    }

    void SetLockError(string text)
    {
        _lockError = text;
        _lockedView.Invalidate();
    }

    async void TryUnlock()
    {
        if (_working) return;
        string pw = _password.Box.Text;
        bool setup = Setup;
        if (setup)
        {
            if (pw.Length < 10) { SetLockError("Use at least 10 characters — a few random words work well."); return; }
            if (pw != _confirm.Box.Text) { SetLockError("The two passwords don't match."); return; }
        }
        else if (pw.Length == 0) { SetLockError("Please enter your master password."); return; }

        _working = true;
        _unlockButton.Enabled = false;
        _unlockButton.Text = setup ? "Creating…" : "Unlocking…";
        SetLockError("");
        bool ok = false;
        try
        {
            if (setup) { await Task.Run(() => _vault.Create(pw)); ok = true; }
            else ok = await Task.Run(() => _vault.TryUnlock(pw));
        }
        catch (Exception ex)
        {
            if (!IsDisposed) SetLockError(ex.Message);
            ok = false;
            _failures = -1;   // not a wrong password
        }
        if (IsDisposed) return;

        if (ok)
        {
            _failures = 0;
            _working = false;
            _unlockButton.Enabled = true;
            VaultStateChanged?.Invoke();
            ShowList();
            if (setup) ShowMessage("Your vault is ready. Click “Add password” to save your first one.", Toast.Kind.Success);
            return;
        }
        if (_failures >= 0 && !setup)
        {
            _failures++;
            SetLockError(_failures == 1 ? "That password isn't right. Try again." : $"That password isn't right ({_failures} attempts).");
            _password.Box.SelectAll();
            Shake();
            await Task.Delay(Math.Min(_failures, 5) * 600);   // slow down guessing
            if (IsDisposed) return;
        }
        if (_failures < 0) _failures = 0;
        _working = false;
        _unlockButton.Enabled = true;
        _unlockButton.Text = Setup ? "Create vault" : "Unlock";
    }

    /// <summary>Unlocks with Windows Hello. auto = started by opening the panel (a cancel then stays quiet).</summary>
    async void UnlockWithHello(bool auto)
    {
        if (_working || !HelloOnLock) return;
        _working = true;                 // also keeps the panel open while the Windows Hello prompt has focus
        _unlockButton.Enabled = _helloButton.Enabled = false;
        _helloButton.Text = "Waiting for Windows Hello…";
        SetLockError("");
        TopMost = false;                 // don't cover the Windows Hello prompt
        string? error = null;
        bool ok = false;
        try
        {
            await _vault.UnlockWithHelloAsync();
            ok = true;
        }
        catch (HelloException ex)
        {
            error = ex.Problem switch
            {
                HelloProblem.Canceled => auto ? null : "Windows Hello was cancelled. You can type your master password instead.",
                HelloProblem.Reset => ex.Message + " Windows Hello unlock is now off — type your master password, then turn it on again in Settings.",
                HelloProblem.Locked => "Windows Hello is locked after too many tries. Type your master password instead.",
                _ => ex.Message + " Type your master password instead.",
            };
        }
        catch (Exception ex) { error = ex.Message; }
        if (IsDisposed) return;
        TopMost = true;
        _working = false;
        _unlockButton.Enabled = _helloButton.Enabled = true;
        _helloButton.Text = "Unlock with Windows Hello";
        Activate();
        if (ok)
        {
            _failures = 0;
            VaultStateChanged?.Invoke();
            ShowList();
            return;
        }
        LayoutLocked();
        SetLockError(error ?? "");
        _password.Box.Focus();
    }

    void Shake()
    {
        int baseX = _password.Left, step = 0;
        int[] offsets = [-10, 10, -8, 8, -5, 5, -2, 0];
        var t = new System.Windows.Forms.Timer { Interval = 28 };
        t.Tick += (_, _) =>
        {
            if (step >= offsets.Length || IsDisposed) { t.Dispose(); if (!IsDisposed) _password.Left = baseX; return; }
            _password.Left = baseX + S(offsets[step++]);
        };
        t.Start();
    }

    // =====================================================================
    // Add / edit page
    // =====================================================================

    Entry? _editing;
    InputBox _editName = null!, _editCategory = null!, _editUser = null!, _editPass = null!, _editPin = null!;
    TextArea _editNotes = null!;
    PillButton _editRemovePin = null!;
    bool _removePin;
    ChoiceChips _editChips = null!;
    TextBlock _editPassNote = null!, _editPinNote = null!;
    const string PinKeepText = "A PIN is saved and stays hidden. Type a new one only if you want to change it.";
    ToggleSwitch _editFav = null!;
    PillButton _editDelete = null!, _editShowTyping = null!;
    readonly System.Windows.Forms.Timer _deleteTimer = new() { Interval = 4000 };

    void BuildEditPage()
    {
        var p = _editPage = new Page("Add password", "", _tips, () => ShowList(_editing));
        p.AddLabel("Name", gap: 4);
        _editName = p.AddInput("\uE8EC", "e.g. Office PC (RDP), Gmail, Salary sheet");
        p.AddLabel("Category");
        _editCategory = p.AddInput("\uE8FD", "Pick one below, or type a new category");
        _editChips = new ChoiceChips();
        p.Add(_editChips, 10, _editChips.Measure);
        _editChips.Picked += c => _editCategory.Box.Text = c;
        _editCategory.Box.TextChanged += (_, _) => _editChips.Selected = _editCategory.Box.Text.Trim();
        p.AddLabel("Username");
        _editUser = p.AddInput(Theme.GPerson, "Optional");
        p.AddLabel("Password");
        _editPass = p.AddInput(Theme.GKey, "Paste or type the password", secret: true);

        var generate = Button("Generate strong password", false, 220, "\uE8B1");
        _editShowTyping = Button("Show what I type", false, 160, "\uE890");
        generate.Click += (_, _) =>
        {
            _editPass.Box.Text = PasswordGenerator.Generate();
            _editPassNote.Text = "A strong 20-character password was generated. After saving, copy it from the list.";
            p.Relayout();
        };
        _editShowTyping.Click += (_, _) =>
        {
            _editPass.Box.UseSystemPasswordChar = !_editPass.Box.UseSystemPasswordChar;
            _editShowTyping.Text = _editPass.Box.UseSystemPasswordChar ? "Show what I type" : "Hide what I type";
        };
        var row = ButtonRow(S(40), generate, _editShowTyping);
        p.Add(row, 8, _ => S(40));
        _editPassNote = p.AddText("", 9f, sub: true, gap: 6);

        p.AddText("Details", 11f, bold: true, gap: 26);
        p.AddText("Optional extra information for this account. It's encrypted along with your passwords.", 9f, sub: true, gap: 2);
        p.AddLabel("PIN", gap: 12);
        _editPin = p.AddInput("\uE8D7", "PIN, if this account has one", secret: true);
        _editRemovePin = Button("Remove saved PIN", false, 170, "\uE74D");
        _editRemovePin.Click += (_, _) =>
        {
            _removePin = !_removePin;
            _editRemovePin.Text = _removePin ? "Keep saved PIN" : "Remove saved PIN";
            _editPinNote.Text = _removePin ? "The saved PIN will be removed when you click Save." : PinKeepText;
            _editPage.Relayout();
        };
        p.Add(ButtonRow(S(40), _editRemovePin), 8, _ => S(40));
        _editPinNote = p.AddText("", 9f, sub: true, gap: 6);
        p.AddLabel("Notes");
        _editNotes = new TextArea();
        _editNotes.Box.Font = Theme.Ui(10);
        _editNotes.Box.WordWrap = true;
        p.Add(_editNotes, 6, _ => S(96));

        _editFav = new ToggleSwitch("Favorite", false) { Description = "Pin it at the top of the list" };
        p.Add(_editFav, 18, _editFav.Measure);

        var save = Button("Save", true, 120, Theme.GCheck);
        var cancel = Button("Cancel", false, 100);
        _editDelete = Button("Delete", false, 130, "\uE74D");
        save.Click += (_, _) => SaveEdit();
        cancel.Click += (_, _) => ShowList(_editing);
        _editDelete.Click += (_, _) => DeleteEdit();
        _deleteTimer.Tick += (_, _) => DisarmDelete();
        p.SetButtons(_editDelete, save, cancel);
        p.DefaultAction = SaveEdit;
    }

    void OpenEdit(Entry? entry)
    {
        ClearSecrets();
        _editing = entry;
        _editPage.Title = entry == null ? "Add password" : "Edit password";
        _editPage.Subtitle = entry == null ? "Saved only on this PC, encrypted" : entry.Name;
        _editName.Box.Text = entry?.Name ?? "";
        _editCategory.Box.Text = entry?.Category ?? _rail.SelectedCategory ?? Categories.Default;
        _editChips.SetItems(Categories.All(_vault.Entries));
        _editChips.Selected = _editCategory.Box.Text;
        _editUser.Box.Text = entry?.Username ?? "";
        _editPass.Box.UseSystemPasswordChar = true;
        _editShowTyping.Text = "Show what I type";
        _editPass.Box.PlaceholderText = "";
        SetCue(_editPass, entry == null ? "Paste or type the password" : "Leave empty to keep the current password");
        _editPassNote.Text = entry == null ? "" : "The current password stays hidden. Type a new one only if you want to change it.";
        _editFav.Checked = entry?.Favorite ?? false;
        bool hasPin = !string.IsNullOrEmpty(entry?.Pin);
        _removePin = false;
        _editPin.Box.Clear();
        SetCue(_editPin, hasPin ? "Leave empty to keep the saved PIN" : "PIN, if this account has one");
        _editRemovePin.Text = "Remove saved PIN";
        _editPage.SetShown(_editRemovePin.Parent!, hasPin);
        _editPinNote.Text = hasPin ? PinKeepText : "";
        _editNotes.Box.Text = entry?.Notes ?? "";
        _editDelete.Visible = entry != null;
        _editPage.Relayout();
        Show(_editPage, _editName.Box);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    static void SetCue(InputBox box, string text)
    {
        if (box.Box.IsHandleCreated) SendMessage(box.Box.Handle, 0x1501, (IntPtr)1, text);
        else box.Box.HandleCreated += (_, _) => SendMessage(box.Box.Handle, 0x1501, (IntPtr)1, text);
    }

    void SaveEdit()
    {
        string name = _editName.Box.Text.Trim();
        if (name.Length == 0) { ShowMessage("Please enter a name.", Toast.Kind.Error); _editName.Box.Focus(); return; }
        if (_editing == null && _editPass.Box.Text.Length == 0) { ShowMessage("Please enter the password.", Toast.Kind.Error); _editPass.Box.Focus(); return; }

        var entry = _editing ?? new Entry();
        var backup = new Entry { Name = entry.Name, Category = entry.Category, Username = entry.Username, Password = entry.Password, Favorite = entry.Favorite, Updated = entry.Updated, Pin = entry.Pin, Notes = entry.Notes };
        string cat = _editCategory.Box.Text.Trim();
        entry.Name = name;
        // reuse the existing spelling if a known category was typed in a different case
        entry.Category = cat.Length == 0 ? Categories.Default :
            Categories.All(_vault.Entries).FirstOrDefault(c => string.Equals(c, cat, StringComparison.CurrentCultureIgnoreCase)) ?? cat;
        entry.Username = _editUser.Box.Text.Trim();
        if (_editPass.Box.Text.Length > 0) entry.Password = _editPass.Box.Text;
        entry.Favorite = _editFav.Checked;
        if (_editPin.Box.Text.Length > 0) entry.Pin = _editPin.Box.Text.Trim();
        else if (_removePin) entry.Pin = "";
        entry.Notes = _editNotes.Box.Text.Trim();
        entry.Updated = DateTime.UtcNow;

        bool isNew = _editing == null;
        if (isNew) _vault.Entries.Add(entry);
        if (!TrySave())
        {
            if (isNew) _vault.Entries.Remove(entry);
            else { entry.Name = backup.Name; entry.Category = backup.Category; entry.Username = backup.Username; entry.Password = backup.Password; entry.Favorite = backup.Favorite; entry.Updated = backup.Updated; entry.Pin = backup.Pin; entry.Notes = backup.Notes; }
            return;
        }
        ShowList(entry);
        ShowMessage($"“{entry.Name}” saved.", Toast.Kind.Success);
    }

    void DeleteEdit()
    {
        if (_editing == null) return;
        if (!_editDelete.Danger)
        {
            _editDelete.Danger = true;
            _editDelete.Text = "Click to confirm";
            _editDelete.Width = S(160);
            _deleteTimer.Start();
            return;
        }
        var entry = _editing;
        int index = _vault.Entries.IndexOf(entry);
        _vault.Entries.Remove(entry);
        if (!TrySave()) { _vault.Entries.Insert(Math.Max(0, index), entry); return; }
        _editing = null;
        ShowList();
        ShowMessage($"“{entry.Name}” deleted.", Toast.Kind.Success);
    }

    void DisarmDelete()
    {
        _deleteTimer.Stop();
        if (_editDelete == null || !_editDelete.Danger) return;
        _editDelete.Danger = false;
        _editDelete.Text = "Delete";
        _editDelete.Width = S(130);
    }

    // =====================================================================
    // Show password page (asks for the master password again)
    // =====================================================================

    Entry? _revealing;
    TextBlock _revealIntro = null!, _revealUserLabel = null!, _revealUser = null!, _revealPassLabel = null!, _revealPass = null!, _revealCountdown = null!;
    TextBlock _revealPinLabel = null!, _revealPin = null!, _revealNotesLabel = null!, _revealNotes = null!;
    PillButton _revealCopyPin = null!;
    InputBox _revealMaster = null!;
    PillButton _revealGo = null!, _revealCopy = null!, _revealDone = null!;
    readonly System.Windows.Forms.Timer _revealTimer = new() { Interval = 1000 };
    int _revealLeft;

    void BuildRevealPage()
    {
        var p = _revealPage = new Page("Show password", "", _tips, () => ShowList(_revealing));
        _revealIntro = p.AddText("", gap: 4);
        _revealMaster = p.AddInput(Theme.GKey, "Master password", secret: true, gap: 12);

        _revealUserLabel = p.AddLabel("Username", gap: 4);
        _revealUser = p.AddText("", 12f, gap: 4);
        _revealUser.TextFont = new Font("Consolas", 12f);
        _revealPassLabel = p.AddLabel("Password");
        _revealPass = p.AddText("", 15f, gap: 4);
        _revealPass.TextFont = new Font("Consolas", 15f, FontStyle.Bold);
        _revealPinLabel = p.AddLabel("PIN");
        _revealPin = p.AddText("", 15f, gap: 4);
        _revealPin.TextFont = new Font("Consolas", 15f, FontStyle.Bold);
        _revealNotesLabel = p.AddLabel("Notes");
        _revealNotes = p.AddText("", 10f, gap: 4);
        _revealCountdown = p.AddText("", 9f, sub: true, gap: 16);

        _revealGo = Button("Show password", true, 160, "\uE890");
        _revealCopy = Button("Copy password", true, 160, Theme.GCopy);
        _revealDone = Button("Done", false, 100);
        _revealCopyPin = Button("Copy PIN", false, 120, Theme.GCopy);
        _revealCopyPin.Click += (_, _) =>
        {
            if (_revealing == null) return;
            try { SecureClipboard.Copy(_revealing.Pin, _clipboardSeconds); ShowMessage($"PIN copied. It's cleared from the clipboard in {_clipboardSeconds} seconds.", Toast.Kind.Success); }
            catch (Exception ex) { ShowMessage("Couldn't copy: " + ex.Message, Toast.Kind.Error); }
        };
        _revealGo.Click += (_, _) => RevealCheck();
        _revealCopy.Click += (_, _) =>
        {
            if (_revealing == null) return;
            try { SecureClipboard.Copy(_revealing.Password, _clipboardSeconds); ShowMessage($"Password copied. It's cleared from the clipboard in {_clipboardSeconds} seconds.", Toast.Kind.Success); }
            catch (Exception ex) { ShowMessage("Couldn't copy: " + ex.Message, Toast.Kind.Error); }
        };
        _revealDone.Click += (_, _) => ShowList(_revealing);
        _revealTimer.Tick += (_, _) =>
        {
            if (--_revealLeft <= 0) { ShowList(_revealing); return; }
            _revealCountdown.Text = $"Hidden again in {_revealLeft} seconds.";
        };
    }

    void OpenReveal(Entry entry)
    {
        ClearSecrets();
        _revealing = entry;
        _revealPage.Subtitle = entry.Name;
        _revealIntro.Text = $"For your safety, type your master password again to show the password and details for “{entry.Name}”.";
        SetRevealStage(false);
        Show(_revealPage, _revealMaster.Box);
    }

    void SetRevealStage(bool shown)
    {
        var p = _revealPage;
        p.SetShown(_revealIntro, !shown);
        p.SetShown(_revealMaster, !shown);
        bool hasUser = shown && !string.IsNullOrEmpty(_revealing?.Username);
        p.SetShown(_revealUserLabel, hasUser);
        p.SetShown(_revealUser, hasUser);
        p.SetShown(_revealPassLabel, shown);
        p.SetShown(_revealPass, shown);
        bool hasPin = shown && !string.IsNullOrEmpty(_revealing?.Pin);
        bool hasNotes = shown && !string.IsNullOrEmpty(_revealing?.Notes);
        p.SetShown(_revealPinLabel, hasPin);
        p.SetShown(_revealPin, hasPin);
        p.SetShown(_revealNotesLabel, hasNotes);
        p.SetShown(_revealNotes, hasNotes);
        p.SetShown(_revealCountdown, shown);
        _revealGo.Enabled = true;
        _revealGo.Text = "Show password";
        if (shown)
        {
            if (hasPin) p.SetButtons(null, _revealCopy, _revealCopyPin, _revealDone);
            else p.SetButtons(null, _revealCopy, _revealDone);
            p.DefaultAction = () => ShowList(_revealing);
        }
        else { p.SetButtons(null, _revealGo); p.DefaultAction = RevealCheck; }
    }

    async void RevealCheck()
    {
        if (_working || _revealing == null) return;
        string master = _revealMaster.Box.Text;
        if (master.Length == 0) { ShowMessage("Type your master password first.", Toast.Kind.Error); return; }
        _working = true;
        _revealGo.Enabled = false;
        _revealGo.Text = "Checking…";
        bool ok = false;
        try { ok = await Task.Run(() => _vault.VerifyMaster(master)); }
        catch (Exception ex) { if (!IsDisposed) ShowMessage(ex.Message, Toast.Kind.Error); }
        _working = false;
        if (IsDisposed || _current != _revealPage || _revealing == null) return;
        _revealMaster.Box.Clear();
        if (!ok)
        {
            _revealGo.Enabled = true;
            _revealGo.Text = "Show password";
            ShowMessage("That master password isn't right.", Toast.Kind.Error);
            _revealMaster.Box.Focus();
            return;
        }
        _revealUser.Text = _revealing.Username;
        _revealPass.Text = _revealing.Password;
        _revealPin.Text = _revealing.Pin;
        _revealNotes.Text = _revealing.Notes;
        _revealLeft = RevealSeconds;
        _revealCountdown.Text = $"Hidden again in {_revealLeft} seconds.";
        SetRevealStage(true);
        _revealTimer.Start();
    }

    // =====================================================================
    // Settings page
    // =====================================================================

    ToggleSwitch _startup = null!, _helloToggle = null!;
    SettingRow _backupRow = null!;
    bool _syncingStartup;

    void SetToggle(ToggleSwitch t, bool on)
    {
        _syncingStartup = true;
        t.Checked = on;
        _syncingStartup = false;
    }

    void BuildSettingsPage()
    {
        var p = _settingsPage = new Page("Settings", "TrayVault", _tips, () => ShowList());
        p.AddLabel("Security", gap: 4);
        AddRow(p, Theme.GKey, "Change master password", "Choose a new master password for your vault", OpenChangeMaster, 6);
        AddRow(p, Theme.GLock, "Lock now", "Lock TrayVault until you type your master password again", LockNow, 8);
        _helloToggle = new ToggleSwitch("Unlock with Windows Hello", false)
            { Description = "Use your fingerprint, face or Windows Hello PIN instead of the master password" };
        p.Add(_helloToggle, 8, _helloToggle.Measure);
        _helloToggle.CheckedChanged += () =>
        {
            if (_syncingStartup) return;
            if (_helloToggle.Checked)
            {
                SetToggle(_helloToggle, false);     // stays off until it's confirmed on the next page
                OpenHello();
            }
            else
            {
                _vault.DisableHello();
                ShowMessage("Windows Hello unlock is off. TrayVault will ask for your master password.", Toast.Kind.Info);
            }
        };

        p.AddLabel("Passwords", gap: 20);
        AddRow(p, "\uE8B5", "Import passwords", "Paste lines from a text file, notes or a browser CSV export", OpenImport, 6);
        AddRow(p, "\uE8AC", "Rename a category", "Rename a category, or merge two categories into one", OpenRename, 8);

        p.AddLabel("Backup", gap: 20);
        _backupRow = AddRow(p, GSave, "Back up vault", LastBackupText(), OpenBackup, 6);
        AddRow(p, GRestore, "Restore from backup", "Bring back your passwords from a backup file", OpenRestore, 8);

        p.AddLabel("General", gap: 20);
        _startup = new ToggleSwitch("Start with Windows", false) { Description = "Put TrayVault in the tray when you sign in" };
        p.Add(_startup, 4, _startup.Measure);
        _startup.CheckedChanged += () =>
        {
            if (_syncingStartup) return;
            try { Startup.Set(_startup.Checked); }
            catch (Exception ex)
            {
                ShowMessage("Couldn't change this setting: " + ex.Message, Toast.Kind.Error);
                _syncingStartup = true; _startup.Checked = !_startup.Checked; _syncingStartup = false;
            }
        };
        var exit = AddRow(p, "\uE7E8", "Exit TrayVault", "Close TrayVault completely. The tray icon goes away until you start it again.",
            () => { ExitRequested = true; Dismiss(); }, 8);
        exit.Danger = true;

        p.AddText("Your passwords are stored only on this PC, encrypted with AES-256 and your Windows account. " +
                  "TrayVault locks itself after 5 minutes without use, and when you lock Windows.", 9f, sub: true, gap: 24);
        p.AddText("Vault file: " + _vault.FilePath, 9f, sub: true, gap: 6);
    }

    SettingRow AddRow(Page p, string glyph, string title, string description, Action click, int gap)
    {
        var row = new SettingRow(glyph, title, description);
        row.Click += (_, _) => click();
        return p.Add(row, gap, row.Measure);
    }

    void OpenSettings()
    {
        ClearSecrets();
        _syncingStartup = true;
        try { _startup.Checked = Startup.IsEnabled(); } catch { }
        _helloToggle.Checked = _vault.HelloEnabled;
        _syncingStartup = false;
        _backupRow.Description = LastBackupText();
        Show(_settingsPage);
    }

    // =====================================================================
    // Change master password page
    // =====================================================================

    InputBox _changeCurrent = null!, _changeNew = null!, _changeConfirm = null!;
    PillButton _changeGo = null!;

    void BuildChangePage()
    {
        var p = _changePage = new Page("Change master password", "Settings", _tips, OpenSettings);
        p.AddLabel("Current master password", gap: 4);
        _changeCurrent = p.AddInput(Theme.GKey, "Your current master password", secret: true);
        p.AddLabel("New master password");
        _changeNew = p.AddInput(Theme.GKey, "At least 10 characters", secret: true);
        p.AddLabel("Type the new one again");
        _changeConfirm = p.AddInput(Theme.GKey, "Same as above", secret: true);
        p.AddText("Use a long passphrase, for example 4–5 random words. It's the only thing protecting your passwords " +
                  "if someone copies the vault file. If you forget it, your passwords can't be recovered.", 9f, sub: true, gap: 14);
        _changeGo = Button("Change password", true, 170, Theme.GCheck);
        var cancel = Button("Cancel", false, 100);
        _changeGo.Click += (_, _) => ChangeMaster();
        cancel.Click += (_, _) => OpenSettings();
        p.SetButtons(null, _changeGo, cancel);
        p.DefaultAction = ChangeMaster;
    }

    void OpenChangeMaster()
    {
        ClearSecrets();
        Show(_changePage, _changeCurrent.Box);
    }

    async void ChangeMaster()
    {
        if (_working) return;
        string current = _changeCurrent.Box.Text, next = _changeNew.Box.Text;
        if (current.Length == 0) { ShowMessage("Type your current master password.", Toast.Kind.Error); return; }
        if (next.Length < 10) { ShowMessage("The new master password needs at least 10 characters.", Toast.Kind.Error); return; }
        if (next != _changeConfirm.Box.Text) { ShowMessage("The two new passwords don't match.", Toast.Kind.Error); return; }

        _working = true;
        _changeGo.Enabled = false;
        _changeGo.Text = "Changing…";
        string? error = null, helloNote = null;
        bool hello = _vault.HelloEnabled;
        try
        {
            if (!await Task.Run(() => _vault.VerifyMaster(current))) error = "That isn't your current master password.";
            else await Task.Run(() => _vault.ChangeMaster(next));
        }
        catch (Exception ex) { error = "Couldn't change the master password: " + ex.Message; }
        if (error == null && hello && !IsDisposed)
        {
            // Windows Hello holds the old vault key; wrap the new one (Windows asks for your fingerprint, face or PIN).
            _changeGo.Text = "Waiting for Windows Hello…";
            TopMost = false;
            try { await _vault.EnableHelloAsync(); }
            catch (Exception ex)
            {
                _vault.DisableHello();
                helloNote = (ex is HelloException { Problem: HelloProblem.Canceled } ? "Windows Hello was cancelled" : ex.Message.TrimEnd('.'))
                            + ", so Windows Hello unlock is off. Turn it on again here.";
            }
            if (IsDisposed) return;
            TopMost = true;
            Activate();
        }
        _working = false;
        if (IsDisposed) return;
        _changeGo.Enabled = true;
        _changeGo.Text = "Change password";
        if (error != null) { ShowMessage(error, Toast.Kind.Error); return; }
        OpenSettings();
        ShowMessage(helloNote == null ? "Master password changed." : "Master password changed. " + helloNote,
                    helloNote == null ? Toast.Kind.Success : Toast.Kind.Info);
    }

    // =====================================================================
    // Turn on Windows Hello page
    // =====================================================================

    InputBox _helloMaster = null!;
    PillButton _helloGo = null!;

    void BuildHelloPage()
    {
        var p = _helloPage = new Page("Unlock with Windows Hello", "Settings", _tips, OpenSettings);
        p.AddText("Open TrayVault with your fingerprint or face instead of typing your master password.", 10f, gap: 4);
        p.AddLabel("Master password");
        _helloMaster = p.AddInput(Theme.GKey, "Type your master password to confirm", secret: true);
        p.AddText("Next, Windows asks for your fingerprint, face or PIN. TrayVault then keeps a copy of your vault key that " +
                  "only Windows Hello on this PC can open. It never leaves this PC, and copying the vault file elsewhere won't open it.",
                  9f, sub: true, gap: 14);
        p.AddText("Good to know", 9.5f, bold: true, gap: 14);
        p.AddText("• Your Windows Hello PIN also unlocks TrayVault — Windows always offers it as a fallback.\n" +
                  "• Your master password always works too, and TrayVault asks for it if Windows Hello is reset.\n" +
                  "• After you change your master password, Windows asks for Windows Hello once more to keep this on.",
                  9f, sub: true, gap: 6);
        _helloGo = Button("Turn on", true, 130, GHello);
        var cancel = Button("Cancel", false, 100);
        _helloGo.Click += (_, _) => EnableHello();
        cancel.Click += (_, _) => OpenSettings();
        p.SetButtons(null, _helloGo, cancel);
        p.DefaultAction = EnableHello;
    }

    void OpenHello()
    {
        ClearSecrets();
        Show(_helloPage, _helloMaster.Box);
    }

    async void EnableHello()
    {
        if (_working) return;
        string master = _helloMaster.Box.Text;
        if (master.Length == 0) { ShowMessage("Type your master password.", Toast.Kind.Error); return; }

        _working = true;
        _helloGo.Enabled = false;
        _helloGo.Text = "Checking…";
        string? error = null;
        try
        {
            if (!await Task.Run(() => _vault.VerifyMaster(master))) error = "That isn't your master password.";
            else if (!await WindowsHello.IsAvailableAsync())
                error = "Windows Hello isn't set up on this PC. Set up a fingerprint, face or PIN in Windows Settings → Accounts → Sign-in options, then try again.";
            else if (!IsDisposed)
            {
                _helloGo.Text = "Waiting…";
                TopMost = false;
                try { await _vault.EnableHelloAsync(); }
                finally { if (!IsDisposed) { TopMost = true; Activate(); } }
            }
        }
        catch (HelloException ex) when (ex.Problem == HelloProblem.Canceled) { error = "Windows Hello was cancelled, so it wasn't turned on."; }
        catch (Exception ex) { error = "Couldn't turn on Windows Hello: " + ex.Message; }
        _working = false;
        if (IsDisposed) return;
        _helloGo.Enabled = true;
        _helloGo.Text = "Turn on";
        if (error != null) { _helloMaster.Box.SelectAll(); ShowMessage(error, Toast.Kind.Error); return; }
        OpenSettings();
        ShowMessage("Windows Hello unlock is on. Next time, just use your fingerprint or face.", Toast.Kind.Success);
    }

    // =====================================================================
    // Backup page
    // =====================================================================

    InputBox _backupFolder = null!;
    ChoiceChips _backupChips = null!;
    readonly Dictionary<string, string> _backupPlaces = new();
    TextBlock _backupLast = null!;

    static string LastBackupText() =>
        DateTime.TryParse(AppSettings.Get("LastBackup"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
            ? $"Last backup: {t:d MMM yyyy, HH:mm}"
            : "No backup yet — save an encrypted copy to a USB drive or another disk";

    void BuildBackupPage()
    {
        var p = _backupPage = new Page("Back up vault", "Settings", _tips, OpenSettings);
        p.AddText("Saves an encrypted copy of all your passwords. It opens on any PC, but only with the master password " +
                  "you have now — so keep it somewhere safe away from this PC, like a USB drive or another disk.", 10f, gap: 4);
        p.AddLabel("Save to folder");
        _backupFolder = p.AddInput(GFolder, @"For example E:\TrayVault Backups");
        _backupChips = new ChoiceChips();
        p.Add(_backupChips, 10, _backupChips.Measure);
        _backupChips.Picked += label => { if (_backupPlaces.TryGetValue(label, out var f)) _backupFolder.Box.Text = f; };
        _backupFolder.Box.TextChanged += (_, _) =>
            _backupChips.Selected = _backupPlaces.FirstOrDefault(kv => string.Equals(kv.Value, _backupFolder.Box.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Key;
        p.AddText("Plug in a USB drive and it shows up here the next time you open this page.", 9f, sub: true, gap: 4);
        _backupLast = p.AddText("", 9f, sub: true, gap: 14);
        p.AddText("Cloud folders such as OneDrive can't be used — TrayVault keeps your passwords off the cloud. " +
                  "If you change your master password later, make a new backup: an older backup still opens only with the old password.",
                  9f, sub: true, gap: 6);
        var go = Button("Back up now", true, 150, GSave);
        var cancel = Button("Cancel", false, 100);
        go.Click += (_, _) => DoBackup();
        cancel.Click += (_, _) => OpenSettings();
        p.SetButtons(null, go, cancel);
        p.DefaultAction = DoBackup;
    }

    void OpenBackup()
    {
        ClearSecrets();
        _backupPlaces.Clear();
        foreach (var (label, folder) in BackupPlaces.Suggestions()) _backupPlaces.TryAdd(label, folder);
        _backupChips.SetItems(_backupPlaces.Keys);
        string? saved = AppSettings.Get("BackupFolder");
        _backupFolder.Box.Text = saved ?? _backupPlaces.Values.FirstOrDefault() ?? "";
        _backupChips.Selected = _backupPlaces.FirstOrDefault(kv => string.Equals(kv.Value, _backupFolder.Box.Text, StringComparison.OrdinalIgnoreCase)).Key;
        _backupLast.Text = LastBackupText() + (AppSettings.Get("LastBackupFile") is { } last ? "\n" + last : "");
        _backupPage.Relayout();
        Show(_backupPage, _backupFolder.Box);
    }

    void DoBackup()
    {
        string folder = _backupFolder.Box.Text.Trim().Trim('"');
        if (folder.Length == 0) { ShowMessage("Choose a folder for the backup.", Toast.Kind.Error); return; }
        if (!Path.IsPathFullyQualified(folder)) { ShowMessage(@"Type a full folder path, for example E:\TrayVault Backups.", Toast.Kind.Error); return; }
        if (BackupPlaces.CloudName(folder) is { } cloud)
        { ShowMessage($"That folder syncs to {cloud}. Choose a USB drive or a local disk instead.", Toast.Kind.Error); return; }
        string? root = Path.GetPathRoot(folder);
        if (root == null || !Directory.Exists(root)) { ShowMessage($"Drive {root?.TrimEnd('\\')} isn't connected.", Toast.Kind.Error); return; }

        string path;
        try { path = _vault.WriteBackup(folder); }
        catch (Exception ex) { ShowMessage("Couldn't save the backup: " + ex.Message, Toast.Kind.Error); return; }

        AppSettings.Set("BackupFolder", folder);
        AppSettings.Set("LastBackup", DateTime.Now.ToString("o"));
        AppSettings.Set("LastBackupFile", path);
        bool sameDisk = BackupPlaces.SameDisk(folder, _vault.FilePath);
        OpenSettings();
        ShowMessage($"Backup saved: {path}" + (sameDisk ? "\nIt's on the same disk as TrayVault — a USB drive or another disk is safer." : ""),
                    sameDisk ? Toast.Kind.Info : Toast.Kind.Success);
    }

    // =====================================================================
    // Restore page (from Settings, or from the first-run screen on a new PC)
    // =====================================================================

    InputBox _restoreFile = null!, _restoreMaster = null!;
    ChoiceChips _restoreChips = null!;
    readonly Dictionary<string, string> _restoreFound = new();
    TextBlock _restoreIntro = null!;
    PillButton _restoreGo = null!;
    bool _restoreArmed;

    void BuildRestorePage()
    {
        var p = _restorePage = new Page("Restore from backup", "Settings", _tips, () => { if (_vault.IsUnlocked) OpenSettings(); else ShowLocked(); });
        _restoreIntro = p.AddText("", 10f, gap: 4);
        p.AddLabel("Backup file");
        _restoreFile = p.AddInput(GFile, @"For example E:\TrayVault Backups\TrayVault-backup-2026-12-31-1530.tvbackup");
        _restoreChips = new ChoiceChips();
        p.Add(_restoreChips, 10, _restoreChips.Measure);
        _restoreChips.Picked += label => { if (_restoreFound.TryGetValue(label, out var f)) _restoreFile.Box.Text = f; };
        _restoreFile.Box.TextChanged += (_, _) =>
        {
            _restoreChips.Selected = _restoreFound.FirstOrDefault(kv => string.Equals(kv.Value, _restoreFile.Box.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Key;
            DisarmRestore();
        };
        p.AddLabel("Master password of the backup");
        _restoreMaster = p.AddInput(Theme.GKey, "The master password you had when the backup was made", secret: true);
        p.AddText("Backups are found automatically in “TrayVault Backups” on USB drives, other disks and Documents. " +
                  "For a backup somewhere else, type or paste the full path of the .tvbackup file.", 9f, sub: true, gap: 14);
        _restoreGo = Button("Restore", true, 130, GRestore);
        var cancel = Button("Cancel", false, 100);
        _restoreGo.Click += (_, _) => DoRestore();
        cancel.Click += (_, _) => _restorePage.Back?.Invoke();
        p.SetButtons(null, _restoreGo, cancel);
        p.DefaultAction = DoRestore;
    }

    void DisarmRestore()
    {
        _restoreArmed = false;
        _restoreGo.Danger = false;
        _restoreGo.Text = "Restore";
    }

    void OpenRestore()
    {
        ClearSecrets();
        bool unlocked = _vault.IsUnlocked;
        _restorePage.Subtitle = unlocked ? "Settings" : "TrayVault";
        _restoreIntro.Text = unlocked
            ? "Replaces the passwords in TrayVault with the ones in a backup. Your master password stays the same. " +
              "A copy of your current vault is kept as vault.before-restore.dat."
            : "Bring back your passwords from a backup — for example on a new PC. " +
              "Your master password becomes the one the backup was made with.";
        var folders = BackupPlaces.Suggestions().Select(s => s.Folder).ToList();
        if (AppSettings.Get("BackupFolder") is { } saved) folders.Insert(0, saved);
        _restoreFound.Clear();
        foreach (var f in BackupPlaces.Find(folders))
        {
            string label = $"{f.LastWriteTime:d MMM yyyy, HH:mm} · {Path.GetPathRoot(f.FullName)?.TrimEnd('\\')}";
            for (int i = 2; _restoreFound.ContainsKey(label); i++) label = $"{f.LastWriteTime:d MMM yyyy, HH:mm} ({i}) · {Path.GetPathRoot(f.FullName)?.TrimEnd('\\')}";
            _restoreFound[label] = f.FullName;
        }
        _restoreChips.SetItems(_restoreFound.Keys);
        _restoreFile.Box.Text = _restoreFound.Values.FirstOrDefault() ?? "";
        DisarmRestore();
        _restorePage.Relayout();
        Show(_restorePage, _restoreFile.Box.Text.Length > 0 ? _restoreMaster.Box : _restoreFile.Box);
    }

    async void DoRestore()
    {
        if (_working) return;
        string file = _restoreFile.Box.Text.Trim().Trim('"'), pw = _restoreMaster.Box.Text;
        if (file.Length == 0) { ShowMessage("Choose the backup file to restore.", Toast.Kind.Error); return; }
        if (!File.Exists(file)) { ShowMessage("That backup file wasn't found. Check the path, or connect the drive.", Toast.Kind.Error); return; }
        if (pw.Length == 0) { ShowMessage("Type the master password the backup was made with.", Toast.Kind.Error); return; }
        bool unlocked = _vault.IsUnlocked;
        if (unlocked && !_restoreArmed)
        {
            _restoreArmed = true;
            _restoreGo.Danger = true;
            _restoreGo.Text = "Replace all";
            ShowMessage($"This replaces all {_vault.Entries.Count} passwords in TrayVault with the ones in the backup. Click “Replace all” to continue.", Toast.Kind.Info);
            return;
        }

        _working = true;
        _restoreGo.Enabled = false;
        _restoreGo.Text = "Restoring…";
        string? error = null;
        int count = 0;
        try
        {
            var backup = await Task.Run(() => Vault.OpenBackup(file, pw));
            if (backup == null) error = "That isn't the master password this backup was made with.";
            else
            {
                count = backup.Entries.Count;
                if (unlocked) _vault.RestoreEntries(backup);
                else if (!await Task.Run(() => _vault.CreateFromBackup(backup, pw))) error = "The restored vault couldn't be opened.";
            }
        }
        catch (Exception ex) { error = "Couldn't restore: " + ex.Message; }
        _working = false;
        if (IsDisposed) return;
        _restoreGo.Enabled = true;
        DisarmRestore();
        if (error != null) { _restoreMaster.Box.SelectAll(); _restoreMaster.Box.Focus(); ShowMessage(error, Toast.Kind.Error); return; }
        if (!unlocked) VaultStateChanged?.Invoke();
        ShowList();
        ShowMessage(unlocked
            ? $"Restored {count} passwords from the backup. Your master password hasn't changed."
            : $"Restored {count} passwords. Your master password is the one the backup was made with.", Toast.Kind.Success);
    }

    // =====================================================================
    // Import page
    // =====================================================================

    TextArea _importArea = null!;

    void BuildImportPage()
    {
        var p = _importPage = new Page("Import passwords", "Settings", _tips, OpenSettings);
        p.AddText("Paste your passwords below, one per line:", gap: 4);
        p.AddText("name, username, password, category", 10f, bold: true, gap: 6);
        p.AddText("The category is optional. A CSV export from a browser (with a “password” column) also works. " +
                  "Lines starting with # are skipped.", 9f, sub: true, gap: 6);
        _importArea = new TextArea();
        p.Add(_importArea, 12, _ => Math.Max(S(220), Height - S(520)));
        p.AddText("Tip: open the old file in Notepad, press Ctrl+A and Ctrl+C, then paste here with Ctrl+V. " +
                  "Afterwards delete the old file, because it still has your passwords in plain text.", 9f, sub: true, gap: 10);
        var go = Button("Import", true, 120, "\uE8B5");
        var cancel = Button("Cancel", false, 100);
        go.Click += (_, _) => Import();
        cancel.Click += (_, _) => OpenSettings();
        p.SetButtons(null, go, cancel);
        p.DefaultAction = Import;
    }

    void OpenImport()
    {
        ClearSecrets();
        Show(_importPage, _importArea.Box);
    }

    void Import()
    {
        var lines = _importArea.Box.Text.Split('\n').Select(l => l.TrimEnd('\r'));
        var (entries, skipped) = Importer.Parse(lines);
        if (entries.Count == 0) { ShowMessage("No passwords found. Check that each line looks like: name, username, password", Toast.Kind.Error); return; }
        _vault.Entries.AddRange(entries);
        if (!TrySave()) { foreach (var e in entries) _vault.Entries.Remove(e); return; }
        SecureClipboard.ClearNow();   // the pasted text may still be on the clipboard
        ShowList();
        ShowMessage($"Imported {entries.Count} password{(entries.Count == 1 ? "" : "s")}" +
                    (skipped > 0 ? $" ({skipped} incomplete line{(skipped == 1 ? "" : "s")} skipped)." : ".") +
                    " Remember to delete the file you copied them from.", Toast.Kind.Success);
    }

    // =====================================================================
    // Rename category page
    // =====================================================================

    ChoiceChips _renameFrom = null!;
    InputBox _renameTo = null!;

    void BuildRenamePage()
    {
        var p = _renamePage = new Page("Rename a category", "Settings", _tips, OpenSettings);
        p.AddLabel("Category to rename", gap: 4);
        _renameFrom = new ChoiceChips();
        p.Add(_renameFrom, 8, _renameFrom.Measure);
        _renameFrom.Picked += c => { _renameTo.Box.Text = c; _renameTo.Box.SelectAll(); _renameTo.Box.Focus(); };
        p.AddLabel("New name", gap: 20);
        _renameTo = p.AddInput("\uE8AC", "New category name");
        p.AddText("Type the name of another category to merge the two.", 9f, sub: true, gap: 8);
        var go = Button("Rename", true, 120, Theme.GCheck);
        var cancel = Button("Cancel", false, 100);
        go.Click += (_, _) => RenameCategory();
        cancel.Click += (_, _) => OpenSettings();
        p.SetButtons(null, go, cancel);
        p.DefaultAction = RenameCategory;
    }

    void OpenRename()
    {
        ClearSecrets();
        var used = Categories.Sorted(_vault.Entries).Select(e => e.Category).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (used.Count == 0) { ShowMessage("Add a password first — there are no categories to rename yet."); return; }
        _renameFrom.SetItems(used);
        string? from = _rail.SelectedCategory ?? used[0];
        _renameFrom.Selected = from;
        _renameTo.Box.Text = from;
        _renamePage.Relayout();
        Show(_renamePage, _renameTo.Box);
    }

    void RenameCategory()
    {
        string? from = _renameFrom.Selected;
        string to = _renameTo.Box.Text.Trim();
        if (from == null) { ShowMessage("Pick the category to rename.", Toast.Kind.Error); return; }
        if (to.Length == 0) { ShowMessage("Type the new name.", Toast.Kind.Error); return; }
        to = Categories.All(_vault.Entries).FirstOrDefault(c => string.Equals(c, to, StringComparison.CurrentCultureIgnoreCase)) ?? to;
        var affected = _vault.Entries.Where(e => string.Equals(e.Category, from, StringComparison.CurrentCultureIgnoreCase)).ToList();
        foreach (var e in affected) e.Category = to;
        if (!TrySave()) { foreach (var e in affected) e.Category = from; return; }
        ShowList();
        ShowMessage($"“{from}” is now “{to}” ({affected.Count} password{(affected.Count == 1 ? "" : "s")}).", Toast.Kind.Success);
    }

    // =====================================================================
    // Keyboard
    // =====================================================================

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool handled = true;
        if (_current is Page page)
        {
            if (e.KeyCode == Keys.Escape) page.Back?.Invoke();
            else if (e.KeyCode == Keys.Enter && !_importArea.Box.Focused && !_editNotes.Box.Focused) page.DefaultAction?.Invoke();
            else handled = false;
        }
        else if (_current == _lockedView)
        {
            if (e.KeyCode == Keys.Escape) Dismiss();
            else if (e.KeyCode == Keys.Enter) TryUnlock();
            else handled = false;
        }
        else switch (e.KeyCode)
        {
            case Keys.Escape: Dismiss(); break;
            case Keys.Down when !e.Control: _list.MoveSelection(1); break;
            case Keys.Up when !e.Control: _list.MoveSelection(-1); break;
            case Keys.PageDown: _list.Page(1); break;
            case Keys.PageUp: _list.Page(-1); break;
            case Keys.Enter when e.Control && _list.SelectedEntry is { } entry: Copy(entry, CopyWhat.Pin); break;
            case Keys.Enter when _list.SelectedEntry is { } entry: Copy(entry, e.Shift ? CopyWhat.Username : CopyWhat.Password); break;
            case Keys.D when e.Control && _list.SelectedEntry is { } entry: ToggleFavorite(entry); break;
            case Keys.E when e.Control && _list.SelectedEntry is { } entry: OpenEdit(entry); break;
            case Keys.N when e.Control: OpenEdit(null); break;
            case Keys.Up when e.Control: _rail.Step(-1); break;
            case Keys.Down when e.Control: _rail.Step(1); break;
            case Keys.Left when e.Control: _rail.Step(-1); break;
            case Keys.Right when e.Control: _rail.Step(1); break;
            default: handled = false; break;
        }
        if (handled) e.Handled = e.SuppressKeyPress = true;
    }

    // =====================================================================
    // Show / hide animation (slides in from the taskbar edge)
    // =====================================================================

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var screen = Screen.FromPoint(Cursor.Position);
        Rectangle area = screen.WorkingArea, bounds = screen.Bounds;
        int gap = S(12), slide = S(48);

        Point final;
        Size offset;
        if (area.Top > bounds.Top)            // taskbar at top
        { final = new Point(area.Right - Width - gap, area.Top + gap); offset = new Size(0, -slide); }
        else if (area.Left > bounds.Left)     // taskbar at left
        { final = new Point(area.Left + gap, area.Bottom - Height - gap); offset = new Size(-slide, 0); }
        else if (area.Right < bounds.Right)   // taskbar at right
        { final = new Point(area.Right - Width - gap, area.Bottom - Height - gap); offset = new Size(slide, 0); }
        else                                  // bottom (default, also auto-hide)
        { final = new Point(area.Right - Width - gap, area.Bottom - Height - gap); offset = new Size(0, slide); }

        _finalLocation = final;
        _hiddenLocation = final + offset;
        if (NoAnimation) { Location = final; return; }
        Location = _hiddenLocation;
        Opacity = 0;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        if (_current == _lockedView) _password.Box.Focus();
        else if (_current == _listView) _search.Box.Focus();
        if (!NoAnimation) { _animClock.Restart(); _animTimer.Start(); }
        if (_current == _lockedView && HelloOnLock && !NoAutoClose) BeginInvoke(() => UnlockWithHello(auto: true));
    }

    void AnimateStep()
    {
        double duration = _closing ? 120 : 260;
        double t = Math.Min(1, _animClock.Elapsed.TotalMilliseconds / duration);
        if (!_closing)
        {
            double ease = 1 - Math.Pow(1 - t, 4);        // ease-out quart, like Windows flyouts
            Location = Lerp(_hiddenLocation, _finalLocation, ease);
            Opacity = Math.Min(1, t * 1.8);
        }
        else
        {
            double ease = t * t;
            Location = Lerp(_finalLocation, _hiddenLocation, ease * 0.5);
            Opacity = 1 - t;
        }
        if (t >= 1)
        {
            _animTimer.Stop();
            if (_closing) Close();
            else Opacity = 1;
        }
    }

    static Point Lerp(Point a, Point b, double t) =>
        new((int)Math.Round(a.X + (b.X - a.X) * t), (int)Math.Round(a.Y + (b.Y - a.Y) * t));

    protected override void OnActivated(EventArgs e) { base.OnActivated(e); _activatedOnce = true; }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // Clicking elsewhere closes the panel from the list or lock screen, like other tray flyouts.
        // On a form page it stays open, so you can copy something from another app and come back.
        if (!NoAutoClose && _activatedOnce && !_working && (_current == _listView || _current == _lockedView)) Dismiss();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ClearSecrets();
        base.OnFormClosed(e);
    }

    /// <summary>Closes with a quick slide/fade out.</summary>
    public void Dismiss()
    {
        if (_closing || IsDisposed) return;
        _closing = true;
        if (NoAnimation || !Visible) { Close(); return; }
        _animClock.Restart();
        _animTimer.Start();
    }

    // =====================================================================
    // Screenshots (self-test only)
    // =====================================================================

    internal void ShowPageForScreens(string page, Entry? entry)
    {
        switch (page)
        {
            case "edit": OpenEdit(entry); break;
            case "add": OpenEdit(null); break;
            case "reveal-ask": OpenReveal(entry!); break;
            case "reveal-shown":
                OpenReveal(entry!);
                _revealUser.Text = entry!.Username;
                _revealPass.Text = "S4mple-Passw0rd!";
                _revealPin.Text = entry.Pin;
                _revealNotes.Text = entry.Notes;
                _revealLeft = 27;
                _revealCountdown.Text = $"Hidden again in {_revealLeft} seconds.";
                SetRevealStage(true);
                break;
            case "settings": OpenSettings(); break;
            case "change": OpenChangeMaster(); break;
            case "import": OpenImport(); break;
            case "rename": OpenRename(); break;
            case "hello": OpenHello(); break;
            case "backup": OpenBackup(); break;
            case "restore": OpenRestore(); break;
            case "toast": ShowList(); ShowMessage("“Office PC” saved.", Toast.Kind.Success); break;
        }
    }
}
