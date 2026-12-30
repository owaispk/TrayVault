using System.Diagnostics;

namespace TrayVault;

/// <summary>
/// Windows 11–style tray flyout: slides up from the taskbar, unlock screen when locked,
/// searchable list of entries grouped by category when unlocked.
/// </summary>
sealed class FlyoutForm : Form
{
    public enum Outcome { None, Add, Manage, Import, ChangeMaster, Lock, Exit, Reveal, Edit }

    public Outcome Result { get; private set; }
    /// <summary>The entry for Outcome.Reveal / Outcome.Edit.</summary>
    public Entry? ResultEntry { get; private set; }
    public bool NoAnimation;   // for screenshots/tests
    public bool NoAutoClose;   // for screenshots/tests
    public event Action? Unlocked;

    readonly Vault _vault;
    readonly int _clipboardSeconds;
    readonly ToolTip _tips = new() { InitialDelay = 400 };

    // unlocked view
    readonly Panel _listView = new() { Dock = DockStyle.Fill };
    Canvas _header = null!;
    InputBox _search = null!;
    CategoryRail _rail = null!;
    EntryList _list = null!;
    IconButton _moreButton = null!;

    // locked view
    readonly Canvas _lockedView = new() { Dock = DockStyle.Fill };
    InputBox _password = null!;
    PillButton _unlockButton = null!;
    string _lockError = "";
    int _failures;
    bool _unlocking;

