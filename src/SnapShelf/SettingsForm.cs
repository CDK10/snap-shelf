namespace SnapShelf;

/// <summary>Tray → Settings…: auto-delete age, what happens after a capture, shelf / startup / OCR, link to hotkeys.</summary>
sealed class SettingsForm : Form
{
    readonly AppCore app;
    readonly CheckBox autoDelete = new() { Text = "Delete captures older than", AutoSize = true };
    readonly NumericUpDown days = new() { Minimum = 1, Maximum = 365, Width = 60, TextAlign = HorizontalAlignment.Center };
    readonly Label daysUnit = new() { Text = "days", AutoSize = true };
    readonly Label preview = new() { AutoSize = true, ForeColor = Color.FromArgb(90, 90, 100) };
    readonly CheckBox copy = new() { Text = "Copy to clipboard after capture", AutoSize = true };
    readonly CheckBox edit = new() { Text = "Open the editor after capture", AutoSize = true };
    readonly CheckBox twice = new() { Text = "Save captures at 2× size (clearer text when enlarged, bigger files)", AutoSize = true };
    readonly CheckBox watch = new() { Text = "Keep images copied by other tools (e.g. Win+Shift+S)", AutoSize = true };
    readonly CheckBox right = new() { Text = "Dock the shelf on the right", AutoSize = true };
    readonly CheckBox startup = new() { Text = "Start with Windows", AutoSize = true };
    readonly RadioButton ocrThai = new() { Text = "Thai + English (Tesseract)", AutoSize = true };
    readonly RadioButton ocrWin = new() { Text = "English only (Windows OCR)", AutoSize = true };
    static readonly Color Bad = Color.FromArgb(200, 40, 40), Sub = Color.FromArgb(90, 90, 100);

    public SettingsForm(AppCore app)
    {
        this.app = app;
        var s = app.S;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SnapShelf — Settings";
        Icon = Icons.App;
        Font = new Font(Gfx.UiFont, 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18, 12, 18, 12);

        var col = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(Padding.Left, Padding.Top),
        };
        void Add(Control c, int top = 2) { c.Margin = new Padding(c.Margin.Left, top, 0, 2); col.Controls.Add(c); }
        Label Head(string t) => new() { Text = t, AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        Label Note(string t) => new() { Text = t, AutoSize = true, ForeColor = Sub, MaximumSize = new Size(470, 0), Margin = new Padding(20, 0, 0, 2) };

        // --- auto-delete ---
        Add(Head("Auto-delete"), 0);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        autoDelete.Margin = new Padding(0, 5, 4, 0);
        days.Margin = new Padding(0, 2, 6, 0);
        daysUnit.Margin = new Padding(0, 5, 0, 0);
        row.Controls.AddRange(new Control[] { autoDelete, days, daysUnit });
        Add(row, 4);
        Add(Note("Counted from when each capture was taken (2 days = 48 hours). Checked when SnapShelf starts and every 30 minutes. Deleted for good, not to the Recycle Bin."));
        preview.Margin = new Padding(20, 2, 0, 0);
        Add(preview);

        autoDelete.Checked = s.KeepDays > 0;
        days.Value = Math.Clamp(s.KeepDays > 0 ? s.KeepDays : 30, 1, 365);
        autoDelete.CheckedChanged += (_, _) => UpdatePreview();
        days.ValueChanged += (_, _) => UpdatePreview();

        // --- after capturing ---
        Add(Head("After a capture"), 16);
        copy.Checked = s.CopyOnCapture;
        edit.Checked = s.EditAfterCapture;
        twice.Checked = s.Save2x;
        Add(copy, 4);
        Add(edit);
        Add(twice);

        // --- general ---
        Add(Head("General"), 16);
        watch.Checked = s.WatchClipboard;
        right.Checked = s.RightSide;
        startup.Checked = AppCore.StartupEnabled;
        Add(watch, 4);
        Add(right);
        Add(startup);

        // --- OCR ---
        Add(Head("Text recognition (OCR)"), 16);
        ocrThai.Enabled = Tess.Available;
        if (!Tess.Available) ocrThai.Text += "  — not installed";
        ocrThai.Checked = Ocr.UseTesseract;
        ocrWin.Checked = !Ocr.UseTesseract;
        Add(ocrThai, 4);
        Add(ocrWin);

        // --- buttons ---
        var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        var cancel = new Button { Text = "Cancel", AutoSize = true };
        var save = new Button { Text = "Save", AutoSize = true };
        var keys = new Button { Text = "Hotkeys…", AutoSize = true, Margin = new Padding(0, 3, 110, 3) };
        cancel.Click += (_, _) => Close();
        save.Click += (_, _) => SaveNow();
        keys.Click += (_, _) => app.ShowHotkeys();
        bar.Controls.AddRange(new Control[] { cancel, save, keys });
        Add(bar, 18);
        CancelButton = cancel;
        AcceptButton = save;

        Controls.Add(col);
        ResumeLayout(false);
        PerformLayout();
        UpdatePreview();
    }

    int KeepDays => autoDelete.Checked ? (int)days.Value : 0;

    void UpdatePreview()
    {
        days.Enabled = daysUnit.Enabled = autoDelete.Checked;
        int total = Store.All().Count;
        if (!autoDelete.Checked)
        {
            preview.Text = $"Off — all {total} captures are kept until you delete them.";
            preview.ForeColor = Sub;
            return;
        }
        int n = Store.Expired(KeepDays).Count;
        preview.Text = n > 0
            ? $"{n} of {total} captures are older than {KeepDays} day{(KeepDays == 1 ? "" : "s")} and will be deleted when you press Save."
            : $"Nothing to delete right now ({total} captures, all newer than {KeepDays} day{(KeepDays == 1 ? "" : "s")}).";
        preview.ForeColor = n > 0 ? Bad : Sub;
    }

    void SaveNow()
    {
        int keep = KeepDays;
        int n = Store.Expired(keep).Count;
        if (n > 0 && MessageBox.Show(this,
                $"Delete {n} capture{(n == 1 ? "" : "s")} older than {keep} day{(keep == 1 ? "" : "s")} now?\n\nThey are deleted for good (not to the Recycle Bin).",
                "SnapShelf — Auto-delete", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;

        var s = app.S;
        bool moveShelf = s.RightSide != right.Checked;
        s.KeepDays = keep;
        s.CopyOnCapture = copy.Checked;
        s.EditAfterCapture = edit.Checked;
        s.Save2x = twice.Checked;
        s.WatchClipboard = watch.Checked;
        s.RightSide = right.Checked;
        s.OcrEngine = ocrWin.Checked ? "windows" : "tesseract";
        Ocr.Mode = s.OcrEngine;
        s.Save();
        if (startup.Checked != AppCore.StartupEnabled) AppCore.SetStartup(startup.Checked);
        if (moveShelf) app.DockShelf();
        Store.Cleanup(keep);
        Close();
    }
}
