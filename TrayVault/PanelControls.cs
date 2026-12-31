namespace TrayVault;

/// <summary>Word-wrapped text painted by the theme (no native label).</summary>
sealed class TextBlock : FlatControl
{
    public Font TextFont = Theme.Ui(10);
    public Color? TextColor;

    public TextBlock(string text) { Text = text; BackColor = Theme.Window; }

    const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    public int Measure(int width) =>
        string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, TextFont, new Size(Math.Max(1, width), int.MaxValue), Flags).Height + S(2);

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Window);
        TextRenderer.DrawText(e.Graphics, Text, TextFont, ClientRectangle, TextColor ?? Theme.Text,
            Flags | TextFormatFlags.Left);
    }
}

/// <summary>Windows 11 style on/off switch with a label (and optional description).</summary>
sealed class ToggleSwitch : FlatControl
{
    bool _checked, _hover;
    public string Description = "";
    public event Action? CheckedChanged;

    public ToggleSwitch(string text, bool on) { Text = text; _checked = on; BackColor = Theme.Window; Cursor = Cursors.Hand; }

    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(); }
    }

    public int Measure(int width) => Description.Length > 0 ? S(58) : S(40);

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Checked = !Checked; base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);
        int sw = S(40), sh = S(20);
        var track = new RectangleF(Width - sw - S(2), (Height - sh) / 2f, sw, sh);
        if (_checked) Theme.FillRound(g, _hover ? Theme.AccentHover : Theme.Accent, track, sh / 2f);
        else
        {
            Theme.FillRound(g, _hover ? Theme.Hover : Theme.InputBg, track, sh / 2f);
            Theme.StrokeRound(g, Theme.SubText, track, sh / 2f);
        }
        float d = S(_hover ? 14 : 12);
        float cx = _checked ? track.Right - sh / 2f : track.X + sh / 2f;
        using (var b = new SolidBrush(_checked ? Theme.OnAccent : Theme.SubText))
            g.FillEllipse(b, cx - d / 2, track.Y + (sh - d) / 2, d, d);

        string state = _checked ? "On" : "Off";
        int stw = TextRenderer.MeasureText(state, Theme.Ui(9.5f)).Width;
        TextRenderer.DrawText(g, state, Theme.Ui(9.5f), new Rectangle((int)track.X - S(8) - stw, 0, stw, Height), Theme.SubText,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        int textW = (int)track.X - S(16) - stw;
        if (Description.Length == 0)
            TextRenderer.DrawText(g, Text, Theme.Ui(10), new Rectangle(0, 0, textW, Height), Theme.Text, LeftText);
        else
        {
            TextRenderer.DrawText(g, Text, Theme.Ui(10), new Rectangle(0, S(8), textW, S(22)), Theme.Text, LeftText);
            TextRenderer.DrawText(g, Description, Theme.Ui(8.5f), new Rectangle(0, S(30), textW, S(18)), Theme.SubText, LeftText);
        }
    }
}

/// <summary>Wrapping set of selectable chips (e.g. category picker).</summary>
sealed class ChoiceChips : FlatControl
{
    readonly List<string> _items = new();
    readonly List<Rectangle> _rects = new();
    int _hover = -1;
    string? _selected;
    public event Action<string>? Picked;

    public ChoiceChips() => BackColor = Theme.Window;

    public void SetItems(IEnumerable<string> items) { _items.Clear(); _items.AddRange(items); LayoutChips(Width); Invalidate(); }

    public string? Selected
    {
        get => _selected;
        set
        {
            _selected = _items.FirstOrDefault(i => string.Equals(i, value, StringComparison.CurrentCultureIgnoreCase));
            Invalidate();
        }
    }

    int ChipH => S(30);

    int LayoutChips(int width)
    {
        _rects.Clear();
        int x = 0, y = 0;
        foreach (var it in _items)
        {
            int w = TextRenderer.MeasureText(it, Theme.Ui(9.5f), Size.Empty, CenterText).Width + S(48);
            if (x > 0 && x + w > width) { x = 0; y += ChipH + S(8); }
            _rects.Add(new Rectangle(x, y, w, ChipH));
            x += w + S(8);
        }
        return _items.Count == 0 ? 0 : y + ChipH + S(2);
    }

