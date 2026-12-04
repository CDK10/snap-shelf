using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace SnapShelf;

/// <summary>
/// Scrolling capture: a frame stays around the picked area while the user scrolls the page with the mouse wheel.
/// The area is grabbed every 80 ms and stitched into one tall image. Done = Enter / button / the hotkey again.
/// </summary>
sealed class ScrollSession
{
    readonly Rectangle area;
    readonly ScrollStitcher stitcher;
    readonly ScrollFrame frame;
    readonly ScrollToolbar bar;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 80 };
    readonly DateTime started = DateTime.Now;
    int lostTicks, nSame, nMoved, nLost, nError;
    bool ended;

    /// <summary>Raised once: the stitched image, or null when cancelled.</summary>
    public event Action<Bitmap> Ended;

    public ScrollSession(Bitmap first, Rectangle area)
    {
        this.area = area;
        float scale = Native.DpiAt(new Point(area.X + area.Width / 2, area.Y + area.Height / 2)) / 96f;
        stitcher = new ScrollStitcher(first, (int)Math.Round(24 * scale));   // ignore the scrollbar strip when matching
        frame = new ScrollFrame(area);
        bar = new ScrollToolbar(area, scale);
        bar.DoneClicked += () => Finish(true);
        bar.CancelClicked += () => Finish(false);
        timer.Tick += (_, _) => Tick();
    }

    public void Start()
    {
        frame.Show();
        bar.SetStatus(stitcher.Height, false);
        bar.Show();
        timer.Start();
    }

    void Tick()
    {
        if (ended) return;
        Bitmap cur;
        try { cur = Gfx.Grab(area, PixelFormat.Format32bppRgb); }
        catch (Exception ex) { nError++; Program.Log(ex); return; }
        switch (stitcher.Add(cur))
        {
            case ScrollStitcher.Step.Same: nSame++; break;
            case ScrollStitcher.Step.Moved: nMoved++; lostTicks = 0; bar.SetStatus(stitcher.Height, false); break;
            case ScrollStitcher.Step.Lost: nLost++; if (++lostTicks >= 2) bar.SetStatus(stitcher.Height, true); break;
            case ScrollStitcher.Step.Full: nMoved++; Finish(true); break;
        }
    }

    /// <summary>End the session. keep = stitch and return the image; false = throw it away.</summary>
    public void Finish(bool keep)
    {
        if (ended) return;
        ended = true;
        timer.Stop();
        timer.Dispose();
        Bitmap result = null;
        try
        {
            if (keep)
            {
                try { stitcher.Add(Gfx.Grab(area, PixelFormat.Format32bppRgb)); } catch (Exception ex) { Program.Log(ex); }
                result = stitcher.Compose();
            }
        }
        catch (Exception ex) { Program.Log(ex); }
        finally
        {
            WriteLog(keep, result);
            stitcher.Dispose();
            frame.Close();
            bar.Close();
        }
        Ended?.Invoke(result);
    }

    /// <summary>One line per session in scroll.log next to error.log — tells why a capture did not grow.</summary>
    void WriteLog(bool keep, Bitmap result)
    {
        try
        {
            Directory.CreateDirectory(Store.AppDir);
            var line = $"[{started:yyyy-MM-dd HH:mm:ss}] {(keep ? "done" : "cancel")} {(DateTime.Now - started).TotalSeconds:F1}s " +
                       $"area={area.X},{area.Y},{area.Width}x{area.Height} dpi={Native.DpiAt(area.Location)} " +
                       $"same={nSame} moved={nMoved} lost={nLost} err={nError} result={(result == null ? "-" : $"{result.Width}x{result.Height}")}\r\n";
            File.AppendAllText(Path.Combine(Store.AppDir, "scroll.log"), line);
        }
        catch { }
    }
}

/// <summary>Blue border just outside the captured area. Not in screenshots, never takes focus or clicks.</summary>
sealed class ScrollFrame : Form
{
    public ScrollFrame(Rectangle area)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(59, 130, 246);
        const int t = 3;
        var outer = Rectangle.Inflate(area, t, t);
        Bounds = outer;
        var reg = new Region(new Rectangle(0, 0, outer.Width, outer.Height));
        reg.Exclude(new Rectangle(t, t, area.Width, area.Height));
        Region = reg;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/ | 0x20 /*TRANSPARENT: clicks go through*/;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.ExcludeFromCapture(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }   // keep exact pixel bounds
        base.WndProc(ref m);
    }
}

