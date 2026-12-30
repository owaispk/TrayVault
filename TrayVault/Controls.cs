using System.Drawing.Drawing2D;

namespace TrayVault;

/// <summary>Base for owner-drawn, flicker-free controls that never steal keyboard focus.</summary>
abstract class FlatControl : Control
{
    protected FlatControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected float Dpi => DeviceDpi / 96f;
    protected int S(float v) => (int)Math.Round(v * Dpi);

    protected static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    protected const TextFormatFlags LeftText = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    protected const TextFormatFlags CenterText = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
}

/// <summary>A surface whose content is painted by a delegate.</summary>
sealed class Canvas : FlatControl
{
    public Action<Graphics, Canvas>? Painter;
    public new int S(float v) => base.S(v);

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Window);
        Smooth(e.Graphics);
        Painter?.Invoke(e.Graphics, this);
    }
}

/// <summary>Square icon-only button with a subtle rounded hover background.</summary>
sealed class IconButton : FlatControl
{
    readonly string _glyph;
    bool _hover, _down;

    public IconButton(string glyph, string tooltip, ToolTip tips)
    {
        _glyph = glyph;
        tips.SetToolTip(this, tooltip);
        AccessibleName = tooltip;
        BackColor = Color.Transparent;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Smooth(e.Graphics);
        if (_hover) Theme.FillRound(e.Graphics, _down ? Theme.Pressed : Theme.Hover, new RectangleF(0, 0, Width - 1, Height - 1), S(5));
        Theme.Glyph(e.Graphics, _glyph, 11f, ClientRectangle, _hover ? Theme.Text : Theme.SubText);
    }
}

/// <summary>Fluent button: accent-filled (primary) or subtle card style.</summary>
sealed class PillButton : FlatControl
{
    readonly bool _primary;
    readonly string? _glyph;
    bool _hover, _down;

    public PillButton(string text, bool primary, string? glyph = null)
    {
        Text = text;
        _primary = primary;
        _glyph = glyph;
        BackColor = Color.Transparent;
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color fill, fore;
        if (_primary)
        {
            fill = !Enabled ? Theme.Alpha(Theme.Accent, 120) : _down ? Theme.Blend(Theme.Accent, Theme.Window, 0.2f) : _hover ? Theme.AccentHover : Theme.Accent;
            fore = Theme.OnAccent;
        }
        else
        {
            fill = _down ? Theme.Pressed : _hover ? Theme.Hover : Theme.Card;
            fore = Enabled ? Theme.Text : Theme.SubText;
        }
        Theme.FillRound(g, fill, r, S(5));
        if (!_primary) Theme.StrokeRound(g, Theme.Stroke, r, S(5));

        var font = _primary ? Theme.Semibold(10) : Theme.Ui(10);
        int textW = TextRenderer.MeasureText(g, Text, font, Size.Empty, CenterText).Width;
        int glyphW = _glyph == null ? 0 : S(16) + S(8);
        int x = (Width - textW - glyphW) / 2;
        if (_glyph != null) Theme.Glyph(g, _glyph, 10f, new Rectangle(x, 0, S(16), Height), fore);
        TextRenderer.DrawText(g, Text, font, new Rectangle(x + glyphW, 0, textW + 2, Height), fore, CenterText);
    }
}

/// <summary>Rounded text box with a leading icon and the Windows 11 accent underline when focused.</summary>
sealed class InputBox : FlatControl
{
    public readonly TextBox Box;
    readonly string _glyph;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    public InputBox(string glyph, string placeholder, bool secret = false)
    {
        _glyph = glyph;
        BackColor = Color.Transparent;
        Box = new TextBox
        {
            BorderStyle = BorderStyle.None, BackColor = Theme.InputBg, ForeColor = Theme.Text,
            Font = Theme.Ui(10.5f), UseSystemPasswordChar = secret,
        };
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        // native cue banner that stays visible while the box is focused (like Windows search boxes)
        Box.HandleCreated += (_, _) => SendMessage(Box.Handle, 0x1501 /*EM_SETCUEBANNER*/, (IntPtr)1, placeholder);
        Box.LostFocus += (_, _) => Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int left = S(38);
        Box.Width = Math.Max(10, Width - left - S(12));
        Box.Location = new Point(left, (Height - Box.Height) / 2);
    }