    public int Measure(int width) => LayoutChips(width);

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutChips(Width); }

    int HitTest(Point p) => _rects.FindIndex(r => r.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h >= 0) { _selected = _items[h]; Invalidate(); Picked?.Invoke(_items[h]); }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);
        for (int i = 0; i < _items.Count && i < _rects.Count; i++)
        {
            var r = _rects[i];
            var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            bool sel = string.Equals(_items[i], _selected, StringComparison.CurrentCultureIgnoreCase);
            Theme.FillRound(g, sel ? Theme.Accent : i == _hover ? Theme.Hover : Theme.Card, rf, rf.Height / 2);
            if (!sel) Theme.StrokeRound(g, Theme.Stroke, rf, rf.Height / 2);
            var (glyph, color) = Theme.CategoryVisual(_items[i]);
            var icon = new Rectangle(r.X + S(10), r.Y, S(18), r.Height);
            if (glyph != null) Theme.Glyph(g, glyph, 9f, icon, sel ? Theme.OnAccent : color);
            else TextRenderer.DrawText(g, Theme.Initials(_items[i]), Theme.Semibold(7.5f), icon, sel ? Theme.OnAccent : color, CenterText);
            TextRenderer.DrawText(g, _items[i], sel ? Theme.Semibold(9.5f) : Theme.Ui(9.5f),
                new Rectangle(r.X + S(32), r.Y, r.Width - S(42), r.Height), sel ? Theme.OnAccent : Theme.Text, CenterText);
        }
    }
}

/// <summary>Multi-line text area styled like <see cref="InputBox"/>.</summary>
sealed class TextArea : FlatControl
{
    public readonly TextBox Box;

    public TextArea()
    {
        BackColor = Theme.Window;
        Box = new TextBox
        {
            Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, WordWrap = false,
            BorderStyle = BorderStyle.None, BackColor = Theme.InputBg, ForeColor = Theme.Text, Font = new Font("Consolas", 10f),
        };
        Controls.Add(Box);
        Theme.DarkScrollbars(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Box.SetBounds(S(10), S(8), Math.Max(10, Width - S(20)), Math.Max(10, Height - S(16)));
    }

    protected override void OnMouseDown(MouseEventArgs e) { Box.Focus(); base.OnMouseDown(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.RoundRect(r, S(5));
        using (var b = new SolidBrush(Theme.InputBg)) g.FillPath(b, path);
        using (var p = new Pen(Box.Focused ? Theme.Accent : Theme.Stroke)) g.DrawPath(p, path);
    }
}

/// <summary>Clickable row like the ones in Windows Settings: icon, title, description, chevron.</summary>
sealed class SettingRow : FlatControl
{
    readonly string _glyph;
    string _description;
    public string Description { get => _description; set { _description = value; Invalidate(); } }
    bool _hover, _down;
    public bool Danger;

    public SettingRow(string glyph, string title, string description)
    {
        _glyph = glyph;
        Text = title;
        _description = description;
        BackColor = Theme.Window;
        Cursor = Cursors.Hand;
    }

    public int Measure(int width) => S(62);

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Theme.FillRound(g, _down ? Theme.Pressed : _hover ? Theme.Hover : Theme.Card, r, S(6));
        Theme.StrokeRound(g, Theme.Stroke, r, S(6));
        var fore = Danger ? Theme.Danger : Theme.Text;
        Theme.Glyph(g, _glyph, 12f, new Rectangle(S(14), 0, S(28), Height), Danger ? Theme.Danger : Theme.Accent);
        int x = S(54), w = Width - x - S(44);
        TextRenderer.DrawText(g, Text, Theme.Ui(10), new Rectangle(x, S(11), w, S(22)), fore, LeftText);
        TextRenderer.DrawText(g, _description, Theme.Ui(8.5f), new Rectangle(x, S(33), w, S(18)), Theme.SubText, LeftText);
        Theme.Glyph(g, "\uE76C", 9f, new Rectangle(Width - S(38), 0, S(24), Height), Theme.SubText);
    }
}

/// <summary>Short message shown at the bottom of the panel (replaces message boxes and balloon tips).</summary>
sealed class Toast : FlatControl
{
    public enum Kind { Info, Success, Error }
    readonly System.Windows.Forms.Timer _timer = new();
    Kind _kind;

