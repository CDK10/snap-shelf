using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace SnapShelf;

/// <summary>
/// Always-on-top capture shelf:
///   header (● 5/152 · file name · size · PNG) / thumbnail strip + large preview / Hide · Copy Image · ▲ ▼
/// </summary>
sealed class ShelfForm : Form
{
    const string GUp = "", GDown = "", GHistory = "", GLeft = "", GRight = "",
                 GCheck = "", GEdit = Gfx.EditGlyph;
    const int VisibleThumbs = 4;

    static readonly Color Bg = Color.FromArgb(28, 28, 32), Tile = Color.FromArgb(44, 44, 50), Well = Color.FromArgb(17, 17, 20),
        Btn = Color.FromArgb(56, 56, 63), BtnHover = Color.FromArgb(78, 78, 87), Sub = Color.FromArgb(185, 185, 196),
        Accent = Color.FromArgb(59, 130, 246), Ok = Color.FromArgb(22, 163, 74), Live = Color.FromArgb(34, 197, 94),
        Red = Color.FromArgb(229, 57, 53);

    readonly AppCore app;
    List<string> items = new();
    readonly HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    int current, first;   // current = item shown in the preview; first = top of the thumbnail strip
    readonly List<(int Index, Rectangle Rect)> thumbs = new();
    readonly List<(string Id, Rectangle Rect)> buttons = new();
    Rectangle previewRect, headerRect, counterRect, nameRect, infoRect, badgeRect;
    bool collapsed, moving, pressMove;
    int expandedWidth, expandedHeight;
    string hover, down;   // hit ids: "t:<index>", "preview", "edit", button id, "move"
    Point downPt;
    string flashPath, flashText;
    Color flashColor;
    readonly System.Windows.Forms.Timer flashTimer = new() { Interval = 1200 };
    // Auto-hide: collapse after 10 s open with no mouse activity on it.
    readonly System.Windows.Forms.Timer idleTimer = new() { Interval = 10_000 };
    // After a capture: pop the full shelf open for 5 s, then tuck it back (unless the mouse takes over).
    readonly System.Windows.Forms.Timer peekTimer = new() { Interval = 5_000 };
    bool busy;   // context menu open / dragging a capture out
    // Mouse resting on the preview: show the capture large beside the shelf.
    readonly System.Windows.Forms.Timer bigTimer = new() { Interval = 350 };
    readonly PreviewPopup big = new();
    string bigPath;   // what the large view shows, null = closed
    readonly System.Windows.Forms.Timer topTimer = new() { Interval = 2000 };
    Font iconFont, textFont, boldFont, smallFont;

    public ShelfForm(AppCore app)
    {
        this.app = app;
        collapsed = app.S.Collapsed = true;   // always start hidden (the thin tab at the edge)
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Bg;   // fully opaque: a translucent (layered) window loses ClearType and text looks blurry
        Text = "SnapShelf";
        flashTimer.Tick += (_, _) => { flashTimer.Stop(); flashPath = null; Invalidate(); };
        // Something (other apps, full-screen switches) can knock us out of the topmost band — re-assert it.
        topTimer.Tick += (_, _) => { if (IsHandleCreated && Visible) Native.KeepOnTop(Handle); };
        topTimer.Start();
        idleTimer.Tick += (_, _) =>
        {
            if (collapsed || !Visible) { idleTimer.Stop(); return; }
            if (busy || moving || Bounds.Contains(Cursor.Position)) return;   // in use: check again later
            idleTimer.Stop();
            SetCollapsed(true);
        };
        peekTimer.Tick += (_, _) =>
        {
            peekTimer.Stop();
            if (collapsed || !Visible) return;
            if (busy || moving || Bounds.Contains(Cursor.Position)) { KickIdle(); return; }   // in use: normal auto-hide
            SetCollapsed(true);
        };
        _ = big.Handle;   // must exist before its loader can call back
        bigTimer.Tick += (_, _) => { bigTimer.Stop(); if (hover == "preview" && !busy && MouseButtons == MouseButtons.None) ShowBig(); };
        Store.Changed += () => { if (IsHandleCreated && !IsDisposed) BeginInvoke(Reload); };
        MakeFonts();
        Reload();
    }