/// <summary>Small pill under (or above) the area: how tall the capture is so far + Done / Cancel.</summary>
sealed class ScrollToolbar : Form
{
    readonly Rectangle area;
    readonly float scale;
    readonly Font font, bold;
    string status = "";
    bool warn;
    Rectangle textRect, doneRect, cancelRect;
    string hover;
    public event Action DoneClicked, CancelClicked;

    const string DoneText = "Done  (Enter)", CancelText = "Cancel  (Esc)";

    public ScrollToolbar(Rectangle area, float scale)
    {
        this.area = area;
        this.scale = scale;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(24, 24, 28);
        font = new Font(Gfx.UiFont, (float)Math.Round(12 * scale), GraphicsUnit.Pixel);
        bold = new Font(Gfx.UiFont, (float)Math.Round(12 * scale), FontStyle.Bold, GraphicsUnit.Pixel);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE: the page keeps focus*/;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.RoundCorners(Handle);
        Native.ExcludeFromCapture(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    int P(float v) => (int)Math.Round(v * scale);

    public void SetStatus(int height, bool tooFast)
    {
        warn = tooFast;
        status = tooFast ? "Scrolled too fast — scroll back up a little"
                         : $"Scroll down with the mouse wheel  ·  {height:N0} px";
        Relayout();
        Invalidate();
    }

    void Relayout()
    {
        // Fixed width (longest message) so the buttons don't jump around.
        int tw = Math.Max(TextRenderer.MeasureText("Scroll down with the mouse wheel  ·  30,000 px", font).Width,
                          TextRenderer.MeasureText("Scrolled too fast — scroll back up a little", font).Width);
        int dw = TextRenderer.MeasureText(DoneText, bold).Width + P(24);
        int cw = TextRenderer.MeasureText(CancelText, font).Width + P(24);
        int hgt = P(36), pad = P(6);
        textRect = new Rectangle(P(14), 0, tw, hgt);
        doneRect = new Rectangle(textRect.Right + P(10), pad, dw, hgt - pad * 2);
        cancelRect = new Rectangle(doneRect.Right + P(6), pad, cw, hgt - pad * 2);
        var size = new Size(cancelRect.Right + pad, hgt);

        // Below the area if there is room, else above it, else inside its bottom edge (we are not in the capture).
        var wa = Screen.FromRectangle(area).WorkingArea;
        int gap = P(8);
        int y = area.Bottom + gap + size.Height <= wa.Bottom ? area.Bottom + gap
              : area.Top - gap - size.Height >= wa.Top ? area.Top - gap - size.Height
              : area.Bottom - gap - size.Height;
        int x = Math.Clamp(area.X, wa.Left, Math.Max(wa.Left, wa.Right - size.Width));
        Bounds = new Rectangle(x, y, size.Width, size.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        TextRenderer.DrawText(g, status, font, textRect, warn ? Color.FromArgb(251, 191, 36) : Color.White,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        Button(g, doneRect, DoneText, bold, Color.FromArgb(hover == "done" ? 255 : 230, 59, 130, 246), Color.White);
        Button(g, cancelRect, CancelText, font, Color.FromArgb(hover == "cancel" ? 90 : 55, 255, 255, 255), Color.White);
    }

    void Button(Graphics g, Rectangle r, string text, Font f, Color bg, Color fg)
    {
        using (var gp = Gfx.Round(r, P(5)))
        using (var b = new SolidBrush(bg))
            g.FillPath(b, gp);
        TextRenderer.DrawText(g, text, f, r, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    string Hit(Point p) => doneRect.Contains(p) ? "done" : cancelRect.Contains(p) ? "cancel" : null;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var h = Hit(e.Location);
        Cursor = h != null ? Cursors.Hand : Cursors.Default;
        if (h != hover) { hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hover = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var h = Hit(e.Location);
        if (h == "done") BeginInvoke(DoneClicked);
        else if (h == "cancel") BeginInvoke(CancelClicked);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { font.Dispose(); bold.Dispose(); }
        base.Dispose(disposing);
    }
}