    public Toast()
    {
        BackColor = Theme.Window;
        Visible = false;
        _timer.Tick += (_, _) => { _timer.Stop(); Visible = false; };
    }

    protected override void Dispose(bool disposing) { if (disposing) _timer.Dispose(); base.Dispose(disposing); }

    public void Show(Control host, string text, Kind kind, int bottomOffset)
    {
        Text = text;
        _kind = kind;
        int w = host.ClientSize.Width - S(32);
        int h = Math.Max(S(44), TextRenderer.MeasureText(text, Theme.Ui(9.5f), new Size(w - S(60), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + S(24));
        SetBounds(S(16), host.ClientSize.Height - bottomOffset - h - S(12), w, h);
        Visible = true;
        BringToFront();
        Invalidate();
        _timer.Stop();
        _timer.Interval = kind == Kind.Error ? 6000 : 3500;
        _timer.Start();
    }

    protected override void OnMouseClick(MouseEventArgs e) { Visible = false; base.OnMouseClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color tone = _kind switch { Kind.Error => Theme.Danger, Kind.Success => Color.FromArgb(0x6C, 0xCB, 0x5F), _ => Theme.Accent };
        if (_kind == Kind.Success && !Theme.Dark) tone = Color.FromArgb(0x0F, 0x7B, 0x0F);
        Theme.FillRound(g, Theme.Blend(Theme.Card, tone, Theme.Dark ? 0.16f : 0.10f), r, S(6));
        Theme.StrokeRound(g, Theme.Alpha(tone, 140), r, S(6));
        string glyph = _kind switch { Kind.Error => "\uE783", Kind.Success => Theme.GCheck, _ => "\uE946" };
        Theme.Glyph(g, glyph, 11f, new Rectangle(S(12), 0, S(28), Height), tone);
        TextRenderer.DrawText(g, Text, Theme.Ui(9.5f), new Rectangle(S(48), S(12), Width - S(60), Height - S(24)), Theme.Text,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>
/// A full-panel page: header (back button, title, subtitle), a scrolling vertical stack of
/// controls, and a footer with buttons. All forms in TrayVault are pages inside the one panel.
/// </summary>
sealed class Page : Panel
{
    sealed record Item(Control Control, int Gap, Func<int, int> Height);

    readonly List<Item> _items = new();
    readonly Panel _scroll, _inner;
    readonly Canvas _header, _footer;
    readonly List<PillButton> _right = new();
    PillButton? _left;
    string _title, _subtitle;

    /// <summary>Called for Enter (when focus isn't in a multi-line box).</summary>
    public Action? DefaultAction;
    public Action? Back;

    int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);

    public Page(string title, string subtitle, ToolTip tips, Action? back)
    {
        _title = title;
        _subtitle = subtitle;
        Back = back;
        Dock = DockStyle.Fill;
        BackColor = Theme.Window;
        Visible = false;

        _header = new Canvas { Dock = DockStyle.Top, Height = S(68) };
        _header.Painter = PaintHeader;
        if (back != null)
        {
            var backButton = new IconButton("\uE72B", "Back (Esc)", tips) { Size = new Size(S(36), S(36)), Location = new Point(S(12), S(16)) };
            backButton.Click += (_, _) => Back?.Invoke();
            _header.Controls.Add(backButton);
        }

        _footer = new Canvas { Dock = DockStyle.Bottom, Height = S(64), Visible = false };
        _footer.Painter = (g, c) =>
        {
            using var back2 = new SolidBrush(Theme.Dark ? Theme.Blend(Theme.Window, Color.Black, 0.18f) : Theme.Blend(Theme.Window, Color.Black, 0.025f));
            g.FillRectangle(back2, c.ClientRectangle);
            using var p = new Pen(Theme.Stroke);
            g.DrawLine(p, 0, 0, c.Width, 0);
        };
        _footer.Resize += (_, _) => LayoutFooter();

        _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Window };
        Theme.DarkScrollbars(_scroll);
        _inner = new Panel { BackColor = Theme.Window, Location = Point.Empty };
        _scroll.Controls.Add(_inner);
        _scroll.Resize += (_, _) => Relayout();

        var sep = new Canvas { Dock = DockStyle.Top, Height = 1 };
        sep.Painter = (g, c) => { using var p = new Pen(Theme.Stroke); g.DrawLine(p, 0, 0, c.Width, 0); };

        Controls.Add(_scroll);
        Controls.Add(_footer);
        Controls.Add(sep);
        Controls.Add(_header);
    }

    public int FooterHeight => _footer.Visible ? _footer.Height : 0;

    public string Title { get => _title; set { _title = value; _header.Invalidate(); } }
    public string Subtitle { get => _subtitle; set { _subtitle = value; _header.Invalidate(); } }

    void PaintHeader(Graphics g, Canvas c)
    {
        int x = Back != null ? S(58) : S(22);
        TextRenderer.DrawText(g, _title, Theme.Display(13), new Rectangle(x, S(14), c.Width - x - S(16), S(26)), Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, _subtitle, Theme.Ui(9), new Rectangle(x, S(40), c.Width - x - S(16), S(18)), Theme.SubText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    public T Add<T>(T control, int gap, Func<int, int> height) where T : Control
    {
        _items.Add(new Item(control, gap, height));
        _inner.Controls.Add(control);
        Relayout();
        return control;
    }

    public TextBlock AddText(string text, float size = 10f, bool sub = false, bool bold = false, int gap = 8, Color? color = null)
    {
        var t = new TextBlock(text) { TextFont = bold ? Theme.Semibold(size) : Theme.Ui(size), TextColor = color ?? (sub ? Theme.SubText : Theme.Text) };
        return Add(t, gap, t.Measure);
    }

    public TextBlock AddLabel(string text, int gap = 16) => AddText(text, 9.5f, bold: true, gap: gap);

    public InputBox AddInput(string glyph, string placeholder, bool secret = false, int gap = 6)
    {
        var box = new InputBox(glyph, placeholder, secret);
        return Add(box, gap, _ => S(40));
    }

    public void SetButtons(PillButton? left, params PillButton[] right)
    {
        foreach (var b in _right) _footer.Controls.Remove(b);
        if (_left != null) _footer.Controls.Remove(_left);
        _right.Clear();
        _right.AddRange(right);
        _left = left;
        foreach (var b in right) _footer.Controls.Add(b);
        if (left != null) _footer.Controls.Add(left);
        _footer.Visible = right.Length > 0 || left != null;
        LayoutFooter();
    }

    void LayoutFooter()
    {
        int x = _footer.Width - S(16);
        foreach (var b in _right)
        {
            x -= b.Width;
            b.Location = new Point(x, (_footer.Height - b.Height) / 2);
            x -= S(8);
        }
        if (_left != null) _left.Location = new Point(S(16), (_footer.Height - _left.Height) / 2);
    }

    /// <summary>Re-measure and stack the controls (call after changing text or visibility).</summary>
    public void Relayout()
    {
        if (_scroll.ClientSize.Width <= 0) return;
        int pad = S(22);
        int width = _scroll.ClientSize.Width - 2 * pad;
        int y = S(8);
        foreach (var it in _items)
        {
            if (_hidden.Contains(it.Control)) continue;
            y += S(it.Gap);
            int h = it.Height(width);
            it.Control.SetBounds(pad, y, width, h);
            y += h;
        }
        _inner.SetBounds(_scroll.AutoScrollPosition.X, _scroll.AutoScrollPosition.Y, _scroll.ClientSize.Width, y + S(24));
    }

    readonly HashSet<Control> _hidden = new();

    /// <summary>Show or hide one control in the stack (hidden controls take no space).</summary>
    public void SetShown(Control c, bool shown)
    {
        c.Visible = shown;
        if (shown) _hidden.Remove(c); else _hidden.Add(c);
        Relayout();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) { _scroll.AutoScrollPosition = Point.Empty; Relayout(); }
    }
}