    protected override void OnMouseDown(MouseEventArgs e) { Box.Focus(); base.OnMouseDown(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.RoundRect(r, S(5));
        using (var b = new SolidBrush(Theme.InputBg)) g.FillPath(b, path);
        using (var p = new Pen(Theme.Stroke)) g.DrawPath(p, path);
        if (Box.Focused)
        {
            var clip = g.Clip;
            g.SetClip(path);
            using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, 0, Height - S(2), Width, S(2));
            g.Clip = clip;
        }
        Theme.Glyph(g, _glyph, 10.5f, new Rectangle(S(4), 0, S(34), Height), Theme.SubText);
    }
}

/// <summary>Horizontal row of category "chips" (All, Remote Desktop, Email, ...).</summary>
sealed class ChipBar : FlatControl
{
    const string AllLabel = "All";
    readonly List<string> _items = [AllLabel];
    readonly List<Rectangle> _rects = new();
    int _selected, _hover = -1, _offset, _total;

    public event Action? SelectionChanged;

    /// <summary>Selected category, or null for "All".</summary>
    public string? SelectedCategory => _selected > 0 ? _items[_selected] : null;

    public ChipBar() => BackColor = Color.Transparent;

    public void SetItems(IEnumerable<string> categories, string? keep)
    {
        _items.Clear();
        _items.Add(AllLabel);
        _items.AddRange(categories);
        int i = keep == null ? 0 : _items.FindIndex(x => string.Equals(x, keep, StringComparison.CurrentCultureIgnoreCase));
        _selected = Math.Max(0, i);
        Relayout();
        EnsureVisible(_selected);
        Invalidate();
    }

    public void Step(int delta)
    {
        int n = _items.Count;
        Select((_selected + delta + n) % n);
    }

    void Select(int i)
    {
        if (i == _selected) return;
        _selected = i;
        EnsureVisible(i);
        Invalidate();
        SelectionChanged?.Invoke();
    }

    void Relayout()
    {
        _rects.Clear();
        int x = 0, h = Height - S(2);
        foreach (var item in _items)
        {
            int w = TextRenderer.MeasureText(item, Theme.Ui(9.5f), Size.Empty, CenterText).Width + S(26);
            _rects.Add(new Rectangle(x, S(1), w, h));
            x += w + S(6);
        }
        _total = Math.Max(0, x - S(6));
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _total - Width));
    }

    void EnsureVisible(int i)
    {
        if (i < 0 || i >= _rects.Count) return;
        var r = _rects[i];
        if (r.Left < _offset) _offset = r.Left;
        else if (r.Right > _offset + Width) _offset = r.Right - Width;
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _total - Width));
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

    int HitTest(Point p)
    {
        for (int i = 0; i < _rects.Count; i++)
        {
            var r = _rects[i];
            r.Offset(-_offset, 0);
            if (r.Contains(p)) return i;
        }
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h >= 0) Select(h);
        base.OnMouseClick(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _offset = Math.Clamp(_offset - e.Delta / 2, 0, Math.Max(0, _total - Width));
        Invalidate();
        base.OnMouseWheel(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);
        for (int i = 0; i < _items.Count; i++)
        {
            var r = _rects[i];
            r.Offset(-_offset, 0);
            if (r.Right < 0 || r.Left > Width) continue;
            var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            bool sel = i == _selected;
            Theme.FillRound(g, sel ? Theme.Accent : i == _hover ? Theme.Hover : Theme.Card, rf, rf.Height / 2);
            if (!sel) Theme.StrokeRound(g, Theme.Stroke, rf, rf.Height / 2);
            TextRenderer.DrawText(g, _items[i], sel ? Theme.Semibold(9.5f) : Theme.Ui(9.5f), r, sel ? Theme.OnAccent : Theme.Text, CenterText);
        }

        // fade edges when the row is scrollable
        int fade = S(28);
        if (_offset > 0)
            using (var b = new LinearGradientBrush(new Rectangle(0, 0, fade, Height), Theme.Window, Color.FromArgb(0, Theme.Window), 0f))
                g.FillRectangle(b, 0, 0, fade, Height);
        if (_offset < _total - Width)
            using (var b = new LinearGradientBrush(new Rectangle(Width - fade, 0, fade, Height), Color.FromArgb(0, Theme.Window), Theme.Window, 0f))
                g.FillRectangle(b, Width - fade, 0, fade, Height);
    }
}

