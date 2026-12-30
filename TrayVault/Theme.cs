using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TrayVault;

/// <summary>Windows 11 look: follows the system light/dark setting and accent colour.</summary>
static class Theme
{
    static readonly HashSet<string> InstalledFamilies =
        new InstalledFontCollection().Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<(string, float, FontStyle), Font> FontCache = new();

    static string Pick(params string[] families) => families.FirstOrDefault(InstalledFamilies.Contains) ?? "Segoe UI";
    static readonly string TextFamily = Pick("Segoe UI Variable Text", "Segoe UI");
    static readonly string SemiboldFamily = Pick("Segoe UI Variable Text Semibold", "Segoe UI Semibold");
    static readonly string DisplayFamily = Pick("Segoe UI Variable Display Semibold", "Segoe UI Semibold");
    public static readonly string IconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");

    public static bool Dark { get; private set; }
    public static Color Window, Card, Hover, Pressed, Selected, Stroke, Text, SubText, InputBg, Accent, AccentHover, OnAccent, Danger;

    static Icon? _windowIcon;
    public static Icon WindowIcon => _windowIcon ??= AppIcon(32);

    // Glyphs (Segoe Fluent Icons / MDL2 Assets)
    public const string GSearch = "\uE721", GLock = "\uE72E", GKey = "\uE8D7", GPerson = "\uE77B", GMore = "\uE712",
        GAdd = "\uE710", GCheck = "\uE73E", GShield = "\uEA18", GList = "\uE8FD", GCopy = "\uE8C8",
        GStar = "\uE734", GStarFilled = "\uE735";
    public static Color Gold => Dark ? Color.FromArgb(0xFF, 0xD3, 0x4D) : Color.FromArgb(0xE0, 0x9B, 0x00);

    public static Font Ui(float pt) => Get(TextFamily, pt, FontStyle.Regular);
    public static Font Semibold(float pt) => Get(SemiboldFamily, pt, FontStyle.Regular);
    public static Font Display(float pt) => Get(DisplayFamily, pt, FontStyle.Regular);
    public static Font Icons(float pt) => Get(IconFamily, pt, FontStyle.Regular);

    static Font Get(string family, float pt, FontStyle style)
    {
        if (!FontCache.TryGetValue((family, pt, style), out var f))
            FontCache[(family, pt, style)] = f = new Font(family, pt, style);
        return f;
    }

    static Theme() => Load();

    public static void Load(bool? forceDark = null)
    {
        Dark = forceDark ?? ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0;
        var (light2, dark1) = ReadAccentPalette();
        if (Dark)
        {
            Window = Hex(0x202020); Card = Hex(0x2B2B2B); Hover = Hex(0x2F2F2F); Pressed = Hex(0x272727);
            Selected = Hex(0x353535); Stroke = Hex(0x3B3B3B); Text = Color.White; SubText = Hex(0xA8A8A8);
            InputBg = Hex(0x2C2C2C); Accent = light2; OnAccent = Hex(0x000000); Danger = Hex(0xFF99A4);
        }
        else
        {
            Window = Hex(0xF3F3F3); Card = Hex(0xFBFBFB); Hover = Hex(0xEAEAEA); Pressed = Hex(0xE2E2E2);
            Selected = Hex(0xE4E4E4); Stroke = Hex(0xE0E0E0); Text = Hex(0x1A1A1A); SubText = Hex(0x5F5F5F);
            InputBg = Color.White; Accent = dark1; OnAccent = Color.White; Danger = Hex(0xC42B1C);
        }
        AccentHover = Blend(Accent, Dark ? Color.Black : Color.White, 0.12f);
        _windowIcon = null;
    }

