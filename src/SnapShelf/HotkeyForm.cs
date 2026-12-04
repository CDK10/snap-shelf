namespace SnapShelf;

/// <summary>
/// Tray → Hotkeys…: change the global shortcuts. Click a box and press the new keys; Backspace turns one off.
/// The shortcuts are switched off while this window is open, so pressing them here doesn't start a capture.
/// </summary>
sealed class HotkeyForm : Form
{
    readonly AppCore app;
    readonly Dictionary<HotkeyAction, string> values = new();
    readonly Dictionary<HotkeyAction, KeyBox> boxes = new();
    readonly Label status = new();
    static readonly Color Bad = Color.FromArgb(200, 40, 40), Good = Color.FromArgb(30, 130, 60), Hint = Color.FromArgb(90, 90, 100);
    const string HintText = "Click a box, then press the new shortcut  ·  Backspace = turn off";

    public HotkeyForm(AppCore app)
    {
        this.app = app;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SnapShelf — Hotkeys";
        Icon = Icons.App;
        Font = new Font(Gfx.UiFont, 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16, 12, 16, 12);

        var grid = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Padding = new Padding(0, 4, 0, 8),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        foreach (var a in HotkeyMap.All)
        {
            values[a] = HotkeyMap.Get(app.S, a);
            var name = new Label { Text = a.Name, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 16, 6) };
            var box = new KeyBox { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 8, 4) };
            var off = new Button { Text = "Off", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 0, 3) };
            boxes[a] = box;
            box.Picked += (mods, key) => Pick(a, mods, key);
            box.Cleared += () => Set(a, "");
            box.Rejected += msg => Say(msg, Bad);
            box.Leave += (_, _) => ShowValue(a);
            box.Released += () => ShowValue(a);
            off.Click += (_, _) => { Set(a, ""); box.Focus(); };
            grid.Controls.Add(name);
            grid.Controls.Add(box);
            grid.Controls.Add(off);
            ShowValue(a);
        }

        status.AutoSize = true;
        status.Dock = DockStyle.Top;
        status.Padding = new Padding(0, 2, 0, 10);
        status.MaximumSize = new Size(520, 0);
        Say(HintText, Hint);

        var bar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            WrapContents = false,
        };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "Save", AutoSize = true };
        var reset = new Button { Text = "Reset to defaults", AutoSize = true, Margin = new Padding(0, 3, 60, 3) };
        cancel.Click += (_, _) => Close();
        save.Click += (_, _) => SaveNow();
        reset.Click += (_, _) =>
        {
            foreach (var a in HotkeyMap.All) { values[a] = a.Default; ShowValue(a); }
            Say("Defaults restored — press Save to keep them", Hint);
        };
        bar.Controls.Add(cancel);
        bar.Controls.Add(save);
        bar.Controls.Add(reset);
        CancelButton = cancel;

        var outer = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(Padding.Left, Padding.Top),
        };
        grid.Dock = status.Dock = bar.Dock = DockStyle.Fill;
        outer.Controls.Add(grid);
        outer.Controls.Add(status);
        outer.Controls.Add(bar);
        Controls.Add(outer);
        ResumeLayout(false);
        PerformLayout();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        app.SuspendHotkeys();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        app.ApplyHotkeys();   // back on (saved values, or the old ones after Cancel)
    }

    void ShowValue(HotkeyAction a) => boxes[a].Text = values[a].Length > 0 ? values[a] : "(off)";

    void Say(string text, Color c)
    {
        status.Text = text;
        status.ForeColor = c;
    }

    void Pick(HotkeyAction a, uint mods, Keys key)
    {
        var s = HotkeyMap.Format(mods, key);
        var other = values.FirstOrDefault(kv => kv.Key != a && string.Equals(kv.Value, s, StringComparison.OrdinalIgnoreCase)).Key;
        if (other != null)
        {
            Say($"{s} is already used for \"{other.Name}\"", Bad);
            ShowValue(a);
            return;
        }
        Set(a, s);
    }

    void Set(HotkeyAction a, string s)
    {
        values[a] = s;
        ShowValue(a);
        Say(s.Length > 0 ? $"{a.Name}: {s}  — press Save to keep it" : $"{a.Name}: turned off  — press Save to keep it", Hint);
    }

    void SaveNow()
    {
        app.S.Hotkeys = HotkeyMap.All.ToDictionary(a => a.Key, a => values[a]);
        app.S.Save();
        var failed = app.ApplyHotkeys();
        if (failed.Count == 0) { Close(); return; }
        app.SuspendHotkeys();   // still editing: keep the keys reaching this window
        Say("Saved, but another program already uses: " + string.Join(", ", failed) + " — pick a different one", Bad);
    }

    /// <summary>A box that shows a shortcut and records the next one pressed in it.</summary>
    sealed class KeyBox : TextBox
    {
        public event Action<uint, Keys> Picked;
        public event Action Cleared;
        public event Action<string> Rejected;
        public event Action Released;   // modifiers let go without a key: show the saved value again

        public KeyBox()
        {
            ReadOnly = true;
            BackColor = SystemColors.Window;
            ShortcutsEnabled = false;
            TextAlign = HorizontalAlignment.Center;
            Cursor = Cursors.Hand;
        }

        // tinted while it is listening for keys; no text selection (it isn't an ordinary text field)
        protected override void OnEnter(EventArgs e) { base.OnEnter(e); BackColor = Color.FromArgb(225, 238, 252); BeginInvoke(() => SelectionLength = 0); }
        protected override void OnLeave(EventArgs e) { base.OnLeave(e); BackColor = SystemColors.Window; }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); SelectionLength = 0; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            var mods = keyData & Keys.Modifiers;
            // plain Tab / Shift+Tab move between boxes; plain Esc closes the window
            if ((key == Keys.Tab && (mods == Keys.None || mods == Keys.Shift)) || (key == Keys.Escape && mods == Keys.None))
                return base.ProcessCmdKey(ref msg, keyData);
            Press(key, mods);
            return true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            // Print Screen only sends a key-up
            if (e.KeyCode == Keys.PrintScreen) Picked?.Invoke(HotkeyMap.ModsOf(e.Modifiers), Keys.PrintScreen);
            else if (e.Modifiers == Keys.None && Text.EndsWith("+…")) Released?.Invoke();
        }

        void Press(Keys key, Keys mods)
        {
            if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
            {
                var m = HotkeyMap.ModsOf(mods);
                if (m != 0) Text = HotkeyMap.Format(m, Keys.None).Replace("+None", "+…");
                return;
            }
            if (mods == Keys.None && key is Keys.Back or Keys.Delete) { Cleared?.Invoke(); return; }
            if (key is Keys.Packet or Keys.ProcessKey or Keys.None) { Rejected?.Invoke("That key can't be used as a shortcut"); return; }
            uint mm = HotkeyMap.ModsOf(mods);
            if (mm == 0 && !HotkeyMap.StandsAlone(key)) { Rejected?.Invoke("Add Ctrl, Alt or Shift (only F1–F24 and Print Screen work alone)"); return; }
            Picked?.Invoke(mm, key);
        }
    }
}
