using System.Diagnostics;
using System.Drawing.Imaging;
using Microsoft.Win32;

namespace SnapShelf;

/// <summary>Tray icon, global hotkeys, clipboard watcher; owns the shelf and history windows.</summary>
sealed class AppCore : ApplicationContext
{
    public const string ShowEventName = "SnapShelf.ShowHistory";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The global shortcuts as set in Settings (HotkeyMap has the defaults); turned-off ones left out.</summary>
    List<(int Id, uint Mods, Keys Key, string Label)> Hotkeys()
    {
        var list = new List<(int, uint, Keys, string)>();
        foreach (var a in HotkeyMap.All)
            if (HotkeyMap.TryParse(HotkeyMap.Get(S, a), out var mods, out var key))
                list.Add((a.Id, mods, key, HotkeyMap.Format(mods, key)));
        return list;
    }

    string KeyOf(int id) => HotkeyMap.Get(S, HotkeyMap.ById(id));
    readonly Dictionary<int, ToolStripMenuItem> hotkeyItems = new();

    // Only registered while a scrolling capture runs.
    const int HotkeyScrollCancel = 101, HotkeyScrollDone = 102;

    public Settings S { get; }
    readonly NotifyIcon tray;
    readonly ShelfForm shelf;
    HistoryForm history;
    readonly MsgWindow msg;
    readonly System.Windows.Forms.Timer clipTimer = new() { Interval = 250 };
    readonly EventWaitHandle showEvent;
    readonly RegisteredWaitHandle showWait;
    string lastHash;
    bool capturing;

    public AppCore()
    {
        bool firstRun = !Settings.Exists;
        S = Settings.Load();
        Ocr.Mode = S.OcrEngine;
        Directory.CreateDirectory(Store.Root);
        Store.MigrateNames();
        Store.Cleanup(S.KeepDays);
        S.Save();

        shelf = new ShelfForm(this);
        _ = shelf.Handle; // UI-thread marshalling target

        // auto-delete also while running (not only at start-up)
        cleanupTimer.Tick += (_, _) => { try { Store.Cleanup(S.KeepDays); } catch (Exception ex) { Program.Log(ex); } };
        cleanupTimer.Start();

        msg = new MsgWindow(this);
        RegisterHotkeys();
        // A hotkey can be briefly held by another app (e.g. at logon). Keep retrying every 5 s;
        // warn only if it is still taken after ~15 s.
        hotkeyRetry.Tick += (_, _) =>
        {
            hotkeyTries++;
            RegisterHotkeys();
            if (pendingHotkeys.Count == 0) hotkeyRetry.Stop();
            else if (hotkeyTries == 3)
                tray.ShowBalloonTip(5000, "SnapShelf", "Shortcut already used by another app: " + string.Join(", ", pendingHotkeys.Select(h => h.Label)) +
                    "\nWin+Shift+S and the tray menu still work (will keep retrying).", ToolTipIcon.Warning);
        };
        if (pendingHotkeys.Count > 0) hotkeyRetry.Start();

        clipTimer.Tick += (_, _) => { clipTimer.Stop(); ReadClipboardImage(); };

        tray = new NotifyIcon { Icon = Icons.App, Visible = true };
        tray.ContextMenuStrip = BuildMenu();
        UpdateHotkeyLabels();
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowHistory(); };

        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        showWait = ThreadPool.RegisterWaitForSingleObject(showEvent,
            (_, _) => shelf.BeginInvoke(ShowHistory), null, -1, false);

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        if (!S.ShelfHidden) shelf.ShowShelf();