    // ---------- window chrome ----------

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    /// <summary>Dark scrollbars for a native control in dark mode.</summary>
    public static void DarkScrollbars(Control c)
    {
        void Apply() { if (Dark) SetWindowTheme(c.Handle, "DarkMode_Explorer", null); }
        if (c.IsHandleCreated) Apply(); else c.HandleCreated += (_, _) => Apply();
    }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    /// <summary>Dark title bar, Windows 11 rounded corners and (optionally) a themed 1px border.</summary>
    public static void ApplyWindow(IntPtr hwnd, bool round = true, bool border = false)
    {
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20, ref dark, 4);              // DWMWA_USE_IMMERSIVE_DARK_MODE
        if (round) { int pref = 2; DwmSetWindowAttribute(hwnd, 33, ref pref, 4); } // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
        if (border)
        {
            int c = Stroke.R | (Stroke.G << 8) | (Stroke.B << 16);
            DwmSetWindowAttribute(hwnd, 34, ref c, 4);             // DWMWA_BORDER_COLOR
        }
    }

    /// <summary>Recolours a standard WinForms dialog to match the theme.</summary>
    public static void Style(Control c)
    {
        switch (c)
        {
            case Form f:
                f.BackColor = Window; f.ForeColor = Text;
                break;
            case TextBox tb:
                tb.BackColor = InputBg; tb.ForeColor = Text; tb.BorderStyle = BorderStyle.FixedSingle;
                if (Dark) SetWindowTheme(tb.Handle, "DarkMode_CFD", null);
                break;
            case ComboBox cb:
                cb.FlatStyle = FlatStyle.Flat; cb.BackColor = InputBg; cb.ForeColor = Text;
                if (Dark) SetWindowTheme(cb.Handle, "DarkMode_CFD", null);
                break;
            case Button b:
                StyleButton(b, b.FindForm()?.AcceptButton == b);
                break;
            case ListView lv:
                lv.BackColor = Card; lv.ForeColor = Text; lv.BorderStyle = BorderStyle.None;
                if (Dark)
                {
                    SetWindowTheme(lv.Handle, "DarkMode_Explorer", null);
                    var header = SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero); // LVM_GETHEADER
                    if (header != IntPtr.Zero) SetWindowTheme(header, "DarkMode_ItemsView", null);
                }
                break;
            case Label l:
                l.ForeColor = l.ForeColor == SystemColors.GrayText ? SubText : Text;
                l.BackColor = Color.Transparent;
                break;
            case Panel or TableLayoutPanel or FlowLayoutPanel:
                c.BackColor = Color.Transparent;
                break;
        }
        foreach (Control child in c.Controls) Style(child);
    }

    public static void StyleButton(Button b, bool primary)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.BorderColor = primary ? Accent : Stroke;
        b.FlatAppearance.MouseOverBackColor = primary ? AccentHover : Hover;
        b.FlatAppearance.MouseDownBackColor = primary ? Accent : Pressed;
        b.BackColor = primary ? Accent : Card;
        b.ForeColor = primary ? OnAccent : Text;
        b.MinimumSize = new Size(Math.Max(b.MinimumSize.Width, 96), 32);
        b.Cursor = Cursors.Default;
    }

    public static void StyleMenu(ContextMenuStrip m)
    {
        m.Renderer = new ThemedMenuRenderer();
        m.BackColor = Window;
        m.ForeColor = Text;
        m.Font = Ui(10);
        m.ShowImageMargin = false;
        m.ShowCheckMargin = m.Items.OfType<ToolStripMenuItem>().Any(i => i.CheckOnClick || i.Checked);
        foreach (ToolStripItem item in m.Items)
            if (item is ToolStripMenuItem) item.Padding = new Padding(6, 5, 6, 5);
        m.Opened += (_, _) => ApplyWindow(m.Handle, round: true, border: true);
    }

    // ---------- drawing helpers ----------

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, Color color, RectangleF r, float radius)
    {
        using var path = RoundRect(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void StrokeRound(Graphics g, Color color, RectangleF r, float radius)
    {
        using var path = RoundRect(r, radius);
        using var pen = new Pen(color);
        g.DrawPath(pen, path);
    }

    public static void Glyph(Graphics g, string glyph, float pt, Rectangle r, Color color) =>
        TextRenderer.DrawText(g, glyph, Icons(pt), r, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

    public static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    public static Color Alpha(Color c, int a) => Color.FromArgb(a, c);

    static Color Hex(int v) => Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);

    // ---------- categories ----------

    static readonly Dictionary<string, (string Glyph, int Dark, int Light)> CategoryStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Remote Desktop"] = ("\uE7F4", 0x60CDFF, 0x0067C0),
        ["Email"] = ("\uE715", 0xFFB86B, 0xC75000),
        ["Files & Documents"] = ("\uE8A5", 0xF5D76E, 0x986F00),
        ["Websites"] = ("\uE774", 0x5EE0C5, 0x00796B),
        ["Banking"] = ("\uE8C7", 0x7AD86C, 0x107C10),
        ["Work"] = ("\uE821", 0xB9A6FF, 0x6B4FBB),
        ["Personal"] = ("\uE77B", 0xFF8FB8, 0xBF0077),
        ["Other"] = ("\uE8D7", 0xB4B4B4, 0x5F5F5F),
    };
    static readonly int[] CustomDark = [0x60CDFF, 0xFFB86B, 0x5EE0C5, 0xB9A6FF, 0xFF8FB8, 0x7AD86C, 0xF5D76E];
    static readonly int[] CustomLight = [0x0067C0, 0xC75000, 0x00796B, 0x6B4FBB, 0xBF0077, 0x107C10, 0x986F00];

    /// <summary>Icon glyph (null = use initials) and colour for a category.</summary>
    public static (string? Glyph, Color Color) CategoryVisual(string category)
    {
        if (CategoryStyles.TryGetValue(category, out var s)) return (s.Glyph, Hex(Dark ? s.Dark : s.Light));
        int h = 0;
        foreach (char ch in category.ToLowerInvariant()) h = h * 31 + ch;
        int i = Math.Abs(h % CustomDark.Length);
        return (null, Hex(Dark ? CustomDark[i] : CustomLight[i]));
    }

    public static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        string s = words.Length switch
        {
            0 => "?",
            1 => words[0][..Math.Min(2, words[0].Length)],
            _ => $"{words[0][0]}{words[1][0]}",
        };
        return s.ToUpperInvariant();
    }

    // ---------- app icon ----------

    /// <summary>Accent-coloured rounded square with a lock, drawn at the requested size.</summary>
    public static Icon AppIcon(int size)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var r = new RectangleF(0.5f, 0.5f, size - 1.5f, size - 1.5f);
            var top = ReadAccentPalette().light2;
            var bottom = ReadAccentPalette().dark1;
            using (var path = RoundRect(r, size * 0.24f))
            using (var brush = new LinearGradientBrush(r, top, bottom, LinearGradientMode.ForwardDiagonal))
                g.FillPath(brush, path);
            using var font = new Font(IconFamily, size * 0.40f, GraphicsUnit.Pixel);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(GLock, font, Brushes.White, new RectangleF(0, size * 0.03f, size, size), fmt);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    // ---------- system settings ----------

    static int ReadDword(string key, string name, int fallback)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            return k?.GetValue(name) is int v ? v : fallback;
        }
        catch { return fallback; }
    }

    static (Color light2, Color dark1) ReadAccentPalette()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (k?.GetValue("AccentPalette") is byte[] p && p.Length >= 32)
            {
                Color C(int i) => Color.FromArgb(p[i * 4], p[i * 4 + 1], p[i * 4 + 2]);
                return (C(1), C(4));
            }
        }
        catch { }
        return (Hex(0x60CDFF), Hex(0x005FB8)); // Windows 11 default blue
    }
}

/// <summary>Fluent-looking context menu: themed colours, rounded hover highlight.</summary>
sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
{
    public ThemedMenuRenderer() : base(new Palette()) => RoundedEdges = false;

    sealed class Palette : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Window;
        public override Color ImageMarginGradientBegin => Theme.Window;
        public override Color ImageMarginGradientMiddle => Theme.Window;
        public override Color ImageMarginGradientEnd => Theme.Window;
        public override Color MenuBorder => Theme.Stroke;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Theme.Hover;
        public override Color SeparatorDark => Theme.Stroke;
        public override Color SeparatorLight => Theme.Window;
        public override Color CheckBackground => Color.Transparent;
        public override Color CheckSelectedBackground => Color.Transparent;
        public override Color CheckPressedBackground => Color.Transparent;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) =>
        e.Graphics.Clear(Theme.Window);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { /* DWM draws the rounded border */ }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Theme.FillRound(e.Graphics, Theme.Hover, new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2), 4);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.SubText;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) =>
        Theme.Glyph(e.Graphics, Theme.GCheck, 9, e.ImageRectangle, Theme.Text);

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(Theme.Stroke);
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }
}