    // animation
    readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 8 };
    readonly Stopwatch _animClock = new();
    Point _finalLocation, _hiddenLocation;
    bool _closing, _activatedOnce;

    int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);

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

        // Full height of the screen (minus the taskbar and a small margin), wide enough for the category rail.
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(600), area.Width - S(24)), area.Height - S(24));

        BuildListView();
        BuildLockedView();
        Controls.Add(_listView);
        Controls.Add(_lockedView);
        ShowView(_vault.IsUnlocked);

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
        if (disposing) { _animTimer.Dispose(); _tips.Dispose(); }
        base.Dispose(disposing);
    }

    // =====================================================================
    // Unlocked view
    // =====================================================================

    void BuildListView()
    {
        _header = new Canvas { Dock = DockStyle.Top, Height = S(68) };
        _header.Painter = PaintHeader;
        var lockButton = new IconButton(Theme.GLock, "Lock now", _tips) { Size = new Size(S(36), S(36)) };
        _moreButton = new IconButton(Theme.GMore, "More options", _tips) { Size = new Size(S(36), S(36)) };
        lockButton.Click += (_, _) => Finish(Outcome.Lock);
        _moreButton.Click += (_, _) => ShowMoreMenu();
        _header.Controls.Add(lockButton);
        _header.Controls.Add(_moreButton);
        _header.Resize += (_, _) =>
        {
            _moreButton.Location = new Point(_header.Width - S(14) - _moreButton.Width, S(16));
            lockButton.Location = new Point(_moreButton.Left - S(4) - lockButton.Width, S(16));
        };

        var searchWrap = new Panel { Dock = DockStyle.Top, Height = S(52), Padding = new Padding(S(16), S(2), S(16), S(12)), BackColor = Theme.Window };
        _search = new InputBox(Theme.GSearch, "Search passwords") { Dock = DockStyle.Fill };
        searchWrap.Controls.Add(_search);

        _rail = new CategoryRail { Dock = DockStyle.Left, Width = S(196) };

        var separatorTop = new Canvas { Dock = DockStyle.Top, Height = 1 };
        separatorTop.Painter = (g, c) => { using var p = new Pen(Theme.Stroke); g.DrawLine(p, 0, 0, c.Width, 0); };

        _list = new EntryList(_tips) { Dock = DockStyle.Fill };

        var hint = new Canvas { Dock = DockStyle.Bottom, Height = S(28) };
        hint.Painter = (g, c) => TextRenderer.DrawText(g, "Enter  copy     Shift+Enter  username     Ctrl+D  favorite     Right-click  more",
            Theme.Ui(8.5f), c.ClientRectangle, Theme.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        var footer = new Canvas { Dock = DockStyle.Bottom, Height = S(64) };
        footer.Painter = (g, c) =>
        {
            using var back = new SolidBrush(Theme.Dark ? Theme.Blend(Theme.Window, Color.Black, 0.18f) : Theme.Blend(Theme.Window, Color.Black, 0.025f));
            g.FillRectangle(back, c.ClientRectangle);
            using var p = new Pen(Theme.Stroke);
            g.DrawLine(p, 0, 0, c.Width, 0);
        };
        var add = new PillButton("Add password", primary: true, glyph: Theme.GAdd) { Size = new Size(S(160), S(34)) };
        var manage = new PillButton("Manage", primary: false, glyph: Theme.GList) { Size = new Size(S(112), S(34)) };
        add.Click += (_, _) => Finish(Outcome.Add);
        manage.Click += (_, _) => Finish(Outcome.Manage);
        footer.Controls.Add(add);
        footer.Controls.Add(manage);
        footer.Resize += (_, _) =>
        {
            int y = (footer.Height - add.Height) / 2;
            add.Location = new Point(footer.Width - S(16) - add.Width, y);
            manage.Location = new Point(add.Left - S(8) - manage.Width, y);
        };

        // Body: category rail on the left, entries on the right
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
        _list.EntryActivated += (entry, part) => { if (part == 3) ToggleFavorite(entry); else Copy(entry, part == 1); };
        _list.EntryMenu += ShowEntryMenu;
    }

    void PaintHeader(Graphics g, Canvas c)
    {
        // app badge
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

    void RefreshData()
    {
        UpdateRail();
        ApplyFilter();
        _header.Invalidate();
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
        bool favOnly = _rail.FavoritesSelected;
        bool Match(string s) => s.Contains(q, StringComparison.CurrentCultureIgnoreCase);

        var items = Categories.Sorted(_vault.Entries).Where(e =>
            (cat == null || string.Equals(e.Category, cat, StringComparison.CurrentCultureIgnoreCase)) &&
            (!favOnly || e.Favorite) &&
            (q.Length == 0 || Match(e.Name) || Match(e.Username) || Match(e.Category)));

        bool empty = _vault.Entries.Count == 0;
        _list.EmptyTitle = empty ? "No passwords yet" : "No matches";
        _list.EmptyHint = empty ? "Click “Add password” below to save your first one." : "Try a different search or category.";
        // First screen (no search, "All"): favorites are pinned in their own group at the top.
        _list.SetEntries(items, groupHeaders: cat == null, favoritesFirst: q.Length == 0 && !favOnly, keep: keep);
    }

    void ToggleFavorite(Entry entry)
    {
        entry.Favorite = !entry.Favorite;
        try { _vault.Save(); }
        catch (Exception ex)
        {
            entry.Favorite = !entry.Favorite;
            MessageBox.Show(this, "Could not save the vault:\n" + ex.Message, "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        UpdateRail();
        ApplyFilter(entry);
    }

    void ShowEntryMenu(Entry entry, Point at)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Copy password", null, (_, _) => Copy(entry, false));
        if (!string.IsNullOrEmpty(entry.Username))
            menu.Items.Add("Copy username", null, (_, _) => Copy(entry, true));
        menu.Items.Add("Show password…", null, (_, _) => { ResultEntry = entry; Finish(Outcome.Reveal); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(entry.Favorite ? "Remove from favorites" : "Add to favorites", null, (_, _) => ToggleFavorite(entry));
        menu.Items.Add("Edit…", null, (_, _) => { ResultEntry = entry; Finish(Outcome.Edit); });
        Theme.StyleMenu(menu);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_list, at);
    }

    void Copy(Entry entry, bool username)
    {
        if (username && string.IsNullOrEmpty(entry.Username)) { System.Media.SystemSounds.Beep.Play(); return; }
        try
        {
            SecureClipboard.Copy(username ? entry.Username : entry.Password, _clipboardSeconds);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Couldn't copy to the clipboard: " + ex.Message, "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _list.ShowCopied(entry, username);
        var t = new System.Windows.Forms.Timer { Interval = 700 };
        t.Tick += (_, _) => { t.Dispose(); Dismiss(); };
        t.Start();
    }

    void ShowMoreMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Manage passwords…", null, (_, _) => Finish(Outcome.Manage));
        menu.Items.Add("Import from CSV file…", null, (_, _) => Finish(Outcome.Import));
        menu.Items.Add("Change master password…", null, (_, _) => Finish(Outcome.ChangeMaster));
        menu.Items.Add(new ToolStripSeparator());
        var startup = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = Startup.IsEnabled() };
        startup.CheckedChanged += (_, _) => { try { Startup.Set(startup.Checked); } catch { } };
        menu.Items.Add(startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit TrayVault", null, (_, _) => Finish(Outcome.Exit));
        Theme.StyleMenu(menu);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_moreButton, new Point(_moreButton.Width, _moreButton.Height), ToolStripDropDownDirection.BelowLeft);
    }

    // =====================================================================
    // Locked view
    // =====================================================================

    void BuildLockedView()
    {
        _password = new InputBox(Theme.GKey, "Master password", secret: true);
        _unlockButton = new PillButton("Unlock", primary: true);
        _unlockButton.Click += (_, _) => TryUnlock();
        _lockedView.Controls.Add(_password);
        _lockedView.Controls.Add(_unlockButton);
        _lockedView.Painter = PaintLocked;
        _lockedView.Resize += (_, _) => LayoutLocked();
    }

    int LockedTop => Math.Max(S(40), (_lockedView.Height - S(420)) / 2);

    void LayoutLocked()
    {
        int w = Math.Min(S(360), _lockedView.Width - S(72)), x = (_lockedView.Width - w) / 2, top = LockedTop;
        _password.SetBounds(x, top + S(226), w, S(40));
        _unlockButton.SetBounds(x, top + S(300), w, S(40));
    }

    void PaintLocked(Graphics g, Canvas c)
    {
        int top = LockedTop;
        int d = S(84);
        var circle = new Rectangle((c.Width - d) / 2, top + S(20), d, d);
        using (var b = new SolidBrush(Theme.Alpha(Theme.Accent, Theme.Dark ? 38 : 28))) g.FillEllipse(b, circle);
        var inner = Rectangle.Inflate(circle, -S(12), -S(12));
        using (var b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, inner);
        Theme.Glyph(g, Theme.GLock, 22f, inner, Theme.OnAccent);

        TextRenderer.DrawText(g, "TrayVault is locked", Theme.Display(16), new Rectangle(0, top + S(124), c.Width, S(34)), Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, "Enter your master password to see your passwords.", Theme.Ui(10),
            new Rectangle(S(36), top + S(162), c.Width - S(72), S(44)), Theme.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);

        if (_lockError.Length > 0)
            TextRenderer.DrawText(g, _lockError, Theme.Ui(9.5f), new Rectangle(S(36), top + S(270), c.Width - S(72), S(26)), Theme.Danger,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        var foot = new Rectangle(0, c.Height - S(44), c.Width, S(24));
        string text = "Stored only on this PC · AES-256 encrypted";
        int tw = TextRenderer.MeasureText(text, Theme.Ui(8.5f)).Width;
        int gx = (c.Width - tw - S(20)) / 2;
        Theme.Glyph(g, Theme.GShield, 9f, new Rectangle(gx, foot.Y, S(16), foot.Height), Theme.SubText);
        TextRenderer.DrawText(g, text, Theme.Ui(8.5f), new Rectangle(gx + S(20), foot.Y, tw + 4, foot.Height), Theme.SubText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
    }

    void SetLockError(string text)
    {
        _lockError = text;
        _lockedView.Invalidate();
    }

    async void TryUnlock()
    {
        if (_unlocking) return;
        string pw = _password.Box.Text;
        if (pw.Length == 0) { SetLockError("Please enter your master password."); return; }

        _unlocking = true;
        _unlockButton.Enabled = false;
        _unlockButton.Text = "Unlocking…";
        SetLockError("");
        bool ok = false;
        try
        {
            ok = await Task.Run(() => _vault.TryUnlock(pw));
        }
        catch (Exception ex)
        {
            if (!IsDisposed) MessageBox.Show(this, ex.Message, "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        if (IsDisposed) return;

        if (ok)
        {
            _password.Box.Clear();
            _failures = 0;
            ShowView(true);
            Unlocked?.Invoke();
            _search.Box.Focus();
        }
        else
        {
            _failures++;
            SetLockError(_failures == 1 ? "That password isn't right. Try again." : $"That password isn't right ({_failures} attempts).");
            _password.Box.SelectAll();
            Shake();
            await Task.Delay(Math.Min(_failures, 5) * 600);   // slow down guessing
            if (IsDisposed) return;
        }
        _unlocking = false;
        _unlockButton.Enabled = true;
        _unlockButton.Text = "Unlock";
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

    void ShowView(bool unlocked)
    {
        _listView.Visible = unlocked;
        _lockedView.Visible = !unlocked;
        if (unlocked) RefreshData();
        else LayoutLocked();
    }

    // =====================================================================
    // Keyboard
    // =====================================================================

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool handled = true;
        if (e.KeyCode == Keys.Escape) Dismiss();
        else if (_lockedView.Visible)
        {
            if (e.KeyCode == Keys.Enter) TryUnlock();
            else handled = false;
        }
        else switch (e.KeyCode)
        {
            case Keys.Down when !e.Control: _list.MoveSelection(1); break;
            case Keys.Up when !e.Control: _list.MoveSelection(-1); break;
            case Keys.PageDown: _list.Page(1); break;
            case Keys.PageUp: _list.Page(-1); break;
            case Keys.Enter when _list.SelectedEntry is { } entry: Copy(entry, e.Shift); break;
            case Keys.D when e.Control && _list.SelectedEntry is { } entry: ToggleFavorite(entry); break;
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
        if (_lockedView.Visible) _password.Box.Focus(); else _search.Box.Focus();
        if (!NoAnimation) { _animClock.Restart(); _animTimer.Start(); }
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
        if (!NoAutoClose && _activatedOnce && !_unlocking) Dismiss();
    }

    void Finish(Outcome outcome)
    {
        Result = outcome;
        Dismiss();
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
}
