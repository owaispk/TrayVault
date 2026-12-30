namespace TrayVault;

/// <summary>Small form builder: a column of labelled fields with OK / Cancel.</summary>
sealed class FieldForm : Form
{
    readonly TableLayoutPanel _grid;
    public Func<string?>? Validator;

    public FieldForm(string title, string? message, int fieldWidth = 300)
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title;
        Icon = Theme.WindowIcon;
        Font = Theme.Ui(10);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18, 14, 18, 14);

        _grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, fieldWidth));
        Controls.Add(_grid);

        if (message != null) AddNote(message, bottomGap: 10);
    }

    public Label AddNote(string text, int bottomGap = 4, bool gray = false)
    {
        var label = new Label
        {
            Text = text, AutoSize = true, MaximumSize = new Size(440, 0),
            Margin = new Padding(3, 3, 3, bottomGap),
            ForeColor = gray ? SystemColors.GrayText : SystemColors.ControlText,
        };
        AddSpanning(label);
        return label;
    }

    public void AddSpanning(Control c)
    {
        _grid.Controls.Add(c, 0, _grid.RowCount);
        _grid.SetColumnSpan(c, 2);
        _grid.RowCount++;
    }

    public void AddRow(string label, Control field)
    {
        _grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, _grid.RowCount);
        field.Dock = DockStyle.Fill;
        _grid.Controls.Add(field, 1, _grid.RowCount);
        _grid.RowCount++;
    }

    public TextBox AddText(string label, string value = "", bool secret = false, string placeholder = "")
    {
        var tb = new TextBox { Text = value, UseSystemPasswordChar = secret, PlaceholderText = placeholder };
        AddRow(label, tb);
        return tb;
    }

    public void AddButtons(string okText = "OK")
    {
        var ok = new Button { Text = okText, AutoSize = true, MinimumSize = new Size(88, 0) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(88, 0), DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            var error = Validator?.Invoke();
            if (error != null) { MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            DialogResult = DialogResult.OK;
        };
        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill,
            Margin = new Padding(0, 12, 0, 0),
        };
        panel.Controls.Add(cancel);
        panel.Controls.Add(ok);
        AddSpanning(panel);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindow(Handle);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Theme.Style(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
    }
}

static class Dialogs
{
    public static Form? Current { get; private set; }

    public static DialogResult Run(Form form)
    {
        var previous = Current;
        Current = form;
        try { return form.ShowDialog(); }
        finally { Current = previous; }
    }

    public static string? AskPassword(string title, string message)
    {
        using var f = new FieldForm(title, message);
        var pw = f.AddText("Master password:", secret: true);
        f.AddButtons("Unlock");
        return Run(f) == DialogResult.OK ? pw.Text : null;
    }

    const int RevealSeconds = 30;