        if (firstRun)
            tray.ShowBalloonTip(5000, "SnapShelf is ready",
                $"{KeyOf(1)} region · {KeyOf(2)} full screen · {KeyOf(3)} history\nWin+Shift+S captures are kept on the shelf too", ToolTipIcon.Info);
    }

    /// <summary>Shortcut text in the tray menu and tooltip.</summary>
    void UpdateHotkeyLabels()
    {
        foreach (var (id, item) in hotkeyItems)
        {
            var a = HotkeyMap.ById(id);
            var k = HotkeyMap.Get(S, a);
            item.Text = k.Length > 0 ? $"{a.Name}\t{k}" : a.Name;
        }
        var r = KeyOf(1);
        var tip = r.Length > 0 ? $"SnapShelf — {r} to capture" : "SnapShelf";
        tray.Text = tip.Length < 64 ? tip : "SnapShelf";
    }

    void UnregisterHotkeys()
    {
        hotkeyRetry.Stop();
        pendingHotkeys.Clear();
        foreach (var a in HotkeyMap.All) Native.UnregisterHotKey(msg.Handle, a.Id);
    }

    /// <summary>While the hotkey window is open: let the keys reach it instead of starting a capture.</summary>
    public void SuspendHotkeys() => UnregisterHotkeys();

    /// <summary>(Re)register the shortcuts from Settings. Returns the ones another app already uses.</summary>
    public List<string> ApplyHotkeys()
    {
        UnregisterHotkeys();
        hotkeyTries = 0;
        RegisterHotkeys();
        UpdateHotkeyLabels();
        var failed = pendingHotkeys.Select(h => h.Label).ToList();
        pendingHotkeys.Clear();   // the user picks another key; no background retry for these
        return failed;
    }

    readonly System.Windows.Forms.Timer cleanupTimer = new() { Interval = 30 * 60 * 1000 };
    SettingsForm settingsForm;

    public void ShowSettings()
    {
        if (settingsForm == null || settingsForm.IsDisposed) settingsForm = new SettingsForm(this);
        settingsForm.Show();
        settingsForm.Activate();
    }

    /// <summary>Re-dock the shelf after the left / right setting changed.</summary>
    public void DockShelf()
    {
        S.PosX = S.PosY = null;
        S.Save();
        shelf.Relayout();
    }

    HotkeyForm hotkeyForm;

    public void ShowHotkeys()
    {
        if (hotkeyForm == null || hotkeyForm.IsDisposed) hotkeyForm = new HotkeyForm(this);
        hotkeyForm.Show();
        hotkeyForm.Activate();
    }

    readonly List<(int Id, uint Mods, Keys Key, string Label)> pendingHotkeys = new();
    readonly System.Windows.Forms.Timer hotkeyRetry = new() { Interval = 5000 };
    int hotkeyTries;

    void RegisterHotkeys()
    {
        var todo = hotkeyTries == 0 ? Hotkeys() : pendingHotkeys.ToList();
        pendingHotkeys.Clear();
        foreach (var h in todo)
            if (!Native.RegisterHotKey(msg.Handle, h.Id, h.Mods | Native.MOD_NOREPEAT, (uint)h.Key))
                pendingHotkeys.Add(h);
    }

    void OnDisplayChanged(object sender, EventArgs e) => shelf.BeginInvoke(shelf.Relayout);

    ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip { Font = new Font(Gfx.UiFont, 9.5f) };
        void Item(int id, Action a) => m.Items.Add(hotkeyItems[id] = new ToolStripMenuItem("", null, (_, _) => a()));
        Item(1, () => Later(CaptureRegion));
        Item(2, () => Later(CaptureFull));
        Item(4, () => Later(CaptureLast));
        Item(6, () => Later(CaptureScroll));
        Item(5, () => Later(CaptureText));
        Item(3, ShowHistory);
        m.Items.Add(new ToolStripMenuItem("Settings…  (auto-delete, options)", null, (_, _) => ShowSettings()) { Font = new Font(m.Font, FontStyle.Bold) });
        m.Items.Add(new ToolStripMenuItem("Hotkeys…  (change shortcuts)", null, (_, _) => ShowHotkeys()) { Font = new Font(m.Font, FontStyle.Bold) });
        var shelfItem = new ToolStripMenuItem("Show shelf") { CheckOnClick = true };
        shelfItem.Click += (_, _) => { S.ShelfHidden = !shelfItem.Checked; S.Save(); if (S.ShelfHidden) shelf.Hide(); else shelf.ShowShelf(); };
        m.Items.Add(shelfItem);
        m.Items.Add(new ToolStripSeparator());

        var watch = Toggle("Keep copied images (e.g. Win+Shift+S)", () => S.WatchClipboard, v => S.WatchClipboard = v);
        var copy = Toggle("Copy to clipboard after capture", () => S.CopyOnCapture, v => S.CopyOnCapture = v);
        var edit = Toggle("Open editor after capture", () => S.EditAfterCapture, v => S.EditAfterCapture = v);
        var right = Toggle("Dock shelf on the right", () => S.RightSide, v => { S.RightSide = v; S.PosX = S.PosY = null; shelf.Relayout(); });
        var startup = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
        startup.Click += (_, _) => SetStartup(startup.Checked);

        var keep = new ToolStripMenuItem("Auto-delete captures after");
        foreach (var d in new[] { 1, 2, 3, 7, 14, 30, 90, 0 })
        {
            var it = new ToolStripMenuItem(d == 0 ? "Never (keep forever)" : d == 1 ? "1 day" : d + " days") { Tag = d };
            it.Click += (_, _) => SetKeepDays(d);
            keep.DropDownItems.Add(it);
        }
        var custom = new ToolStripMenuItem("Custom…  (Settings)", null, (_, _) => ShowSettings());
        keep.DropDownItems.Add(new ToolStripSeparator());
        keep.DropDownItems.Add(custom);
        keep.DropDownOpening += (_, _) =>
        {
            bool preset = false;
            foreach (var it in keep.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Tag is int))
                preset |= it.Checked = (int)it.Tag == S.KeepDays;
            custom.Checked = !preset;
            custom.Text = preset ? "Custom…  (Settings)" : $"Custom: {S.KeepDays} days…  (Settings)";
        };

        var ocrMenu = new ToolStripMenuItem("Text recognition (OCR)");
        var ocrThai = new ToolStripMenuItem("Thai + English (Tesseract)");
        var ocrWin = new ToolStripMenuItem("English only (Windows OCR)");
        ocrThai.Click += (_, _) => { S.OcrEngine = "tesseract"; Ocr.Mode = S.OcrEngine; S.Save(); };
        ocrWin.Click += (_, _) => { S.OcrEngine = "windows"; Ocr.Mode = S.OcrEngine; S.Save(); };
        ocrMenu.DropDownItems.AddRange(new ToolStripItem[] { ocrThai, ocrWin });
        ocrMenu.DropDownOpening += (_, _) =>
        {
            ocrThai.Enabled = Tess.Available;
            ocrThai.Text = Tess.Available ? "Thai + English (Tesseract)" : "Thai + English (Tesseract not installed)";
            ocrThai.Checked = Ocr.UseTesseract;
            ocrWin.Checked = !Ocr.UseTesseract;
        };

        m.Items.AddRange(new ToolStripItem[] { watch, copy, edit, right, startup, keep, ocrMenu, new ToolStripSeparator() });
        m.Items.Add("Open captures folder", null, (_, _) => Process.Start("explorer.exe", $"\"{Store.Root}\""));
        m.Items.Add("Exit", null, (_, _) => Quit());

        m.Opening += (_, _) =>
        {
            shelfItem.Checked = !S.ShelfHidden;
            watch.Checked = S.WatchClipboard;
            copy.Checked = S.CopyOnCapture;
            edit.Checked = S.EditAfterCapture;
            right.Checked = S.RightSide;
            startup.Checked = StartupEnabled;
        };
        return m;
    }

    void SetKeepDays(int d)
    {
        int n = Store.Expired(d).Count;
        if (n > 0 && MessageBox.Show(
                $"Delete {n} capture{(n == 1 ? "" : "s")} older than {d} day{(d == 1 ? "" : "s")} now?\n\nThey are deleted for good (not to the Recycle Bin).",
                "SnapShelf — Auto-delete", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;
        S.KeepDays = d;
        S.Save();
        Store.Cleanup(d);
    }

    ToolStripMenuItem Toggle(string text, Func<bool> get, Action<bool> set)
    {
        var it = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = get() };
        it.Click += (_, _) => { set(it.Checked); S.Save(); };
        return it;
    }

    void Later(Action a) => shelf.BeginInvoke(a);

    public void OnHotkey(int id)
    {
        switch (id)
        {
            case 1: Later(CaptureRegion); break;
            case 2: Later(CaptureFull); break;
            case 3: Later(ToggleHistory); break;
            case 4: Later(CaptureLast); break;
            case 5: Later(CaptureText); break;
            case 6: Later(CaptureScroll); break;
            case HotkeyScrollCancel: Later(() => scroll?.Finish(false)); break;
            case HotkeyScrollDone: Later(() => scroll?.Finish(true)); break;
        }
    }

    // ---------- capturing ----------

    bool HideShelfForCapture()
    {
        bool was = shelf.Visible;
        if (was)
        {
            shelf.Hide();
            Application.DoEvents();
            Thread.Sleep(120); // let DWM drop the shelf from the composed frame
        }
        return was;
    }

    /// <summary>Freeze the screen and let the user drag an area. Null if cancelled.</summary>
    Bitmap PickArea(bool remember)
    {
        if (capturing) return null;
        capturing = true;
        bool shelfWas = HideShelfForCapture();
        try
        {
            var vs = SystemInformation.VirtualScreen;
            using var full = Gfx.Grab(vs, PixelFormat.Format32bppPArgb);
            using var ov = new CaptureOverlay(full, vs);
            if (ov.ShowDialog() != DialogResult.OK) return null;
            if (remember)
            {
                var r = ov.CapturedArea;
                S.LastRegion = new[] { r.X, r.Y, r.Width, r.Height };
                S.Save();
            }
            return ov.Result;
        }
        finally
        {
            capturing = false;
            if (shelfWas) shelf.ShowShelf();
        }
    }

    public void CaptureRegion()
    {
        var result = PickArea(true);
        if (result != null) AddCapture(result, true);
    }

    // ---------- OCR ----------

    /// <summary>Ctrl+Alt+T: drag an area, copy the text in it (nothing is saved).</summary>
    public void CaptureText()
    {
        var bmp = PickArea(false);
        if (bmp == null) return;
        ShowOcr(async () => { using (bmp) return await Ocr.ReadAsync(bmp); });
    }

    /// <summary>OCR an existing capture (shelf / history menu).</summary>
    public void OcrFile(string path) => ShowOcr(() => Ocr.ReadAsync(path));

    static void ShowOcr(Func<Task<string>> work)
    {
        var f = OcrResultForm.Run(work);   // opens at once with "Reading text…"
        f.Show();
        f.Activate();
    }

    /// <summary>Capture exactly the same screen area as the last Ctrl+Shift+S (before / after retests).</summary>
    public void CaptureLast()
    {
        if (S.LastRegion is not { Length: 4 } a) { CaptureRegion(); return; }
        var r = Rectangle.Intersect(new Rectangle(a[0], a[1], a[2], a[3]), SystemInformation.VirtualScreen);
        if (r.Width < 2 || r.Height < 2) { CaptureRegion(); return; }
        if (capturing) return;
        capturing = true;
        Bitmap result;
        bool shelfWas = HideShelfForCapture();
        try { result = Gfx.Grab(r, PixelFormat.Format24bppRgb); }
        finally
        {
            capturing = false;
            if (shelfWas) shelf.ShowShelf();
        }
        AddCapture(result, true);
    }

    ScrollSession scroll;

    /// <summary>
    /// Ctrl+Alt+S: drag an area, then scroll the page with the mouse wheel; the frames are stitched into one tall
    /// image. Enter / Done / Ctrl+Alt+S again = finish, Esc = cancel.
    /// </summary>
    public void CaptureScroll()
    {
        if (scroll != null) { scroll.Finish(true); return; }
        if (capturing) return;
        capturing = true;
        bool shelfWas = HideShelfForCapture();
        void Restore()
        {
            capturing = false;
            if (shelfWas) shelf.ShowShelf();
        }

        Bitmap first;
        Rectangle area;
        try
        {
            var vs = SystemInformation.VirtualScreen;
            using var full = Gfx.Grab(vs, PixelFormat.Format32bppPArgb);
            using var ov = new CaptureOverlay(full, vs);
            if (ov.ShowDialog() != DialogResult.OK) { Restore(); return; }
            first = ov.Result;
            area = ov.CapturedArea;
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Restore();
            return;
        }

        try
        {
            using (first) scroll = new ScrollSession(first, area);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            Restore();
            return;
        }
        Native.RegisterHotKey(msg.Handle, HotkeyScrollCancel, Native.MOD_NOREPEAT, (uint)Keys.Escape);
        Native.RegisterHotKey(msg.Handle, HotkeyScrollDone, Native.MOD_NOREPEAT, (uint)Keys.Enter);
        scroll.Ended += result =>
        {
            Native.UnregisterHotKey(msg.Handle, HotkeyScrollCancel);
            Native.UnregisterHotKey(msg.Handle, HotkeyScrollDone);
            scroll = null;
            Restore();
            if (result != null) AddCapture(result, true);
        };
        scroll.Start();
    }

    /// <summary>Put several captures into one image (oldest first = before → after), save, copy, show.</summary>
    public void Combine(List<string> paths, bool sideBySide)
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Store.TimeOf).ToList();
        if (list.Count < 2) return;
        try
        {
            string path;
            using (var b = Compose.Combine(list, sideBySide)) path = Store.Save(b);
            bool copied = false;
            try { Clip.CopyImage(path); copied = true; } catch (Exception ex) { Program.Log(ex); }
            shelf.OnNewCapture(path, copied);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            tray.ShowBalloonTip(4000, "SnapShelf", "Could not combine: " + ex.Message, ToolTipIcon.Error);
        }
    }

    public void CaptureFull()
    {
        if (capturing) return;
        capturing = true;
        Bitmap result;
        bool shelfWas = HideShelfForCapture();
        try { result = Gfx.Grab(Screen.FromPoint(Cursor.Position).Bounds, PixelFormat.Format24bppRgb); }
        finally
        {
            capturing = false;
            if (shelfWas) shelf.ShowShelf();
        }
        AddCapture(result, true);
    }

    Task saving = Task.CompletedTask;   // 2× captures are enlarged and saved one after the other, off the UI thread

    /// <summary>Save a new capture, copy it and show it on the shelf. Takes over (disposes) the bitmap.</summary>
    void AddCapture(Bitmap bmp, bool ours)
    {
        if (!ours || !S.Save2x || !Upscale.Fits(bmp.Size))
        {
            string saved;
            try
            {
                using (bmp)
                {
                    lastHash = Store.Hash(bmp);
                    saved = Store.Save(bmp);
                }
            }
            catch (Exception ex) { SaveFailed(ex); return; }
            OnSaved(saved, ours);
            return;
        }

        saving = saving.ContinueWith(_ =>
        {
            try
            {
                using (bmp)
                using (var big = Upscale.Twice(bmp))
                {
                    var hash = Store.Hash(big);
                    var path = Store.Save(big);
                    Later(() => { lastHash = hash; OnSaved(path, true); });
                }
            }
            catch (Exception ex)
            {
                try { Later(() => SaveFailed(ex)); } catch { Program.Log(ex); }   // shelf already gone: exiting
            }
        }, TaskScheduler.Default);
    }

    void SaveFailed(Exception ex)
    {
        Program.Log(ex);
        tray.ShowBalloonTip(4000, "SnapShelf", "Could not save capture: " + ex.Message, ToolTipIcon.Error);
    }

    void OnSaved(string path, bool ours)
    {
        bool copied = false;
        if (ours && S.CopyOnCapture)
        {
            try { Clip.CopyImage(path); copied = true; } catch (Exception ex) { Program.Log(ex); }
        }
        shelf.OnNewCapture(path, copied);
        if (ours && S.EditAfterCapture) Edit(path);
    }

    /// <summary>Open the mark-up editor; "save" adds the result as a new capture on the shelf.</summary>
    public void Edit(string path)
    {
        try
        {
            var f = new EditorForm(path, p => shelf.OnNewCapture(p, true));
            f.Show();
            f.Activate();
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            tray.ShowBalloonTip(4000, "SnapShelf", "Could not open image: " + ex.Message, ToolTipIcon.Error);
        }
    }

    // ---------- clipboard watcher (Win+Shift+S, Snipping Tool, "Copy image" …) ----------

    public void OnClipboardUpdate()
    {
        if (!S.WatchClipboard || capturing || Clip.OwnedByUs()) return;
        clipTimer.Stop();
        clipTimer.Start(); // read a moment later: the source app may still hold the clipboard
    }

    void ReadClipboardImage()
    {
        try
        {
            if (Clip.OwnedByUs()) return;
            var d = Clipboard.GetDataObject();
            if (d == null) return;
            // Copied files / text (Excel cells, Office shapes…) also carry bitmaps – not screenshots.
            if (d.GetDataPresent(DataFormats.FileDrop) || d.GetDataPresent(DataFormats.UnicodeText)) return;

            Image img = null;
            if (d.GetDataPresent("PNG") && d.GetData("PNG") is MemoryStream ms)
                img = Image.FromStream(new MemoryStream(ms.ToArray()));
            if (img == null && d.GetDataPresent(DataFormats.Bitmap))
                img = d.GetData(DataFormats.Bitmap) as Image;
            if (img == null) return;

            var bmp = new Bitmap(img);
            img.Dispose();
            if (bmp.Width < 8 || bmp.Height < 8 || Store.Hash(bmp) == lastHash) { bmp.Dispose(); return; }
            AddCapture(bmp, false);
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    // ---------- windows ----------

    public void ShowHistory()
    {
        if (history == null || history.IsDisposed) history = new HistoryForm(Edit, Combine, OcrFile, ShowHotkeys, ShowSettings);
        history.ShowAndFocus();
    }

    void ToggleHistory()
    {
        if (history != null && !history.IsDisposed && history.Visible && Form.ActiveForm == history) history.Hide();
        else ShowHistory();
    }

    public static bool StartupEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("SnapShelf") is string s && s.Contains(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void SetStartup(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (on) k.SetValue("SnapShelf", $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue("SnapShelf", false);
    }

    void Quit()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        UnregisterHotkeys();
        Native.RemoveClipboardFormatListener(msg.Handle);
        showWait.Unregister(null);
        showEvent.Dispose();
        tray.Visible = false;
        tray.Dispose();
        msg.DestroyHandle();
        S.Save();
        saving.Wait(5000);   // a capture taken just before Exit is still being written
        ExitThread();
    }

    /// <summary>Hidden message-only window that receives WM_HOTKEY and WM_CLIPBOARDUPDATE.</summary>
    sealed class MsgWindow : NativeWindow
    {
        readonly AppCore app;

        public MsgWindow(AppCore app)
        {
            this.app = app;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            Native.AddClipboardFormatListener(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY) app.OnHotkey((int)m.WParam);
            else if (m.Msg == Native.WM_CLIPBOARDUPDATE) app.OnClipboardUpdate();
            base.WndProc(ref m);
        }
    }
}