/// <summary>
/// Vertical category navigation (like the left pane of Windows Settings):
/// All, Favorites, then one row per category with its icon and count.
/// </summary>
sealed class CategoryRail : FlatControl
{
    public const string AllKey = "\u0001all", FavoritesKey = "\u0001fav";
    sealed record Item(string Key, string Label, int Count);

    readonly List<Item> _items = new();
    int _selected, _hover = -1, _scroll;

    public event Action? SelectionChanged;

    /// <summary>Selected real category, or null for All / Favorites.</summary>
    public string? SelectedCategory => _selected < _items.Count && !_items[_selected].Key.StartsWith('\u0001') ? _items[_selected].Key : null;
    public bool FavoritesSelected => _selected < _items.Count && _items[_selected].Key == FavoritesKey;
    string SelectedKey => _selected < _items.Count ? _items[_selected].Key : AllKey;

    int RowH => S(40);
    int TitleH => S(34);

    public CategoryRail() => BackColor = Theme.Window;

    public void SetItems(IEnumerable<(string Category, int Count)> categories, int total, int favorites)
    {
        string keep = SelectedKey;
        _items.Clear();
        _items.Add(new Item(AllKey, "All", total));
        if (favorites > 0) _items.Add(new Item(FavoritesKey, "Favorites", favorites));
        foreach (var (c, n) in categories) _items.Add(new Item(c, c, n));
        int i = _items.FindIndex(x => string.Equals(x.Key, keep, StringComparison.CurrentCultureIgnoreCase));
        _selected = Math.Max(0, i);
        ClampScroll();
        Invalidate();
    }

    public void Step(int delta)
    {
        int n = _items.Count;
        if (n == 0) return;
        Select((_selected + delta + n) % n);
    }

    void Select(int i)
    {
        if (i == _selected) return;
        _selected = i;
        EnsureVisible(i);
        Invalidate();
        SelectionChanged?.Invoke();
    }

    int RowTop(int i) => TitleH + i * RowH - _scroll;
    int ContentH => TitleH + _items.Count * RowH + S(8);
    void ClampScroll() => _scroll = Math.Clamp(_scroll, 0, Math.Max(0, ContentH - Height));

    void EnsureVisible(int i)
    {
        int t = TitleH + i * RowH;
        if (t < _scroll + TitleH) _scroll = t - TitleH;
        else if (t + RowH > _scroll + Height) _scroll = t + RowH - Height + S(4);
        ClampScroll();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ClampScroll(); }

