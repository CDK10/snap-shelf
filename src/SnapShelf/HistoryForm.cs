using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace SnapShelf;

/// <summary>All captures, grouped by day. Multi-select, copy, drag out, delete.</summary>
sealed class HistoryForm : Form
{
    static readonly CultureInfo En = CultureInfo.InvariantCulture;
    const string Placeholder = "__placeholder";

    readonly HistoryList lv = new();
    readonly ImageList il = new();
    readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly Dictionary<string, ListViewItem> map = new(StringComparer.OrdinalIgnoreCase);
    // thumbnails already in the ImageList, with the file's write time when made (an edited file gets a new one).
    // Kept while the window is hidden, so opening it again only decodes new / changed captures.
    readonly Dictionary<string, DateTime> loaded = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Forms.Timer debounce = new() { Interval = 300 };
    readonly System.Windows.Forms.Timer statusReset = new() { Interval = 3000 };
    CancellationTokenSource cts;

    readonly Action<string> edit;
    readonly Action<List<string>, bool> combine;
    readonly Action<string> ocr;

    public HistoryForm(Action<string> edit, Action<List<string>, bool> combine, Action<string> ocr, Action showHotkeys, Action showSettings)
    {
        this.edit = edit;
        this.combine = combine;
        this.ocr = ocr;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SnapShelf — History";
        Icon = Icons.App;
        Font = new Font(Gfx.UiFont, 9.5f);
        ClientSize = new Size(1000, 660);
        MinimumSize = new Size(560, 380);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        float s = DeviceDpi / 96f;
        il.ColorDepth = ColorDepth.Depth32Bit;
        il.ImageSize = new Size(Math.Min(256, (int)(184 * s)), Math.Min(256, (int)(115 * s)));

        lv.Dock = DockStyle.Fill;
        lv.View = View.LargeIcon;
        lv.LargeImageList = il;
        lv.MultiSelect = true;
        lv.HideSelection = false;
        lv.ShowItemToolTips = true;
        lv.BorderStyle = BorderStyle.None;
        lv.ItemDrag += (_, _) => { var sel = Selected(); if (sel.Count > 0) lv.DoDragDrop(Clip.FileData(sel), DragDropEffects.Copy); };
        lv.DoubleClick += (_, _) => OpenSelected();
        lv.EditClicked += it => edit((string)it.Tag);
        lv.SelectedIndexChanged += (_, _) => UpdateStatus();
        lv.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var hit = lv.GetItemAt(e.X, e.Y);
            if (hit != null && !hit.Selected) { lv.SelectedItems.Clear(); hit.Selected = true; }
            if (lv.SelectedItems.Count > 0) ItemMenu().Show(lv, e.Location);
        };

