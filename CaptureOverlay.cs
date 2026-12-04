using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace SnapShelf;

/// <summary>Full-screen frozen screenshot; drag to pick a region. Click without dragging = whole monitor.</summary>
sealed class CaptureOverlay : Form
{
    readonly Bitmap shot, dim;
    readonly Rectangle vs;
    readonly Font font;
    readonly Rectangle hintRect;
    const string Hint = "Drag to select  ·  Click = full screen  ·  Esc / right-click = cancel";
    Point start;
    Rectangle sel = Rectangle.Empty;
    bool dragging;
    public Bitmap Result { get; private set; }
    /// <summary>The captured area in screen coordinates (for "capture last region").</summary>
    public Rectangle CapturedArea { get; private set; }

    public CaptureOverlay(Bitmap shot, Rectangle virtualScreen)
    {
        this.shot = shot;
        vs = virtualScreen;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        BackColor = Color.Black;
        Bounds = vs;

        dim = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(dim))
        using (var b = new SolidBrush(Color.FromArgb(105, 0, 0, 0)))
        {
            g.DrawImageUnscaled(shot, 0, 0);
            g.FillRectangle(b, 0, 0, dim.Width, dim.Height);
        }

        float s = DeviceDpi / 96f;
        font = new Font(Gfx.UiFont, 13 * s, GraphicsUnit.Pixel);
        var hs = TextRenderer.MeasureText(Hint, font);
        var mon = Screen.FromPoint(Cursor.Position).Bounds;
        mon.Offset(-vs.X, -vs.Y);
        int pw = hs.Width + (int)(28 * s), ph = hs.Height + (int)(14 * s);
        hintRect = new Rectangle(mon.X + (mon.Width - pw) / 2, mon.Y + (int)(28 * s), pw, ph);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = vs;
        Activate();
        Native.SetForegroundWindow(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        // Spanning monitors with different scaling: never let WinForms resize us.
        if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var c = e.ClipRectangle;
        g.DrawImage(dim, c, c, GraphicsUnit.Pixel);

        if (!sel.IsEmpty)
        {
            var r = Rectangle.Intersect(sel, c);
            if (!r.IsEmpty) g.DrawImage(shot, r, r, GraphicsUnit.Pixel);
            using (var pen = new Pen(Color.FromArgb(59, 130, 246), 1))
                g.DrawRectangle(pen, sel.X, sel.Y, sel.Width - 1, sel.Height - 1);

            var label = $"{sel.Width} × {sel.Height}";
            var ls = TextRenderer.MeasureText(label, font);
            var lr = new Rectangle(sel.X, sel.Y - ls.Height - 8, ls.Width + 12, ls.Height + 4);
            if (lr.Y < 0) lr.Y = sel.Y + 4;
            using (var b = new SolidBrush(Color.FromArgb(220, 20, 20, 24))) g.FillRectangle(b, lr);
            TextRenderer.DrawText(g, label, font, lr, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else if (!dragging)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var gp = Gfx.Round(hintRect, hintRect.Height / 2f))
            using (var b = new SolidBrush(Color.FromArgb(230, 24, 24, 28)))
                g.FillPath(b, gp);
            TextRenderer.DrawText(g, Hint, font, hintRect, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    Rectangle Dirty(Rectangle r)
    {
        if (r.IsEmpty) return r;
        int pad = (int)(48 * DeviceDpi / 96f);
        return new Rectangle(r.X - 4, r.Y - pad, Math.Max(r.Width, pad * 4) + 8, r.Height + pad * 2);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
        if (e.Button != MouseButtons.Left) return;
        dragging = true;
        start = e.Location;
        sel = Rectangle.Empty;
        Invalidate(hintRect);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!dragging) return;
        var old = Dirty(sel);
        var bounds = new Rectangle(Point.Empty, shot.Size);
        sel = Rectangle.Intersect(bounds, Rectangle.FromLTRB(
            Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X) + 1, Math.Max(start.Y, e.Y) + 1));
        var now = Dirty(sel);
        Invalidate(old.IsEmpty ? now : now.IsEmpty ? old : Rectangle.Union(old, now));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !dragging) return;
        dragging = false;
        var bounds = new Rectangle(Point.Empty, shot.Size);
        Rectangle r;
        if (sel.Width >= 4 && sel.Height >= 4) r = sel;
        else
        {
            r = Screen.FromPoint(PointToScreen(e.Location)).Bounds;
            r.Offset(-vs.X, -vs.Y);
            r.Intersect(bounds);
        }
        if (r.IsEmpty) { DialogResult = DialogResult.Cancel; return; }
        Result = shot.Clone(r, PixelFormat.Format24bppRgb);
        CapturedArea = new Rectangle(r.X + vs.X, r.Y + vs.Y, r.Width, r.Height);
        DialogResult = DialogResult.OK;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { dim.Dispose(); font.Dispose(); }
        base.Dispose(disposing);
    }
}