    int HitTest(Point p)
    {
        if (p.Y < TitleH - _scroll && _scroll == 0) return -1;
        for (int i = 0; i < _items.Count; i++)
            if (p.Y >= RowTop(i) && p.Y < RowTop(i) + RowH) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int h = HitTest(e.Location);
        if (h >= 0) Select(h);
        base.OnMouseClick(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _scroll -= e.Delta / 2;
        ClampScroll();
        Invalidate();
        base.OnMouseWheel(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);

        TextRenderer.DrawText(g, "CATEGORIES", Theme.Semibold(8f), new Rectangle(S(20), S(6) - _scroll, Width - S(28), TitleH - S(8)),
            Theme.SubText, LeftText);

        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = new Rectangle(S(8), RowTop(i) + S(2), Width - S(16), RowH - S(4));
            if (r.Bottom < 0 || r.Top > Height) continue;
            bool sel = i == _selected, hov = i == _hover;
            if (sel || hov)
                Theme.FillRound(g, sel ? Theme.Selected : Theme.Hover, new RectangleF(r.X, r.Y, r.Width, r.Height), S(5));
            if (sel)
                Theme.FillRound(g, Theme.Accent, new RectangleF(r.X, r.Y + r.Height / 2f - S(8), S(3), S(16)), S(1.5f));

            string? glyph; Color color;
            if (it.Key == AllKey) { glyph = Theme.GList; color = Theme.Accent; }
            else if (it.Key == FavoritesKey) { glyph = Theme.GStarFilled; color = Theme.Gold; }
            else (glyph, color) = Theme.CategoryVisual(it.Key);

            var icon = new Rectangle(r.X + S(10), r.Y, S(22), r.Height);
            if (glyph != null) Theme.Glyph(g, glyph, 10.5f, icon, color);
            else TextRenderer.DrawText(g, Theme.Initials(it.Label), Theme.Semibold(8.5f), icon, color, CenterText);

            string count = it.Count.ToString();
            int cw = TextRenderer.MeasureText(count, Theme.Ui(9), Size.Empty, CenterText).Width;
            TextRenderer.DrawText(g, count, Theme.Ui(9), new Rectangle(r.Right - S(10) - cw, r.Y, cw, r.Height), Theme.SubText, CenterText);
            int lx = icon.Right + S(8);
            TextRenderer.DrawText(g, it.Label, sel ? Theme.Semibold(9.5f) : Theme.Ui(9.5f),
                new Rectangle(lx, r.Y, r.Right - S(16) - cw - lx, r.Height), Theme.Text, LeftText);
        }

        // divider between the rail and the list
        using var pen = new Pen(Theme.Stroke);
        g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
    }
}

/// <summary>
/// Owner-drawn list of entries with category headers, icons, usernames and hover actions.
/// Passwords are never drawn.
/// </summary>
sealed class EntryList : FlatControl
{
    abstract record Row;
    sealed record HeaderRow(string Category, int Count, bool Favorites = false) : Row;
    sealed record ItemRow(Entry Entry) : Row;

