namespace SnapShelf;

/// <summary>Large, readable picture shown beside the shelf while the mouse rests on its preview.</summary>
sealed class PreviewPopup : Form
{
    Bitmap image;
    int request;   // the newest Popup() / Dismiss() wins; slower loads for older ones are thrown away

    public PreviewPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(17, 17, 20);
    }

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

    protected override void WndProc(ref Message m)
    {
        // Bounds are already in the target monitor's pixels: never let WinForms resize us.
        if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    /// <summary>Show a capture at its on-screen size (or as large as fits) on the roomier side of the shelf.</summary>
    /// <param name="smallest">do nothing if the result would be no bigger than this (the shelf's own preview)</param>
    public void Popup(string path, Rectangle shelf, Size smallest)
    {
        int id = ++request;
        if (Thumbs.Info(path) is not { } info) { Dismiss(); return; }

        const int gap = 8, frame = 1;
        var wa = Screen.FromRectangle(shelf).WorkingArea;
        int roomLeft = shelf.Left - wa.Left, roomRight = wa.Right - shelf.Right;
        bool left = roomLeft >= roomRight;
        int maxW = Math.Max(roomLeft, roomRight) - gap * 2 - frame * 2, maxH = wa.Height - gap * 2 - frame * 2;
        int w = Math.Min(maxW, info.Dim.Width / info.Scale), h = Math.Min(maxH, info.Dim.Height / info.Scale);
        if (w < 1 || h < 1) { Dismiss(); return; }

        Task.Run(() =>
        {
            Bitmap b;
            try { b = Thumbs.Make(path, w, h, false); } catch { b = null; }   // deleted meanwhile
            try
            {
                BeginInvoke(() =>
                {
                    if (id != request || IsDisposed) { b?.Dispose(); return; }
                    if (b == null || (b.Width <= smallest.Width && b.Height <= smallest.Height)) { b?.Dispose(); Dismiss(); return; }
                    image?.Dispose();
                    image = b;
                    int fw = b.Width + frame * 2, fh = b.Height + frame * 2;
                    int x = left ? shelf.Left - gap - fw : shelf.Right + gap;
                    int y = Math.Max(wa.Top + gap, Math.Min(shelf.Top + (shelf.Height - fh) / 2, wa.Bottom - gap - fh));
                    var r = new Rectangle(x, y, fw, fh);
                    Bounds = r;
                    if (!Visible) Show();
                    Bounds = r;   // again: crossing to a monitor with other scaling can change it
                    Native.KeepOnTop(Handle);
                    Invalidate();
                });
            }
            catch (InvalidOperationException) { b?.Dispose(); }   // closed while loading
        });
    }

    public void Dismiss()
    {
        request++;
        if (Visible) Hide();
        image?.Dispose();
        image = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (image == null) return;
        e.Graphics.DrawImage(image, new Rectangle(1, 1, image.Width, image.Height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
        using var pen = new Pen(Color.FromArgb(110, 110, 120));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { image?.Dispose(); image = null; }
        base.Dispose(disposing);
    }
}
