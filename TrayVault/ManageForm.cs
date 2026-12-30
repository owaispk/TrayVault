namespace TrayVault;

/// <summary>Add / edit / delete entries, grouped by category, in the same style as the flyout. Passwords are never displayed.</summary>
sealed class ManageForm : Form
{
    readonly Vault _vault;
    readonly ToolTip _tips = new() { InitialDelay = 400 };
    readonly Canvas _header;
    readonly InputBox _search;
    readonly ChipBar _chips;
    readonly Panel _chipWrap;
    readonly EntryList _list;

    int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);

    public ManageForm(Vault vault)
    {
        _vault = vault;
        AutoScaleMode = AutoScaleMode.None;
        Text = "TrayVault: manage passwords";
        Icon = Theme.WindowIcon;
        Font = Theme.Ui(10);
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        TopMost = true;
        ClientSize = new Size(S(560), S(640));
        MinimumSize = new Size(S(440), S(420));

        _header = new Canvas { Dock = DockStyle.Top, Height = S(72) };
        _header.Painter = PaintHeader;

        var searchWrap = new Panel { Dock = DockStyle.Top, Height = S(52), Padding = new Padding(S(20), S(2), S(20), S(12)), BackColor = Theme.Window };
        _search = new InputBox(Theme.GSearch, "Search passwords") { Dock = DockStyle.Fill };
        searchWrap.Controls.Add(_search);

        _chipWrap = new Panel { Dock = DockStyle.Top, Height = S(42), Padding = new Padding(S(20), 0, S(20), S(10)), BackColor = Theme.Window };
        _chips = new ChipBar { Dock = DockStyle.Fill };
        _chipWrap.Controls.Add(_chips);

        var separator = new Canvas { Dock = DockStyle.Top, Height = 1 };
        separator.Painter = (g, c) => { using var p = new Pen(Theme.Stroke); g.DrawLine(p, 0, 0, c.Width, 0); };

        _list = new EntryList(_tips) { Dock = DockStyle.Fill, ManageMode = true };

        var footer = new Canvas { Dock = DockStyle.Bottom, Height = S(68) };
        footer.Painter = (g, c) =>
        {
            using var back = new SolidBrush(Theme.Dark ? Theme.Blend(Theme.Window, Color.Black, 0.18f) : Theme.Blend(Theme.Window, Color.Black, 0.025f));
            g.FillRectangle(back, c.ClientRectangle);
            using var p = new Pen(Theme.Stroke);
            g.DrawLine(p, 0, 0, c.Width, 0);
        };
        var add = new PillButton("Add password", primary: true, glyph: Theme.GAdd) { Size = new Size(S(160), S(36)) };
        var rename = new PillButton("Rename category", primary: false, glyph: "\uE8AC") { Size = new Size(S(176), S(36)) };
        add.Click += (_, _) => AddEntry();
        rename.Click += (_, _) => RenameCategory();
        footer.Controls.Add(add);
        footer.Controls.Add(rename);
        footer.Resize += (_, _) =>
        {
            int y = (footer.Height - add.Height) / 2;
            add.Location = new Point(footer.Width - S(20) - add.Width, y);
            rename.Location = new Point(add.Left - S(8) - rename.Width, y);
        };

        Controls.Add(_list);
        Controls.Add(footer);
        Controls.Add(separator);
        Controls.Add(_chipWrap);
        Controls.Add(searchWrap);
        Controls.Add(_header);

        _search.Box.TextChanged += (_, _) => ApplyFilter();
        _chips.SelectionChanged += ApplyFilter;
        _list.EntryActivated += (entry, part) =>
        {
            if (part == 2) Delete(entry);
            else if (part == 3) ToggleFavorite(entry);
            else Edit(entry);
        };
        _list.EntryMenu += (entry, at) =>
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Edit…", null, (_, _) => Edit(entry));
            menu.Items.Add("Show password…", null, (_, _) => Dialogs.RevealPassword(_vault, entry));
            menu.Items.Add(entry.Favorite ? "Remove from favorites" : "Add to favorites", null, (_, _) => ToggleFavorite(entry));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Delete…", null, (_, _) => Delete(entry));
            Theme.StyleMenu(menu);
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(_list, at);
        };

        RefreshData();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindow(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _search.Box.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }

    void PaintHeader(Graphics g, Canvas c)
    {
        var badge = new Rectangle(c.S(20), c.S(20), c.S(36), c.S(36));
        Theme.FillRound(g, Theme.Accent, new RectangleF(badge.X, badge.Y, badge.Width, badge.Height), c.S(8));
        Theme.Glyph(g, Theme.GList, 13f, badge, Theme.OnAccent);
        int x = badge.Right + c.S(14);
        TextRenderer.DrawText(g, "Manage passwords", Theme.Display(14), new Rectangle(x, c.S(16), c.Width - x - c.S(20), c.S(26)), Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        int n = _vault.Entries.Count;
        int cats = _vault.Entries.Select(e => e.Category).Distinct(StringComparer.CurrentCultureIgnoreCase).Count();
        string sub = $"{n} password{(n == 1 ? "" : "s")} in {cats} categor{(cats == 1 ? "y" : "ies")}";
        TextRenderer.DrawText(g, sub, Theme.Ui(9), new Rectangle(x, c.S(42), c.Width - x - c.S(20), c.S(18)), Theme.SubText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    void RefreshData()
    {
        var categories = Categories.Sorted(_vault.Entries).Select(e => e.Category)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        _chips.SetItems(categories, _chips.SelectedCategory);
        _chipWrap.Visible = categories.Count > 1;
        ApplyFilter();
        _header.Invalidate();
    }

    void ApplyFilter() => ApplyFilter(null);

    void ApplyFilter(Entry? keep)
    {
        string q = _search.Box.Text.Trim();
        string? cat = _chips.SelectedCategory;
        bool Match(string s) => s.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        var items = Categories.Sorted(_vault.Entries).Where(e =>
            (cat == null || string.Equals(e.Category, cat, StringComparison.CurrentCultureIgnoreCase)) &&
            (q.Length == 0 || Match(e.Name) || Match(e.Username) || Match(e.Category)));
        bool empty = _vault.Entries.Count == 0;
        _list.EmptyTitle = empty ? "No passwords yet" : "No matches";
        _list.EmptyHint = empty ? "Click “Add password” to save your first one." : "Try a different search or category.";
        _list.SetEntries(items, groupHeaders: cat == null, keep: keep);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool handled = true;
        switch (e.KeyCode)
        {
            case Keys.Escape: Close(); break;
            case Keys.Down: _list.MoveSelection(1); break;
            case Keys.Up: _list.MoveSelection(-1); break;
            case Keys.PageDown: _list.Page(1); break;
            case Keys.PageUp: _list.Page(-1); break;
            case Keys.Enter when _list.SelectedEntry is { } entry: Edit(entry); break;
            case Keys.Delete when _search.Box.TextLength == 0 && _list.SelectedEntry is { } entry: Delete(entry); break;
            case Keys.D when e.Control && _list.SelectedEntry is { } entry: ToggleFavorite(entry); break;
            case Keys.Left when e.Control: _chips.Step(-1); break;
            case Keys.Right when e.Control: _chips.Step(1); break;
            default: handled = false; break;
        }
        if (handled) e.Handled = e.SuppressKeyPress = true;
    }

    void AddEntry()
    {
        if (!Dialogs.EditEntry(null, _vault.Entries, out var entry, _chips.SelectedCategory)) return;
        _vault.Entries.Add(entry);
        SaveAndRefresh();
    }

    void Edit(Entry entry)
    {
        if (Dialogs.EditEntry(entry, _vault.Entries, out _)) SaveAndRefresh();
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
        ApplyFilter(entry);
    }

    void Delete(Entry entry)
    {
        if (MessageBox.Show(this, $"Delete \"{entry.Name}\"? This cannot be undone.", "TrayVault",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _vault.Entries.Remove(entry);
        SaveAndRefresh();
    }

    void RenameCategory()
    {
        string? from = _chips.SelectedCategory ?? _list.SelectedEntry?.Category;
        if (from == null)
        {
            MessageBox.Show(this, "Pick a category first (click its chip above).", "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var f = new FieldForm("Rename category", $"Rename \"{from}\" for all of its passwords. To merge two categories, enter the other category's name.");
        var to = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        to.Items.AddRange(Categories.All(_vault.Entries).ToArray<object>());
        to.Text = from;
        f.AddRow("New name:", to);
        f.Validator = () => to.Text.Trim().Length == 0 ? "Please enter a name." : null;
        f.AddButtons("Rename");
        if (Dialogs.Run(f) != DialogResult.OK) return;

        string newName = to.Text.Trim();
        foreach (var e in _vault.Entries.Where(e => string.Equals(e.Category, from, StringComparison.CurrentCultureIgnoreCase)))
            e.Category = newName;
        SaveAndRefresh();
        _chips.SetItems(Categories.Sorted(_vault.Entries).Select(e => e.Category).Distinct(StringComparer.CurrentCultureIgnoreCase), newName);
        ApplyFilter();
    }

    void SaveAndRefresh()
    {
        try { _vault.Save(); }
        catch (Exception ex) { MessageBox.Show(this, "Could not save the vault:\n" + ex.Message, "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        RefreshData();
    }
}