    // Never steal focus from the app you're working in; no taskbar / Alt+Tab entry.
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.RoundCorners(Handle);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        MakeFonts();
        Relayout();
    }

    float Sc => DeviceDpi / 96f;
    int P(float v) => (int)Math.Round(v * Sc);
    static int Clamp(int v, int lo, int hi) => hi < lo ? lo : Math.Max(lo, Math.Min(hi, v));
    string Current => items.Count > 0 ? items[Clamp(current, 0, items.Count - 1)] : null;

    void MakeFonts()
    {
        iconFont?.Dispose(); textFont?.Dispose(); boldFont?.Dispose(); smallFont?.Dispose();
        // Whole-pixel sizes render crisper with GDI ClearType.
        iconFont = new Font(Gfx.IconFont, (float)Math.Round(11 * Sc), GraphicsUnit.Pixel);
        textFont = new Font(Gfx.UiFont, (float)Math.Round(12 * Sc), GraphicsUnit.Pixel);
        boldFont = new Font(Gfx.UiFont, (float)Math.Round(12 * Sc), FontStyle.Bold, GraphicsUnit.Pixel);
        smallFont = new Font(Gfx.UiFont, (float)Math.Round(11 * Sc), GraphicsUnit.Pixel);
    }

    // ---------- public API ----------

    public void ShowShelf()
    {
        Relayout();
        if (!Visible) Show();
        KickIdle();
    }

    /// <summary>Restart the 10 s auto-hide countdown (only while expanded).</summary>
    void KickIdle()
    {
        idleTimer.Stop();
        if (!collapsed) idleTimer.Start();
    }

    public void OnNewCapture(string path, bool copied)
    {
        // Open the full shelf on the new capture for 5 s, then collapse back to the thin tab.
        Reload();
        current = Math.Max(0, items.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)));
        if (app.S.ShelfHidden) { Relayout(); return; }   // shelf turned off in the tray menu: stay out of the way
        if (collapsed) SetCollapsed(false); else Relayout();
        ShowShelf();
        Flash(path, copied ? "Copied ✓" : "Saved", copied ? Ok : Accent);
        idleTimer.Stop();
        peekTimer.Stop();
        peekTimer.Start();
    }

    public void Reload()
    {
        var cur = Current;
        items = Store.All();
        int i = cur == null ? -1 : items.FindIndex(p => string.Equals(p, cur, StringComparison.OrdinalIgnoreCase));
        current = i >= 0 ? i : Clamp(current, 0, Math.Max(0, items.Count - 1));
        selected.RemoveWhere(p => !items.Contains(p, StringComparer.OrdinalIgnoreCase));
        Thumbs.Keep(items.Skip(Math.Max(0, Math.Min(first, current) - VisibleThumbs)).Take(VisibleThumbs * 4));
        Relayout();
    }

    public void Relayout()
    {
        thumbs.Clear();
        buttons.Clear();

        int W = P(260), pad = P(8), hh = P(32), tw = P(40), th = P(30), gap = P(5), bh = P(26);
        int colH = VisibleThumbs * th + (VisibleThumbs - 1) * gap;

        // header
        headerRect = new Rectangle(0, 0, W, pad + hh);
        counterRect = new Rectangle(pad, pad, P(48), P(16));
        badgeRect = new Rectangle(W - pad - P(30), pad, P(30), P(16));
        buttons.Add(("history", new Rectangle(badgeRect.X - P(25), pad - P(3), P(22), P(22))));
        int nameX = pad + P(50);
        nameRect = new Rectangle(nameX, pad - P(2), badgeRect.X - P(28) - nameX, P(17));
        infoRect = new Rectangle(nameX, pad + P(15), nameRect.Width, P(15));

        // thumbnail strip + preview
        int y0 = pad + hh + P(2);
        if (items.Count > 0)
        {
            current = Clamp(current, 0, items.Count - 1);
            if (current < first) first = current;
            if (current >= first + VisibleThumbs) first = current - VisibleThumbs + 1;
            first = Clamp(first, 0, Math.Max(0, items.Count - VisibleThumbs));
            for (int i = 0; i < VisibleThumbs && first + i < items.Count; i++)
                thumbs.Add((first + i, new Rectangle(pad, y0 + i * (th + gap), tw, th)));
        }
        else current = first = 0;
        int px = pad + tw + P(6);
        previewRect = new Rectangle(px, y0, W - pad - px, colH);

        // bottom bar
        int by = y0 + colH + P(8), nav = P(24);
        var downR = new Rectangle(W - pad - nav, by, nav, bh);
        var upR = new Rectangle(downR.X - P(3) - nav, by, nav, bh);
        var hideR = new Rectangle(pad, by, P(52), bh);
        buttons.Add(("hide", hideR));
        buttons.Add(("copy", Rectangle.FromLTRB(hideR.Right + P(6), by, upR.X - P(6), by + bh)));
        buttons.Add(("up", upR));
        buttons.Add(("down", downR));
        int ew = W, eh = by + bh + pad;

        // Where the expanded shelf sits: custom spot (dragged there) or docked mid-edge.
        Point? anchor = moving && !collapsed ? Location
            : app.S.PosX is int sx && app.S.PosY is int sy ? new Point(sx, sy) : null;
        Rectangle wa;
        int ex, ey;
        if (anchor is Point a)
        {
            wa = Screen.FromPoint(new Point(a.X + ew / 2, a.Y + P(20))).WorkingArea;
            ex = a.X; ey = a.Y;
        }
        else
        {
            wa = Screen.PrimaryScreen.WorkingArea;
            ex = app.S.RightSide ? wa.Right - ew - P(6) : wa.Left + P(6);
            ey = wa.Top + (wa.Height - eh) / 2;
        }
        ex = Clamp(ex, wa.Left, wa.Right - ew);
        ey = Clamp(ey, wa.Top, wa.Bottom - eh);
        expandedWidth = ew;
        expandedHeight = eh;

        if (collapsed)
        {
            thumbs.Clear();
            buttons.Clear();
            int w = P(18), h = P(84);
            buttons.Add(("expand", new Rectangle(0, 0, w, h)));
            int x = app.S.RightSide ? wa.Right - w : wa.Left;
            int ty = moving ? Top : ey + eh / 2 - h / 2;
            Bounds = new Rectangle(x, Clamp(ty, wa.Top, wa.Bottom - h), w, h);
        }
        else Bounds = new Rectangle(ex, ey, ew, eh);
        if (bigPath != null && (collapsed || Current == null)) HideBig();
        else if (bigPath != null && bigPath != Current) ShowBig();   // wheel / ▲▼ while it is open
        if (IsHandleCreated) Native.KeepOnTop(Handle);
        Invalidate();
    }

    // ---------- large view ----------

    void ShowBig()
    {
        if (collapsed || !Visible || Current == null) return;
        bigPath = Current;
        big.Popup(bigPath, Bounds, previewRect.Size);
    }

    void HideBig()
    {
        bigTimer.Stop();
        bigPath = null;
        big.Dismiss();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) HideBig();   // also keeps it out of our own captures
    }

    // ---------- moving the shelf ----------

    void MoveTo(Point cursor)
    {
        var wa = Screen.FromPoint(cursor).WorkingArea;
        if (collapsed)
        {
            // The tab slides along the edge; pull it past the middle of the screen to switch sides.
            app.S.RightSide = cursor.X > wa.Left + wa.Width / 2;
            Location = new Point(app.S.RightSide ? wa.Right - Width : wa.Left, Clamp(cursor.Y - downPt.Y, wa.Top, wa.Bottom - Height));
            Invalidate();
            return;
        }
        int nx = cursor.X - downPt.X, ny = cursor.Y - downPt.Y, snap = P(24);
        if (Math.Abs(nx - wa.Left) < snap) nx = wa.Left + P(6);                       // snap to edges
        else if (Math.Abs(nx + Width - wa.Right) < snap) nx = wa.Right - Width - P(6);
        Location = new Point(Clamp(nx, wa.Left, wa.Right - Width), Clamp(ny, wa.Top, wa.Bottom - Height));
    }

    void EndMove()
    {
        moving = false;
        var wa = Screen.FromRectangle(Bounds).WorkingArea;
        app.S.RightSide = Left + Width / 2 > wa.Left + wa.Width / 2;
        if (collapsed)
        {
            app.S.PosX = app.S.RightSide ? wa.Right - expandedWidth - P(6) : wa.Left + P(6);
            app.S.PosY = Top + Height / 2 - expandedHeight / 2;
        }
        else { app.S.PosX = Left; app.S.PosY = Top; }
        app.S.Save();
        Relayout();
    }

    void ResetPosition()
    {
        app.S.PosX = app.S.PosY = null;
        app.S.Save();
        Relayout();
    }

    void SetCollapsed(bool c)
    {
        peekTimer.Stop();
        collapsed = c;
        app.S.Collapsed = c;
        app.S.Save();
        hover = null;
        Relayout();
        KickIdle();
    }

    void Flash(string path, string text, Color color)
    {
        flashPath = path; flashText = text; flashColor = color;
        flashTimer.Stop(); flashTimer.Start();
        Invalidate();
    }

    // ---------- painting ----------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

        if (collapsed)
        {
            var r = buttons[0].Rect;
            if (flashPath != null) using (var fb = new SolidBrush(flashColor)) g.FillRectangle(fb, r);   // "captured / copied" blink
            else if (hover == "expand") using (var hb = new SolidBrush(Color.FromArgb(60, 255, 255, 255))) g.FillRectangle(hb, r);
            DrawGlyph(g, app.S.RightSide ? GLeft : GRight, r, Color.White);
            return;
        }

        var path = Current;

        // ----- header -----
        int d = P(8);
        using (var db = new SolidBrush(app.S.WatchClipboard ? Live : Sub))
            g.FillEllipse(db, counterRect.X, counterRect.Y + (counterRect.Height - d) / 2, d, d);
        var counter = items.Count == 0 ? "0/0" : $"{current + 1}/{items.Count}";
        TextRenderer.DrawText(g, counter, smallFont, new Rectangle(counterRect.X + P(14), counterRect.Y, counterRect.Width - P(14), counterRect.Height), Sub, L);

        if (path == null)
        {
            TextRenderer.DrawText(g, "SnapShelf", boldFont, nameRect, Color.White, L);
            TextRenderer.DrawText(g, "No captures yet", smallFont, infoRect, Sub, L);
        }
        else
        {
            TextRenderer.DrawText(g, Path.GetFileName(path), boldFont, nameRect, Color.White, L);
            var inf = Thumbs.Info(path);
            var info = inf is { } x ? $"{x.Dim.Width}×{x.Dim.Height} · {FormatBytes(x.Bytes)}" : "";
            TextRenderer.DrawText(g, info, smallFont, infoRect, Sub, L);
        }
        using (var gp = Gfx.Round(badgeRect, P(5)))
        using (var bb = new SolidBrush(Btn))
            g.FillPath(bb, gp);
        TextRenderer.DrawText(g, "PNG", smallFont, badgeRect, Color.FromArgb(205, 205, 215), C);

        // ----- thumbnail strip -----
        foreach (var (idx, r) in thumbs)
        {
            var p = items[idx];
            using var gp = Gfx.Round(r, P(6));
            using (var tb = new SolidBrush(Tile)) g.FillPath(tb, gp);
            var t = Thumbs.Get(p, P(160), P(120));
            if (t != null)
            {
                g.SetClip(gp);
                DrawCover(g, t, r);
                g.ResetClip();
            }
            bool cur = idx == current, sel = selected.Contains(p), hov = hover == "t:" + idx;
            Color bc = sel ? Accent : cur ? Color.White : Color.FromArgb(hov ? 130 : 35, 255, 255, 255);
            using (var pen = new Pen(bc, sel || cur ? P(2) : P(1))) g.DrawPath(pen, gp);
            if (!cur && !sel && !hov)
                using (var dim = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillPath(dim, gp);
            if (sel)
            {
                int cd = P(14);
                var cr = new Rectangle(r.Right - cd - P(3), r.Y + P(3), cd, cd);
                using (var cb = new SolidBrush(Accent)) g.FillEllipse(cb, cr);
                using var f = new Font(Gfx.IconFont, 8 * Sc, GraphicsUnit.Pixel);
                DrawGlyph(g, GCheck, cr, Color.White, f);
            }
        }

        // ----- preview -----
        using (var gp = Gfx.Round(previewRect, P(8)))
        {
            using (var wb = new SolidBrush(Well)) g.FillPath(wb, gp);
            if (path == null)
            {
                var key = HotkeyMap.Get(app.S, HotkeyMap.ById(1));
                TextRenderer.DrawText(g, key.Length > 0 ? $"No captures yet\n{key} to capture" : "No captures yet", textFont, previewRect, Sub,
                    C | TextFormatFlags.WordBreak);
            }
            else
            {
                g.SetClip(gp);
                var img = Thumbs.Get(path, previewRect.Width, previewRect.Height);
                if (img != null) g.DrawImage(img, Gfx.Center(img.Size, previewRect));
                else TextRenderer.DrawText(g, "Missing file", smallFont, previewRect, Color.Gray, C);

                if (flashPath == path)
                {
                    using (var fb = new SolidBrush(Color.FromArgb(200, flashColor))) g.FillRectangle(fb, previewRect);
                    TextRenderer.DrawText(g, flashText, boldFont, previewRect, Color.White, C);
                }
                else if (hover is "preview" or "edit")
                {
                    var er = EditRect();
                    using (var eb = new SolidBrush(hover == "edit" ? Red : Color.FromArgb(205, 20, 20, 24))) g.FillEllipse(eb, er);
                    using var ef = new Font(Gfx.IconFont, 12 * Sc, GraphicsUnit.Pixel);
                    DrawGlyph(g, GEdit, er, Color.White, ef);
                }
                g.ResetClip();
                if (selected.Contains(path))
                    using (var pen = new Pen(Accent, P(2))) g.DrawPath(pen, gp);
            }
        }

        // ----- buttons -----
        foreach (var (id, r) in buttons)
        {
            bool hov = hover == id;
            switch (id)
            {
                case "history":
                    if (hov) using (var gp = Gfx.Round(r, P(5))) using (var hb = new SolidBrush(BtnHover)) g.FillPath(hb, gp);
                    DrawGlyph(g, GHistory, r, Color.FromArgb(220, 220, 228));
                    break;
                case "hide":
                    FillButton(g, r, hov ? BtnHover : Btn);
                    TextRenderer.DrawText(g, (app.S.RightSide ? "Hide ›" : "‹ Hide"), textFont, r, Color.White, C);
                    break;
                case "copy":
                {
                    bool en = path != null;
                    FillButton(g, r, !en ? Color.FromArgb(80, 80, 88) : hov ? Color.FromArgb(226, 226, 232) : Color.White);
                    var label = selected.Count > 0 ? $"Copy {selected.Count} File{(selected.Count > 1 ? "s" : "")}" : "Copy Image";
                    TextRenderer.DrawText(g, label, boldFont, r, en ? Color.FromArgb(22, 22, 26) : Color.FromArgb(150, 150, 158), C);
                    break;
                }
                case "up":
                case "down":
                {
                    bool en = id == "up" ? current > 0 : current < items.Count - 1;
                    FillButton(g, r, hov && en ? BtnHover : Btn);
                    DrawGlyph(g, id == "up" ? GUp : GDown, r, en ? Color.White : Color.FromArgb(90, 255, 255, 255));
                    break;
                }
            }
        }
    }

    void FillButton(Graphics g, Rectangle r, Color c)
    {
        using var gp = Gfx.Round(r, P(8));
        using var b = new SolidBrush(c);
        g.FillPath(b, gp);
    }

    static void DrawCover(Graphics g, Image img, Rectangle r)
    {
        // fill r completely, cropping the image's overflow (centred)
        float ia = (float)img.Width / img.Height, ra = (float)r.Width / r.Height;
        RectangleF src = ia > ra
            ? new RectangleF((img.Width - img.Height * ra) / 2, 0, img.Height * ra, img.Height)
            : new RectangleF(0, (img.Height - img.Width / ra) / 2, img.Width, img.Width / ra);
        g.DrawImage(img, r, src, GraphicsUnit.Pixel);
    }

    static string FormatBytes(long b) =>
        b < 1024 * 1024 ? $"{Math.Max(1, b / 1024)} KB" : (b / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    void DrawGlyph(Graphics g, string glyph, Rectangle r, Color c, Font f = null)
    {
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var br = new SolidBrush(c);
        g.DrawString(glyph, f ?? iconFont, br, r, sf);
    }

    Rectangle EditRect() => new(previewRect.X + P(6), previewRect.Y + P(6), P(24), P(24));

    // ---------- mouse ----------

    string HitTest(Point p)
    {
        foreach (var (id, r) in buttons) if (r.Contains(p)) return id;
        if (collapsed) return "move";
        foreach (var (idx, r) in thumbs) if (r.Contains(p)) return "t:" + idx;
        if (items.Count > 0 && previewRect.Contains(p)) return EditRect().Contains(p) ? "edit" : "preview";
        return "move";
    }

    static int ThumbIndex(string hit) => hit != null && hit.StartsWith("t:") ? int.Parse(hit[2..], CultureInfo.InvariantCulture) : -1;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        peekTimer.Stop();   // the mouse took over: normal 10 s auto-hide from here
        KickIdle();
        var ds = SystemInformation.DragSize;
        bool beyond = Math.Abs(e.X - downPt.X) > ds.Width || Math.Abs(e.Y - downPt.Y) > ds.Height;

        if (e.Button == MouseButtons.Left && pressMove)
        {
            if (!moving && beyond) { moving = true; Invalidate(); }
            if (moving) MoveTo(Cursor.Position);
            return;
        }
        if (e.Button == MouseButtons.Left && beyond && (down is "preview" or "edit" || ThumbIndex(down) >= 0))
        {
            int ti = ThumbIndex(down);
            var p = ti >= 0 && ti < items.Count ? items[ti] : Current;
            down = null;
            if (p == null) return;
            var files = selected.Contains(p) ? items.Where(selected.Contains).ToList() : new List<string> { p };
            busy = true;
            try { DoDragDrop(Clip.FileData(files), DragDropEffects.Copy); }
            finally { busy = false; KickIdle(); }
            return;
        }

        var h = HitTest(e.Location);
        Cursor = h == "move" && !collapsed ? Cursors.SizeAll
               : h is "preview" or "edit" || ThumbIndex(h) >= 0 ? Cursors.Hand
               : Cursors.Default;
        if (h != hover)
        {
            hover = h;   // no hover tooltips (kept the shelf clean)
            HideBig();
            if (h == "preview") bigTimer.Start();
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        KickIdle();   // 10 s from when the mouse left
        hover = null;
        HideBig();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        HideBig();
        var h = HitTest(e.Location);
        if (e.Button == MouseButtons.Left)
        {
            down = h;
            downPt = e.Location;
            pressMove = collapsed || h == "move";
        }
        else if (e.Button == MouseButtons.Right)
        {
            int ti = ThumbIndex(h);
            var p = ti >= 0 ? items[ti] : h is "preview" or "edit" ? Current : null;
            if (p != null) ItemMenu(p).Show(this, e.Location);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        pressMove = false;
        if (moving) { EndMove(); down = null; return; }
        var h = HitTest(e.Location);
        if (h == down) Activate(h);
        down = null;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        var h = HitTest(e.Location);
        int ti = ThumbIndex(h);
        if (ti >= 0) app.Edit(items[ti]);
        else if (h == "preview" && Current != null) app.Edit(Current);
        else if (h == "move" && !collapsed) ResetPosition();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!collapsed) Step(e.Delta > 0 ? -1 : 1);
    }

    void Step(int by)
    {
        if (items.Count == 0) return;
        int n = Clamp(current + by, 0, items.Count - 1);
        if (n == current) return;
        current = n;
        Relayout();
    }

    void Activate(string h)
    {
        int ti = ThumbIndex(h);
        if (ti >= 0 && ti < items.Count)
        {
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != 0)
            {
                var p = items[ti];
                if (!selected.Remove(p)) selected.Add(p);
            }
            current = ti;
            Relayout();
            return;
        }
        switch (h)
        {
            case "preview": CopyCurrent(); break;
            case "edit": if (Current != null) app.Edit(Current); break;
            case "up": Step(-1); break;
            case "down": Step(1); break;
            case "history": app.ShowHistory(); break;
            case "hide": SetCollapsed(true); break;
            case "expand": SetCollapsed(false); break;
            case "copy":
                if (Current == null) break;
                if (selected.Count == 0) { CopyCurrent(); break; }
                try
                {
                    Clip.CopyFiles(items.Where(selected.Contains));
                    Flash(Current, $"Copied {selected.Count} file{(selected.Count > 1 ? "s" : "")} ✓", Ok);
                }
                catch (Exception ex) { Program.Log(ex); Flash(Current, "Copy failed", Color.Firebrick); }
                break;
        }
    }

    void CopyCurrent()
    {
        var p = Current;
        if (p == null) return;
        try { Clip.CopyImage(p); Flash(p, "Copied ✓", Ok); }
        catch (Exception ex) { Program.Log(ex); Flash(p, "Copy failed", Color.Firebrick); }
    }

    static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }

    ContextMenuStrip ItemMenu(string path)
    {
        var m = new ContextMenuStrip { Font = new Font(Gfx.UiFont, 9.5f) };
        bool inSel = selected.Contains(path) && selected.Count > 1;
        var targets = inSel ? items.Where(selected.Contains).ToList() : new List<string> { path };

        var edit = m.Items.Add("Annotate (box / arrow / text / steps / blur)", null, (_, _) => app.Edit(path));
        edit.Font = new Font(m.Font, FontStyle.Bold);
        if (selected.Count >= 2)
        {
            int n = selected.Count;
            List<string> Picked() { var l = items.Where(selected.Contains).ToList(); selected.Clear(); return l; }
            var c1 = m.Items.Add($"Combine {n} side by side", null, (_, _) => app.Combine(Picked(), true));
            c1.Font = new Font(m.Font, FontStyle.Bold);
            m.Items.Add($"Combine {n} top to bottom", null, (_, _) => app.Combine(Picked(), false));
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Copy image", null, (_, _) => { try { Clip.CopyImage(path); Flash(path, "Copied ✓", Ok); } catch { } });
        m.Items.Add(inSel ? $"Copy as files ({targets.Count} selected)" : "Copy as file", null,
            (_, _) => { try { Clip.CopyFiles(targets); Flash(path, "File copied ✓", Ok); } catch { } });
        m.Items.Add("Copy text (OCR)", null, (_, _) => app.OcrFile(path));
        m.Items.Add("Open", null, (_, _) => Open(path));
        m.Items.Add("Show in folder", null, (_, _) => Process.Start("explorer.exe", $"/select,\"{path}\""));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(selected.Contains(path) ? "Deselect" : "Select (Ctrl+click)", null,
            (_, _) => { if (!selected.Remove(path)) selected.Add(path); Invalidate(); });
        if (selected.Count > 0)
            m.Items.Add("Clear selection", null, (_, _) => { selected.Clear(); Invalidate(); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(inSel ? $"Delete {targets.Count} selected" : "Delete", null, (_, _) => Store.Delete(targets));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Settings…  (auto-delete, options)", null, (_, _) => app.ShowSettings());
        m.Items.Add("Hotkeys…  (change shortcuts)", null, (_, _) => app.ShowHotkeys());
        m.Opened += (_, _) => busy = true;
        m.Closed += (_, _) => { busy = false; KickIdle(); BeginInvoke(m.Dispose); };
        return m;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { flashTimer.Dispose(); peekTimer.Dispose(); bigTimer.Dispose(); big.Dispose(); iconFont?.Dispose(); textFont?.Dispose(); boldFont?.Dispose(); smallFont?.Dispose(); }
        base.Dispose(disposing);
    }
}