    readonly List<Row> _rows = new();
    readonly List<int> _tops = new();
    readonly ToolTip _tips;
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 12 };
    int _contentHeight, _hover = -1, _hoverPart, _selected = -1;
    float _scroll, _target;
    bool _mouseInside;
    Entry? _copied;
    bool _copiedUser;
    string? _tipText;

    public string EmptyTitle = "No passwords yet";
    public string EmptyHint = "";
    public bool ManageMode;   // row buttons become Edit / Delete instead of copy username / password
    public event Action<Entry, int>? EntryActivated; // part: 0 = row, 1 = left button, 2 = right button, 3 = star
    public event Action<Entry, Point>? EntryMenu;     // right-click on a row (point is in client coordinates)

    int HeaderH => S(34);
    int ItemH => S(60);

    public EntryList(ToolTip tips)
    {
        _tips = tips;
        BackColor = Theme.Window;
        _anim.Tick += (_, _) =>
        {
            float d = _target - _scroll;
            if (Math.Abs(d) < 0.6f) { _scroll = _target; _anim.Stop(); }
            else _scroll += d * 0.3f;
            Invalidate();
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _anim.Dispose();
        base.Dispose(disposing);
    }

    public Entry? SelectedEntry => _selected >= 0 && _selected < _rows.Count && _rows[_selected] is ItemRow r ? r.Entry : null;

    /// <param name="favoritesFirst">Put starred entries in a "Favorites" group at the top (and not again below).</param>
    /// <param name="keep">Keep this entry selected (and scroll position) instead of jumping back to the top.</param>
    public void SetEntries(IEnumerable<Entry> entries, bool groupHeaders, bool favoritesFirst = false, Entry? keep = null)
    {
        _rows.Clear();
        var list = entries.ToList();
        if (groupHeaders && favoritesFirst)
        {
            var favs = list.Where(e => e.Favorite).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (favs.Count > 0)
            {
                _rows.Add(new HeaderRow("Favorites", favs.Count, true));
                foreach (var e in favs) _rows.Add(new ItemRow(e));
                list = list.Where(e => !e.Favorite).ToList();
            }
        }
        if (groupHeaders)
        {
            foreach (var g in list.GroupBy(e => e.Category, StringComparer.CurrentCultureIgnoreCase))
            {
                _rows.Add(new HeaderRow(g.Key, g.Count()));
                foreach (var e in g) _rows.Add(new ItemRow(e));
            }
        }
        else
        {
            foreach (var e in list) _rows.Add(new ItemRow(e));
        }
        Relayout();
        int kept = keep == null ? -1 : _rows.FindIndex(r => r is ItemRow ir && ir.Entry == keep);
        _hover = -1;
        if (kept >= 0)
        {
            _selected = kept;
            EnsureVisible(kept);
        }
        else
        {
            _selected = NextItem(-1, 1);
            _scroll = _target = 0;
        }
        Invalidate();
    }

    public void ShowCopied(Entry e, bool username)
    {
        _copied = e;
        _copiedUser = username;
        Invalidate();
    }

    public void MoveSelection(int dir)
    {
        int n = NextItem(_selected, dir);
        if (n < 0 || n == _selected) return;
        _selected = n;
        EnsureVisible(n);
        Invalidate();
    }

    public void Page(int dir)
    {
        for (int i = 0; i < Math.Max(1, Height / ItemH - 1); i++) MoveSelection(dir);
    }

    void Relayout()
    {
        _tops.Clear();
        int y = S(2);
        foreach (var r in _rows)
        {
            _tops.Add(y);
            y += r is HeaderRow ? HeaderH : ItemH;
        }
        _contentHeight = y + S(8);
        _target = Math.Clamp(_target, 0, MaxScroll);
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

    int MaxScroll => Math.Max(0, _contentHeight - Height);

    int NextItem(int from, int dir)
    {
        for (int i = from + dir; i >= 0 && i < _rows.Count; i += dir)
            if (_rows[i] is ItemRow) return i;
        return from;
    }

    void EnsureVisible(int i)
    {
        int top = _tops[i], bottom = top + ItemH;
        if (i > 0 && _rows[i - 1] is HeaderRow) top = _tops[i - 1];
        if (top < _target) ScrollTo(top - S(2));
        else if (bottom > _target + Height) ScrollTo(bottom - Height + S(6));
    }

    void ScrollTo(float y)
    {
        _target = Math.Clamp(y, 0, MaxScroll);
        _anim.Start();
    }

    Rectangle ItemRect(int i) => new(S(8), _tops[i] - (int)_scroll + S(2), Width - S(18), ItemH - S(4));
    Rectangle UserButton(Rectangle r) => new(r.Right - S(82), r.Y + (r.Height - S(34)) / 2, S(34), S(34));
    Rectangle PassButton(Rectangle r) => new(r.Right - S(44), r.Y + (r.Height - S(34)) / 2, S(34), S(34));
    Rectangle StarButton(Rectangle r) => new(r.Right - S(120), r.Y + (r.Height - S(34)) / 2, S(34), S(34));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Smooth(g);

        if (_rows.Count == 0) { PaintEmpty(g); return; }

        for (int i = 0; i < _rows.Count; i++)
        {
            int top = _tops[i] - (int)_scroll;
            int h = _rows[i] is HeaderRow ? HeaderH : ItemH;
            if (top + h < 0 || top > Height) continue;

            if (_rows[i] is HeaderRow header)
            {
                var hr = new Rectangle(S(18), top + S(8), Width - S(40), HeaderH - S(8));
                if (header.Favorites)
                {
                    Theme.Glyph(g, Theme.GStarFilled, 9f, new Rectangle(hr.X - S(2), hr.Y, S(18), hr.Height), Theme.Gold);
                    TextRenderer.DrawText(g, header.Category, Theme.Semibold(9.5f), new Rectangle(hr.X + S(20), hr.Y, hr.Width - S(20), hr.Height), Theme.Text, LeftText);
                }
                else
                    TextRenderer.DrawText(g, header.Category, Theme.Semibold(9.5f), hr, Theme.Text, LeftText);
                TextRenderer.DrawText(g, header.Count.ToString(), Theme.Ui(9), hr, Theme.SubText,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                continue;
            }

            var entry = ((ItemRow)_rows[i]).Entry;
            var r = ItemRect(i);
            bool sel = i == _selected, hov = i == _hover;
            if (sel || hov)
                Theme.FillRound(g, sel ? Theme.Selected : Theme.Hover, new RectangleF(r.X, r.Y, r.Width, r.Height), S(6));
            if (sel)
                Theme.FillRound(g, Theme.Accent, new RectangleF(r.X, r.Y + r.Height / 2f - S(9), S(3), S(18)), S(1.5f));

            // category avatar
            int d = S(38);
            var avatar = new Rectangle(r.X + S(12), r.Y + (r.Height - d) / 2, d, d);
            var (glyph, color) = Theme.CategoryVisual(entry.Category);
            using (var b = new SolidBrush(Theme.Alpha(color, Theme.Dark ? 46 : 34))) g.FillEllipse(b, avatar);
            if (glyph != null) Theme.Glyph(g, glyph, 12f, avatar, color);
            else TextRenderer.DrawText(g, Theme.Initials(entry.Name), Theme.Semibold(10), avatar, color, CenterText);

            bool showActions = sel || hov || _copied == entry;
            int tx = avatar.Right + S(12);
            bool showStar = showActions || entry.Favorite;
            int right = showStar ? StarButton(r).X - S(4) : r.Right - S(12);
            int tw = Math.Max(10, right - tx);

            if (string.IsNullOrEmpty(entry.Username))
            {
                TextRenderer.DrawText(g, entry.Name, Theme.Semibold(10.5f), new Rectangle(tx, r.Y, tw, r.Height), Theme.Text, LeftText);
            }
            else
            {
                TextRenderer.DrawText(g, entry.Name, Theme.Semibold(10.5f), new Rectangle(tx, r.Y + S(9), tw, S(22)), Theme.Text, LeftText);
                TextRenderer.DrawText(g, entry.Username, Theme.Ui(9.5f), new Rectangle(tx, r.Y + S(30), tw, S(19)), Theme.SubText, LeftText);
            }

            if (_copied == entry)
            {
                string text = _copiedUser ? "Username copied" : "Copied";
                int w = TextRenderer.MeasureText(text, Theme.Semibold(9), Size.Empty, CenterText).Width + S(36);
                var pill = new Rectangle(r.Right - S(10) - w, r.Y + (r.Height - S(28)) / 2, w, S(28));
                Theme.FillRound(g, Theme.Accent, new RectangleF(pill.X, pill.Y, pill.Width, pill.Height), pill.Height / 2f);
                Theme.Glyph(g, Theme.GCheck, 9f, new Rectangle(pill.X + S(10), pill.Y, S(16), pill.Height), Theme.OnAccent);
                TextRenderer.DrawText(g, text, Theme.Semibold(9), new Rectangle(pill.X + S(28), pill.Y, w - S(36), pill.Height), Theme.OnAccent, CenterText);
            }
            if (showStar && _copied != entry)
            {
                var sb = StarButton(r);
                bool hot = hov && _hoverPart == 3;
                if (hot) Theme.FillRound(g, Theme.Blend(sel ? Theme.Selected : Theme.Hover, Theme.Text, 0.08f), new RectangleF(sb.X, sb.Y, sb.Width, sb.Height), S(5));
                Theme.Glyph(g, entry.Favorite ? Theme.GStarFilled : Theme.GStar, 11f, sb,
                    entry.Favorite ? Theme.Gold : hot ? Theme.Text : Theme.SubText);
            }

            if (_copied != entry && (sel || hov))
            {
                if (ManageMode || !string.IsNullOrEmpty(entry.Username))
                    PaintAction(g, UserButton(r), ManageMode ? "\uE70F" : Theme.GPerson, hov && _hoverPart == 1, sel);
                PaintAction(g, PassButton(r), ManageMode ? "\uE74D" : Theme.GKey, hov && _hoverPart == 2, sel);
            }
        }

        // slim overlay scrollbar
        if (MaxScroll > 0)
        {
            int track = Height - S(8);
            int thumb = Math.Max(S(28), track * Height / _contentHeight);
            float y = S(4) + (track - thumb) * (_scroll / MaxScroll);
            float w = _mouseInside ? S(4) : S(2);
            Theme.FillRound(g, Theme.Alpha(Theme.SubText, _mouseInside ? 170 : 110), new RectangleF(Width - S(4) - w, y, w, thumb), w / 2);
        }
    }

    void PaintAction(Graphics g, Rectangle b, string glyph, bool hot, bool selected)
    {
        if (hot) Theme.FillRound(g, Theme.Blend(selected ? Theme.Selected : Theme.Hover, Theme.Text, 0.08f), new RectangleF(b.X, b.Y, b.Width, b.Height), S(5));
        Theme.Glyph(g, glyph, 11f, b, hot ? Theme.Text : Theme.SubText);
    }

    void PaintEmpty(Graphics g)
    {
        int d = S(64);
        var circle = new Rectangle((Width - d) / 2, Height / 2 - S(80), d, d);
        using (var b = new SolidBrush(Theme.Alpha(Theme.Accent, Theme.Dark ? 40 : 30))) g.FillEllipse(b, circle);
        Theme.Glyph(g, Theme.GKey, 20f, circle, Theme.Accent);
        TextRenderer.DrawText(g, EmptyTitle, Theme.Semibold(11.5f), new Rectangle(0, circle.Bottom + S(14), Width, S(26)), Theme.Text, CenterText);
        TextRenderer.DrawText(g, EmptyHint, Theme.Ui(9.5f), new Rectangle(S(24), circle.Bottom + S(42), Width - S(48), S(40)), Theme.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
    }

    // ---------- mouse ----------

    (int row, int part) HitTest(Point p)
    {
        int y = p.Y + (int)_scroll;
        for (int i = 0; i < _rows.Count; i++)
        {
            int h = _rows[i] is HeaderRow ? HeaderH : ItemH;
            if (y < _tops[i] || y >= _tops[i] + h) continue;
            if (_rows[i] is not ItemRow item) return (-1, 0);
            var r = ItemRect(i);
            if (!r.Contains(p)) return (-1, 0);
            int part = (ManageMode || !string.IsNullOrEmpty(item.Entry.Username)) && UserButton(r).Contains(p) ? 1
                     : PassButton(r).Contains(p) ? 2
                     : StarButton(r).Contains(p) ? 3 : 0;
            return (i, part);
        }
        return (-1, 0);
    }

    protected override void OnMouseEnter(EventArgs e) { _mouseInside = true; Invalidate(); base.OnMouseEnter(e); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var (row, part) = HitTest(e.Location);
        if (row != _hover || part != _hoverPart) { _hover = row; _hoverPart = part; Invalidate(); }
        string? tip = row < 0 || part == 0 ? null
            : part == 3 ? (_rows[row] is ItemRow { Entry.Favorite: true } ? "Remove from favorites" : "Add to favorites") + " (Ctrl+D)"
            : ManageMode ? (part == 1 ? "Edit" : "Delete") : (part == 1 ? "Copy username" : "Copy password");
        if (tip != _tipText) { _tipText = tip; _tips.SetToolTip(this, tip); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _mouseInside = false;
        _hover = -1;
        _tips.SetToolTip(this, null);
        _tipText = null;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button is not (MouseButtons.Left or MouseButtons.Right)) return;
        var (row, part) = HitTest(e.Location);
        if (row < 0 || _rows[row] is not ItemRow item) return;
        _selected = row;
        Invalidate();
        if (e.Button == MouseButtons.Right) EntryMenu?.Invoke(item.Entry, e.Location);
        else EntryActivated?.Invoke(item.Entry, part);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        ScrollTo(_target - e.Delta * 0.9f);
        base.OnMouseWheel(e);
    }
}