    /// <summary>
    /// Shows one password in plain text, only after the master password is typed again.
    /// The window closes itself after <see cref="RevealSeconds"/> seconds.
    /// </summary>
    public static void RevealPassword(Vault vault, Entry entry)
    {
        var master = AskPassword("Show password",
            $"Type your master password to show the password for \"{entry.Name}\".");
        if (master == null) return;

        bool ok;
        Cursor.Current = Cursors.WaitCursor;
        try { ok = vault.VerifyMaster(master); }
        catch (Exception ex)
        {
            MessageBox.Show("Could not check the master password:\n" + ex.Message, "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        finally { master = null; Cursor.Current = Cursors.Default; }

        if (!ok)
        {
            MessageBox.Show("That master password is not correct.", "TrayVault", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        using var f = new FieldForm("Show password", entry.Name);
        if (!string.IsNullOrEmpty(entry.Username))
        {
            var user = f.AddText("Username:", entry.Username);
            user.ReadOnly = true;
        }
        var pw = f.AddText("Password:", entry.Password);
        pw.ReadOnly = true;
        pw.Font = new Font("Consolas", 12f);
        pw.MinimumSize = new Size(320, 0);
        var note = f.AddNote("", gray: true);

        var copy = new Button { Text = "Copy password", AutoSize = true, MinimumSize = new Size(110, 0) };
        var close = new Button { Text = "Close", AutoSize = true, MinimumSize = new Size(88, 0), DialogResult = DialogResult.Cancel };
        copy.Click += (_, _) =>
        {
            try { SecureClipboard.Copy(entry.Password, 20); copy.Text = "Copied ✓"; }
            catch (Exception ex) { MessageBox.Show(f, "Couldn't copy: " + ex.Message, "TrayVault"); }
        };
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        panel.Controls.Add(close);
        panel.Controls.Add(copy);
        f.AddSpanning(panel);
        f.CancelButton = close;
        f.AcceptButton = close;

        int left = RevealSeconds;
        void UpdateNote() => note.Text = $"This window hides the password and closes in {left} s.";
        UpdateNote();
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => { if (--left <= 0) f.Close(); else UpdateNote(); };
        f.Shown += (_, _) => { pw.SelectionLength = 0; close.Focus(); timer.Start(); };
        f.FormClosed += (_, _) => { timer.Stop(); pw.Clear(); };
        Run(f);
    }

    public static string? NewMasterPassword(string title, string message)
    {
        using var f = new FieldForm(title, message);
        var pw = f.AddText("New master password:", secret: true);
        var confirm = f.AddText("Type it again:", secret: true);
        f.AddNote("Use a long passphrase (e.g. 4–5 random words). It is the only thing protecting your passwords " +
                  "if someone copies the vault file. If you forget it, the passwords cannot be recovered.", gray: true);
        f.Validator = () =>
            pw.Text.Length < 10 ? "The master password must be at least 10 characters long." :
            pw.Text != confirm.Text ? "The two passwords don't match." : null;
        f.AddButtons("Save");
        return Run(f) == DialogResult.OK ? pw.Text : null;
    }

    /// <summary>Add (existing == null) or edit an entry. Passwords are never displayed.</summary>
    public static bool EditEntry(Entry? existing, IEnumerable<Entry> allEntries, out Entry result, string? suggestedCategory = null)
    {
        bool isNew = existing == null;
        result = existing ?? new Entry { Category = suggestedCategory ?? Categories.Default };
        string? generated = null;

        using var f = new FieldForm(isNew ? "Add password" : "Edit password", null);
        var name = f.AddText("Name:", result.Name, placeholder: "e.g. Office PC (RDP), Gmail, Salary sheet");
        var category = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
        category.Items.AddRange(Categories.All(allEntries).ToArray<object>());
        category.Text = result.Category;
        f.AddRow("Category:", category);
        f.AddNote("Pick a category, or type a new one to create it.", gray: true);
        var user = f.AddText("Username:", result.Username, placeholder: "optional");
        var pw = f.AddText("Password:", secret: true,
            placeholder: isNew ? "paste or type the password" : "leave empty to keep the current password");

        var gen = new Button { Text = "Generate a strong password", AutoSize = true, Anchor = AnchorStyles.Left };
        var genNote = f.AddNote("", gray: true);
        gen.Click += (_, _) =>
        {
            generated = PasswordGenerator.Generate();
            pw.Text = generated;
            genNote.Text = "A strong 20-character password was generated (hidden). After saving, copy it from the tray picker.";
        };
        f.AddRow("", gen);

        var fav = new CheckBox { Text = "Favorite — pin it at the top of the tray panel", Checked = result.Favorite, AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        f.AddRow("", fav);

        f.Validator = () =>
            name.Text.Trim().Length == 0 ? "Please enter a name." :
            isNew && pw.Text.Length == 0 ? "Please enter the password." : null;
        f.AddButtons("Save");

        if (Run(f) != DialogResult.OK) return false;

        result.Name = name.Text.Trim();
        var cat = category.Text.Trim();
        // reuse the existing spelling if the user typed a known category in different case
        result.Category = cat.Length == 0 ? Categories.Default :
            Categories.All(allEntries).FirstOrDefault(c => string.Equals(c, cat, StringComparison.CurrentCultureIgnoreCase)) ?? cat;
        result.Username = user.Text.Trim();
        result.Favorite = fav.Checked;
        if (pw.Text.Length > 0) result.Password = pw.Text;
        result.Updated = DateTime.UtcNow;
        pw.Clear();
        return true;
    }
}