        var ts = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 3, 6, 3), RenderMode = ToolStripRenderMode.System };
        var editBtn = Btn("Annotate (E)", EditSelected);
        editBtn.Font = new Font(Font, FontStyle.Bold);
        editBtn.ForeColor = Color.FromArgb(200, 40, 40);
        ts.Items.Add(editBtn);
        ts.Items.Add(Btn("Copy (Ctrl+C)", CopySmart));
        ts.Items.Add(Btn("Copy as files (Ctrl+Shift+C)", CopyAsFiles));
        ts.Items.Add(new ToolStripSeparator());
        ts.Items.Add(Btn("Open", OpenSelected));
        ts.Items.Add(Btn("Show in folder", ShowInFolder));
        ts.Items.Add(new ToolStripSeparator());
        ts.Items.Add(Btn("Select all", SelectAll));
        ts.Items.Add(Btn("Delete (Del)", DeleteSelected));
        var refresh = Btn("Refresh (F5)", Reload);
        refresh.Alignment = ToolStripItemAlignment.Right;
        ts.Items.Add(refresh);
        var keys = Btn("Hotkeys…", showHotkeys);
        keys.Alignment = ToolStripItemAlignment.Right;
        ts.Items.Add(keys);
        var settings = Btn("Settings…", showSettings);
        settings.Alignment = ToolStripItemAlignment.Right;
        ts.Items.Add(settings);

        var ss = new StatusStrip { SizingGrip = true };
        ss.Items.Add(status);

        Controls.Add(lv);
        Controls.Add(ts);
        Controls.Add(ss);

        debounce.Tick += (_, _) => { debounce.Stop(); if (Visible) Reload(); };
        statusReset.Tick += (_, _) => { statusReset.Stop(); UpdateStatus(); };
        Store.Changed += OnStoreChanged;

        ResumeLayout(false);
        PerformLayout();
    }

    static ToolStripButton Btn(string text, Action a)
    {
        var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, Padding = new Padding(4, 2, 4, 2) };
        b.Click += (_, _) => a();
        return b;
    }

    void OnStoreChanged()
    {
        if (IsHandleCreated && !IsDisposed)
            BeginInvoke(() => { debounce.Stop(); debounce.Start(); });
    }

    public void ShowAndFocus()
    {
        if (!Visible) { Show(); Reload(); }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        lv.Focus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            cts?.Cancel();   // thumbnails stay cached: the next open is instant
        }
        base.OnFormClosing(e);
    }

    void ClearAll()
    {
        cts?.Cancel();
        lv.Items.Clear();
        lv.Groups.Clear();
        il.Images.Clear();
        map.Clear();
        loaded.Clear();
    }

    Bitmap MakePlaceholder()
    {
        var sz = il.ImageSize;
        var b = new Bitmap(sz.Width, sz.Height);
        using var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var gp = Gfx.Round(new RectangleF(4, 4, sz.Width - 8, sz.Height - 8), 6);
        using var br = new SolidBrush(Color.FromArgb(232, 232, 236));
        g.FillPath(br, gp);
        return b;
    }

    static string DayLabel(DateTime d)
    {
        var today = DateTime.Today;
        var full = d.ToString("dddd, d MMMM yyyy", En);
        if (d.Date == today) return "Today — " + full;
        if (d.Date == today.AddDays(-1)) return "Yesterday — " + full;
        return full;
    }

    public void Reload()
    {
        cts?.Cancel();
        cts = new CancellationTokenSource();
        var token = cts.Token;

        var keepSel = new HashSet<string>(Selected(), StringComparer.OrdinalIgnoreCase);
        var files = Store.All();
        var stamp = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) { try { stamp[f] = File.GetLastWriteTimeUtc(f); } catch { stamp[f] = DateTime.MinValue; } }

        lv.BeginUpdate();
        lv.Items.Clear();
        lv.Groups.Clear();
        map.Clear();
        if (!il.Images.ContainsKey(Placeholder)) il.Images.Add(Placeholder, MakePlaceholder());
        // drop thumbnails of deleted or changed files
        foreach (var (k, t) in loaded.ToList())
            if (!stamp.TryGetValue(k, out var now) || now != t) { il.Images.RemoveByKey(k); loaded.Remove(k); }

        var groups = new Dictionary<DateTime, ListViewGroup>();
        foreach (var byDay in files.GroupBy(f => Store.TimeOf(f).Date))
        {
            var g = new ListViewGroup($"{DayLabel(byDay.Key)}  ({byDay.Count()})");
            lv.Groups.Add(g);
            groups[byDay.Key] = g;
        }
        var items = new List<ListViewItem>(files.Count);
        foreach (var f in files)
        {
            var t = Store.TimeOf(f);
            var it = new ListViewItem(t.ToString("HH:mm:ss", CultureInfo.InvariantCulture), loaded.ContainsKey(f) ? f : Placeholder)
            {
                Tag = f,
                Group = groups[t.Date],
                ToolTipText = f,
                Selected = keepSel.Contains(f),
            };
            items.Add(it);
            map[f] = it;
        }
        lv.Items.AddRange(items.ToArray());
        lv.EndUpdate();
        UpdateStatus();

        var todo = files.Where(f => !loaded.ContainsKey(f)).ToList();   // newest first
        var size = il.ImageSize;
        Task.Run(() =>
        {
            // Decoding the PNGs is the slow part: several at once, roughly newest first.
            var batch = new List<(string, DateTime, Bitmap)>();
            void Flush()
            {
                List<(string, DateTime, Bitmap)> send;
                lock (batch) { if (batch.Count == 0) return; send = batch.ToList(); batch.Clear(); }
                try { BeginInvoke(() => Apply(send, token)); } catch { foreach (var (_, _, b) in send) b.Dispose(); }
            }
            var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 4), CancellationToken = token };
            try
            {
                Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(todo, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering), opts, f =>
                {
                    Bitmap b;
                    try { b = Thumbs.Make(f, size.Width, size.Height, true); } catch { return; }
                    bool full;
                    lock (batch) { batch.Add((f, stamp[f], b)); full = batch.Count >= 12; }
                    if (full) Flush();
                });
            }
            catch (OperationCanceledException) { }
            if (token.IsCancellationRequested) { lock (batch) { foreach (var (_, _, b) in batch) b.Dispose(); } return; }
            Flush();
        }, token);
    }

    void Apply(List<(string Path, DateTime Stamp, Bitmap Thumb)> batch, CancellationToken token)
    {
        foreach (var (p, t, b) in batch)
        {
            if (!token.IsCancellationRequested && !loaded.ContainsKey(p))
            {
                il.Images.Add(p, b);
                loaded[p] = t;
                if (map.TryGetValue(p, out var it)) it.ImageKey = p;
            }
            b.Dispose();
        }
    }

    List<string> Selected() => lv.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList();

    void UpdateStatus()
    {
        if (statusReset.Enabled) return;
        int n = lv.SelectedItems.Count;
        status.Text = n == 0
            ? $"{lv.Items.Count} captures  ·  Double-click to open  ·  Pencil to annotate  ·  Ctrl/Shift+click to select several, then drag them into a chat or email  ·  {Store.Root}"
            : $"{n} selected  ·  Ctrl+C copy{(n > 1 ? " (as files)" : " image")}  ·  Ctrl+Shift+C copy as files  ·  Del delete  ·  drag out to share";
    }

    void Notice(string text)
    {
        status.Text = text;
        statusReset.Stop();
        statusReset.Start();
    }

    void CopySmart()
    {
        var sel = Selected();
        if (sel.Count == 0) { Notice("Nothing selected"); return; }
        try
        {
            if (sel.Count == 1) { Clip.CopyImage(sel[0]); Notice("Image copied — paste with Ctrl+V ✓"); }
            else { Clip.CopyFiles(sel); Notice($"Copied {sel.Count} files — paste into Explorer, chat or email with Ctrl+V ✓"); }
        }
        catch (Exception ex) { Notice("Copy failed: " + ex.Message); }
    }

    void CopyAsFiles()
    {
        var sel = Selected();
        if (sel.Count == 0) { Notice("Nothing selected"); return; }
        try { Clip.CopyFiles(sel); Notice($"Copied {sel.Count} files ✓"); }
        catch (Exception ex) { Notice("Copy failed: " + ex.Message); }
    }

    void EditSelected()
    {
        var sel = Selected();
        if (sel.Count > 0) edit(sel[0]);
    }

    /// <summary>Open in the Windows default image viewer (Photos, unless changed).</summary>
    void OpenSelected()
    {
        foreach (var p in Selected().Take(5))
            try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); }
            catch (Exception ex) { Notice("Could not open: " + ex.Message); }
    }

    void ShowInFolder()
    {
        var sel = Selected();
        if (sel.Count > 0) Process.Start("explorer.exe", $"/select,\"{sel[0]}\"");
        else Process.Start("explorer.exe", $"\"{Store.Root}\"");
    }

    void SelectAll()
    {
        lv.BeginUpdate();
        foreach (ListViewItem it in lv.Items) it.Selected = true;
        lv.EndUpdate();
        lv.Focus();
    }

    void DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (MessageBox.Show(this, $"Delete {sel.Count} capture(s)? This cannot be undone.", "SnapShelf", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            Store.Delete(sel);
    }

    ContextMenuStrip ItemMenu()
    {
        int n = lv.SelectedItems.Count;
        var m = new ContextMenuStrip { Font = Font };
        if (n == 1)
        {
            var open = m.Items.Add("Open", null, (_, _) => OpenSelected());   // bold = what a double click does
            open.Font = new Font(Font, FontStyle.Bold);
            m.Items.Add("Annotate (box / arrow / text / blur)", null, (_, _) => EditSelected());
            m.Items.Add(new ToolStripSeparator());
        }
        if (n >= 2)
        {
            var c1 = m.Items.Add($"Combine {n} side by side", null, (_, _) => combine(Selected(), true));
            c1.Font = new Font(Font, FontStyle.Bold);
            m.Items.Add($"Combine {n} top to bottom", null, (_, _) => combine(Selected(), false));
            m.Items.Add(new ToolStripSeparator());
        }
        m.Items.Add(n == 1 ? "Copy image" : $"Copy {n} files", null, (_, _) => CopySmart());
        if (n == 1) m.Items.Add("Copy as file", null, (_, _) => CopyAsFiles());
        if (n == 1) m.Items.Add("Copy text (OCR)", null, (_, _) => ocr(Selected()[0]));
        if (n >= 2) m.Items.Add("Open", null, (_, _) => OpenSelected());
        m.Items.Add("Show in folder", null, (_, _) => ShowInFolder());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(n == 1 ? "Delete" : $"Delete {n} captures", null, (_, _) => DeleteSelected());
        m.Closed += (_, _) => BeginInvoke(m.Dispose);
        return m;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool handled = true;
        if (e.Control && e.Shift && e.KeyCode == Keys.C) CopyAsFiles();
        else if (e.Control && e.KeyCode == Keys.C) CopySmart();
        else if (e.Control && e.KeyCode == Keys.A) SelectAll();
        else if (e.KeyCode == Keys.Delete) DeleteSelected();
        else if (e.KeyCode == Keys.Enter) OpenSelected();
        else if (e.KeyCode == Keys.E && !e.Control) EditSelected();
        else if (e.KeyCode == Keys.F5) Reload();
        else if (e.KeyCode == Keys.Escape) Close();
        else handled = false;
        if (handled) { e.Handled = true; e.SuppressKeyPress = true; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Store.Changed -= OnStoreChanged; cts?.Cancel(); il.Dispose(); debounce.Dispose(); statusReset.Dispose(); }
        base.Dispose(disposing);
    }
}
