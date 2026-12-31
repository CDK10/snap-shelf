using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SnapShelf;

enum Tool { Rect, Arrow, Text, Step, Blur, Hand }

/// <summary>Open hand / closed fist cursors for moving the image around (Windows has no built-in "grab" cursor).</summary>
static class HandCursors
{
    static Cursor open, grab;
    public static Cursor Open => open ??= Make("✋");   // ✋
    public static Cursor Grab => grab ??= Make("✊");   // ✊

    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);
    [DllImport("user32.dll")] static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

    /// <summary>White glyph with a dark outline, hot spot in the middle; SizeAll if anything fails.</summary>
    static Cursor Make(string glyph)
    {
        try
        {
            int n = Math.Max(32, (int)Math.Round(32 * Native.DpiAt(Cursor.Position) / 96f));
            using var bmp = new Bitmap(n, n, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            using (var ff = new FontFamily("Segoe UI Symbol"))
            using (var path = new GraphicsPath())
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var pen = new Pen(Color.FromArgb(30, 30, 34), n / 14f) { LineJoin = LineJoin.Round })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                path.AddString(glyph, ff, 0, n * 0.72f, new RectangleF(0, 0, n, n), sf);
                g.DrawPath(pen, path);
                g.FillPath(Brushes.White, path);
            }
            var hIcon = bmp.GetHicon();
            GetIconInfo(hIcon, out var info);
            info.fIcon = false;
            info.xHotspot = n / 2;
            info.yHotspot = n / 2;
            var hCur = CreateIconIndirect(ref info);
            DeleteObject(info.hbmMask);
            DeleteObject(info.hbmColor);
            DestroyIcon(hIcon);
            return hCur != IntPtr.Zero ? new Cursor(hCur) : Cursors.SizeAll;
        }
        catch { return Cursors.SizeAll; }
    }

    /// <summary>Toolbar icon: the same hand, dark.</summary>
    public static Bitmap Icon(int size)
    {
        var b = new Bitmap(size, size);
        using var g = Graphics.FromImage(b);
        using var ff = new FontFamily("Segoe UI Symbol");
        using var path = new GraphicsPath();
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.SmoothingMode = SmoothingMode.AntiAlias;
        path.AddString("✋", ff, 0, size * 0.85f, new RectangleF(0, 0, size, size), sf);
        using var br = new SolidBrush(Color.FromArgb(50, 50, 55));
        g.FillPath(br, path);
        return b;
    }
}

/// <summary>A mark drawn on the capture, in image pixel coordinates.</summary>
abstract class Shape
{
    public static readonly Color Red = Color.FromArgb(229, 57, 53);
    public float Width;                       // line width / text size / step radius, in image px
    public virtual bool IsEmpty => false;
    /// <param name="target">bitmap being drawn on (null while previewing a drag)</param>
    public abstract void Draw(Graphics g, Bitmap target);

    protected static RectangleF Norm(PointF a, PointF b) =>
        RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
}

/// <summary>Marks you can select, drag, recolour and resize (text, step numbers).</summary>
abstract class Movable : Shape
{
    public PointF P;
    public Color Color = Red;
    public abstract RectangleF Bounds { get; }
    /// <summary>Draw at screen scale (while dragging, on top of the cached view).</summary>
    public abstract void DrawScreen(Graphics g, Point org, float scale);
}

sealed class RectShape : Shape
{
    public PointF A, B;
    public override bool IsEmpty => Norm(A, B).Width < 3 || Norm(A, B).Height < 3;
    public override void Draw(Graphics g, Bitmap target)
    {
        var r = Norm(A, B);
        using var p = new Pen(Red, Width) { LineJoin = LineJoin.Round };
        g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
    }
}

sealed class ArrowShape : Shape
{
    public PointF A, B;
    float Len => (float)Math.Sqrt((B.X - A.X) * (B.X - A.X) + (B.Y - A.Y) * (B.Y - A.Y));
    public override bool IsEmpty => Len < 6;
    public override void Draw(Graphics g, Bitmap target)
    {
        float len = Len;
        if (len < 1) return;
        float dx = (B.X - A.X) / len, dy = (B.Y - A.Y) / len;
        float head = Math.Min(len * 0.6f, Math.Max(Width * 4.5f, 12));
        float half = head * 0.5f;
        var bx = B.X - dx * head; var by = B.Y - dy * head;
        using (var p = new Pen(Red, Width) { StartCap = LineCap.Round, EndCap = LineCap.Flat })
            g.DrawLine(p, A.X, A.Y, B.X - dx * head * 0.8f, B.Y - dy * head * 0.8f);
        using var br = new SolidBrush(Red);
        g.FillPolygon(br, new[] { B, new PointF(bx - dy * half, by + dx * half), new PointF(bx + dy * half, by - dx * half) });
    }
}

/// <summary>Plain text (no outline). P = top-left, Width = font size.</summary>
sealed class TextShape : Movable
{
    public string Text;
    const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    public static Font MakeFont(float px) => new(Gfx.UiFont, Math.Max(1, px), FontStyle.Bold, GraphicsUnit.Pixel);

    public override RectangleF Bounds
    {
        get
        {
            using var f = MakeFont(Width);
            return new RectangleF(P, TextRenderer.MeasureText(Text, f, Size.Empty, Flags));
        }
    }

    // GDI (TextRenderer) shapes Thai correctly; drawn only without a transform.
    public override void Draw(Graphics g, Bitmap target)
    {
        using var f = MakeFont(Width);
        TextRenderer.DrawText(g, Text, f, Point.Round(P), Color, Flags);
    }

    public override void DrawScreen(Graphics g, Point org, float scale)
    {
        using var f = MakeFont(Width * scale);
        TextRenderer.DrawText(g, Text, f, new Point(org.X + (int)Math.Round(P.X * scale), org.Y + (int)Math.Round(P.Y * scale)), Color, Flags);
    }
}

/// <summary>Numbered step marker ①②③. P = centre, Width = radius. Number is assigned by order.</summary>
sealed class StepShape : Movable
{
    public int Number = 1;
    public override RectangleF Bounds => new(P.X - Width, P.Y - Width, Width * 2, Width * 2);
    public override void Draw(Graphics g, Bitmap target) => Paint(g, Bounds, Width);

    public override void DrawScreen(Graphics g, Point org, float scale)
    {
        var b = Bounds;
        Paint(g, new RectangleF(org.X + b.X * scale, org.Y + b.Y * scale, b.Width * scale, b.Height * scale), Width * scale);
    }

    void Paint(Graphics g, RectangleF r, float radius)
    {
        var sm = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var br = new SolidBrush(Color)) g.FillEllipse(br, r);
        using (var pen = new Pen(Color.White, Math.Max(1.5f, radius * 0.13f))) g.DrawEllipse(pen, r);
        g.SmoothingMode = sm;
        var txt = Number.ToString(CultureInfo.InvariantCulture);
        using var f = new Font(Gfx.UiFont, Math.Max(1, radius * (txt.Length > 1 ? 0.95f : 1.15f)), FontStyle.Bold, GraphicsUnit.Pixel);
        var fg = Color.GetBrightness() > 0.6f ? Color.FromArgb(20, 20, 20) : Color.White;
        TextRenderer.DrawText(g, txt, f, Rectangle.Round(r), fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }
}

sealed class BlurShape : Shape
{
    public PointF A, B;
    public int Block;
    public override bool IsEmpty => Norm(A, B).Width < 3 || Norm(A, B).Height < 3;
    public override void Draw(Graphics g, Bitmap target)
    {
        var rf = Norm(A, B);
        if (target == null)
        {
            using var p = new Pen(Color.White, Width / 2) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(p, rf.X, rf.Y, rf.Width, rf.Height);
            return;
        }
        var r = Rectangle.Round(rf);
        r.Intersect(new Rectangle(0, 0, target.Width, target.Height));
        if (r.Width < 2 || r.Height < 2) return;
        g.Flush(FlushIntention.Sync);
        using var part = target.Clone(r, PixelFormat.Format24bppRgb);
        using var small = new Bitmap(Math.Max(1, r.Width / Block), Math.Max(1, r.Height / Block), PixelFormat.Format24bppRgb);
        using (var sg = Graphics.FromImage(small))
        {
            sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
            sg.DrawImage(part, 0, 0, small.Width, small.Height);
        }
        var (im, pm) = (g.InterpolationMode, g.PixelOffsetMode);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(small, r);
        (g.InterpolationMode, g.PixelOffsetMode) = (im, pm);
    }
}

/// <summary>Mark up a capture: red boxes / arrows, text, numbered steps, blur. Auto-saves.</summary>
sealed class EditorForm : Form
{
    const float LinePx = 4, BlurPx = 10;   // as seen on screen
    static readonly Color[] Colors =
    {
        Shape.Red, Color.FromArgb(253, 216, 53), Color.FromArgb(67, 160, 71),
        Color.FromArgb(30, 136, 229), Color.FromArgb(20, 20, 20), Color.White,
    };
    static readonly string[] ColorNames = { "Red", "Yellow", "Green", "Blue", "Black", "White" };
    static Color lastColor = Shape.Red;    // for new text / steps
    static float lastTextPx = 24;          // new text size as seen on screen
    static float lastStepR = 14;           // new step radius as seen on screen

    readonly Action<string> onSaved;
    readonly Bitmap baseImg;
    readonly int imgScale;     // 2 = a capture saved at 2× (Upscale), 1 = any other image
    Bitmap composite, view;    // view = composite scaled down (only when zoomed out; ≥ 100 % is drawn straight from composite)
    float scale = 1;           // screen px per image px right now
    float fitScale = 1;        // scale that fits the window (≤ 1, ≤ ½ for a 2× image); sizes of new boxes / text follow this, not the zoom
    float? zoom;               // null = fit to window
    int viewW, viewH;
    Point org;                 // where the image's top-left is on the canvas (moves when panning)
    bool panning, spaceDown;
    Point panFrom, panOrg;
    ToolStripButton zoomLabel;
    static readonly float[] ZoomSteps = { 0.1f, 0.25f, 0.33f, 0.5f, 0.67f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f, 6f, 8f, 12f, 16f };
    readonly List<Shape> shapes = new();
    readonly Stack<(Action Do, Action Undo)> undoStack = new(), redoStack = new();
    Shape live;
    bool dirty;
    Tool tool;
    readonly Canvas canvas = new();

    // selection / dragging / text editing
    Movable sel;              // selected text or step (dashed box; colour / size buttons apply to it)
    Movable dragItem;         // item under the mouse button
    Shape hidden;             // left out of the composite while dragged / re-edited
    PointF dragFrom, dragOrigin;
    bool dragging;
    TextBox textBox;
    PointF textAt;
    TextShape editing;        // existing text being re-edited (null = new text)

    readonly Dictionary<Tool, ToolStripButton> toolBtns = new();
    readonly List<(Color C, ToolStripButton B)> colorBtns = new();
    readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly System.Windows.Forms.Timer statusReset = new() { Interval = 2500 };
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 400 };
    string savedPath;   // the auto-saved copy (null until the first change)
    const string Hint = "Ctrl+wheel zoom  ·  Hand (H) / Space+drag to move around  ·  pick Box / Arrow / Text… to draw  ·  auto-saves  ·  Ctrl+Z undo  ·  Ctrl+C copy  ·  Esc done";

    public EditorForm(string path, Action<string> onSaved)
    {
        this.onSaved = onSaved;
        using (var src = Image.FromStream(new MemoryStream(File.ReadAllBytes(path))))
        {
            imgScale = Upscale.ScaleOf(src);
            baseImg = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(baseImg);
            g.Clear(Color.White);
            g.DrawImage(src, 0, 0, src.Width, src.Height);
        }

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SnapShelf — Annotate";
        Icon = Icons.App;
        Font = new Font(Gfx.UiFont, 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(980, 420);
        KeyPreview = true;

        canvas.Dock = DockStyle.Fill;
        canvas.BackColor = Color.FromArgb(38, 38, 42);
        canvas.Cursor = Cursors.Cross;
        canvas.Paint += PaintCanvas;
        canvas.Resize += (_, _) => RebuildView();
        canvas.MouseDown += CanvasDown;
        canvas.MouseMove += CanvasMove;
        canvas.MouseUp += CanvasUp;
        canvas.MouseDoubleClick += CanvasDoubleClick;
        canvas.MouseWheel += CanvasWheel;

        float s = DeviceDpi / 96f;
        int icon = (int)(18 * s);
        var ts = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            Padding = new Padding(6, 4, 6, 4),
            ImageScalingSize = new Size(icon, icon),
            RenderMode = ToolStripRenderMode.System,
        };
        AddTool(ts, Tool.Rect, "Box (R)", GlyphIcon("", icon, Shape.Red));
        AddTool(ts, Tool.Arrow, "Arrow (A)", GlyphIcon("", icon, Shape.Red));
        AddTool(ts, Tool.Text, "Text (T)", GlyphIcon("", icon, Color.Black));
        AddTool(ts, Tool.Step, "Step (N)", StepIcon(icon));
        AddTool(ts, Tool.Blur, "Blur (B)", BlurIcon(icon));
        AddTool(ts, Tool.Hand, "Hand (H)", HandCursors.Icon(icon));
        toolBtns[Tool.Hand].ToolTipText = "Hand (H) — drag the image to move it around (zoom in first). Also: hold Space, or drag with the middle button";
        ts.Items.Add(new ToolStripSeparator());

        // colour + size (apply to the selected text / number, and to new ones)
        for (int i = 0; i < Colors.Length; i++)
        {
            var c = Colors[i];
            var b = new ToolStripButton(ColorIcon(c, icon))
            {
                DisplayStyle = ToolStripItemDisplayStyle.Image,
                ToolTipText = "Text / number colour: " + ColorNames[i],
                Padding = new Padding(1),
            };
            b.Click += (_, _) => SetColor(c);
            colorBtns.Add((c, b));
            ts.Items.Add(b);
        }
        ts.Items.Add(TextBtn("A−", "Smaller  ( [ )", () => ResizeSel(0.8f)));
        ts.Items.Add(TextBtn("A+", "Bigger  ( ] )", () => ResizeSel(1.25f)));
        ts.Items.Add(new ToolStripSeparator());
        ts.Items.Add(Btn("Undo", "", icon, Undo, "Ctrl+Z"));
        ts.Items.Add(Btn("Redo", "", icon, Redo, "Ctrl+Y"));

        var done = Btn("Done (Ctrl+S)", "", icon, Done, null);
        done.Alignment = ToolStripItemAlignment.Right;
        done.Font = new Font(Font, FontStyle.Bold);
        var copy = Btn("Copy (Ctrl+C)", "", icon, CopyOut, null);
        copy.Alignment = ToolStripItemAlignment.Right;
        ts.Items.Add(done);
        ts.Items.Add(copy);

        // bottom bar: hint text (stretches) … [−] [Fit 61%] [+] at the right, always visible however narrow the window
        var ss = new StatusStrip();
        ss.Items.Add(status);
        var zOut = TextBtn("−", "Zoom out  (Ctrl + wheel down, Ctrl+−)", () => ZoomStep(-1, null));
        zoomLabel = TextBtn("Fit", "Click: switch between fit-to-window and 100 %  (Ctrl+0 fit, Ctrl+1 = 100 %)", ToggleFit);
        zoomLabel.AutoSize = false;
        zoomLabel.Width = (int)(70 * s);
        var zIn = TextBtn("+", "Zoom in  (Ctrl + wheel up, Ctrl+=)", () => ZoomStep(+1, null));
        foreach (var b in new[] { zOut, zoomLabel, zIn }) b.Margin = new Padding(0, 1, 0, 1);
        ss.Items.AddRange(new ToolStripItem[] { zOut, zoomLabel, zIn });
        status.Text = Hint;
        statusReset.Tick += (_, _) => { statusReset.Stop(); status.Text = Hint; };
        saveTimer.Tick += (_, _) => SaveNow();

        Controls.Add(canvas);
        Controls.Add(ts);
        Controls.Add(ss);

        // Window fits the image (up to 85% of the screen).
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        int chrome = ts.PreferredSize.Height + ss.PreferredSize.Height + (int)(70 * s);
        int minW = (int)(980 * s), minH = (int)(460 * s);
        ClientSize = new Size(
            Math.Clamp(baseImg.Width + (int)(40 * s), minW, Math.Max(minW, (int)(wa.Width * 0.85))),
            Math.Clamp(baseImg.Height + chrome, minH, Math.Max(minH, (int)(wa.Height * 0.85))));

        ResumeLayout(false);
        PerformLayout();
        SetTool(Tool.Hand);   // opens for looking: drag to move; pick Box / Arrow / … to draw
        statusReset.Stop();
        status.Text = Hint;
        UpdateColorButtons();
        RebuildComposite();
    }

    // ---------- toolbar ----------

    void AddTool(ToolStrip ts, Tool t, string text, Image img)
    {
        var b = new ToolStripButton(text, img) { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText, Padding = new Padding(4, 2, 4, 2) };
        b.Click += (_, _) => SetTool(t);
        toolBtns[t] = b;
        ts.Items.Add(b);
    }

    static ToolStripButton Btn(string text, string glyph, int size, Action a, string key)
    {
        var b = new ToolStripButton(text, GlyphIcon(glyph, size, Color.FromArgb(50, 50, 55)))
        {
            DisplayStyle = key == null ? ToolStripItemDisplayStyle.ImageAndText : ToolStripItemDisplayStyle.Image,
            ToolTipText = key == null ? text : $"{text} ({key})",
            Padding = new Padding(4, 2, 4, 2),
        };
        b.Click += (_, _) => a();
        return b;
    }

    ToolStripButton TextBtn(string text, string tip, Action a)
    {
        var b = new ToolStripButton(text)
        {
            DisplayStyle = ToolStripItemDisplayStyle.Text,
            ToolTipText = tip,
            Font = new Font(Font, FontStyle.Bold),
            Padding = new Padding(4, 2, 4, 2),
        };
        b.Click += (_, _) => a();
        return b;
    }

    static Bitmap GlyphIcon(string glyph, int size, Color c)
    {
        var b = new Bitmap(size, size);
        using var g = Graphics.FromImage(b);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var f = new Font(Gfx.IconFont, size * 0.8f, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var br = new SolidBrush(c);
        g.DrawString(glyph, f, br, new RectangleF(0, 0, size, size), sf);
        return b;
    }

    static Bitmap StepIcon(int size)
    {
        var b = new Bitmap(size, size);
        using var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (var br = new SolidBrush(Shape.Red)) g.FillEllipse(br, 1, 1, size - 2, size - 2);
        using var f = new Font(Gfx.UiFont, size * 0.6f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("1", f, Brushes.White, new RectangleF(0, 1, size, size), sf);
        return b;
    }

    static Bitmap ColorIcon(Color c, int size)
    {
        var b = new Bitmap(size, size);
        using var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var br = new SolidBrush(c)) g.FillEllipse(br, 2, 2, size - 5, size - 5);
        using (var p = new Pen(Color.FromArgb(120, 0, 0, 0))) g.DrawEllipse(p, 2, 2, size - 5, size - 5);
        return b;
    }

    static Bitmap BlurIcon(int size)
    {
        var b = new Bitmap(size, size);
        using var g = Graphics.FromImage(b);
        int n = 3, cell = size / n, off = (size - cell * n) / 2;
        var cols = new[] { Color.FromArgb(120, 120, 130), Color.FromArgb(190, 190, 200), Color.FromArgb(80, 80, 90) };
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                using (var br = new SolidBrush(cols[(i + j * 2) % 3]))
                    g.FillRectangle(br, off + i * cell, off + j * cell, cell, cell);
        return b;
    }

    void SetTool(Tool t)
    {
        CommitText();
        tool = t;
        foreach (var (k, b) in toolBtns) b.Checked = k == t;
        canvas.Cursor = ToolCursor;
        if (t == Tool.Hand) Notice(CanPan ? "Drag the image to move it around  ·  Ctrl+wheel zoom" : "Zoom in first (Ctrl+wheel or +), then drag the image to move it around");
        if (t == Tool.Step) Notice("Click to drop the next number  ·  drag a number to move it  ·  Del removes it (the rest renumber)");
    }

    void UpdateColorButtons()
    {
        var c = sel?.Color ?? lastColor;
        foreach (var (col, b) in colorBtns) b.Checked = col.ToArgb() == c.ToArgb();
    }

    void Notice(string text)
    {
        status.Text = text;
        statusReset.Stop();
        statusReset.Start();
    }

    void SelectItem(Movable m)
    {
        sel = m;
        UpdateColorButtons();
        canvas.Invalidate();
    }

    // ---------- colour / size ----------

    void SetColor(Color c)
    {
        lastColor = c;
        if (textBox != null) { textBox.ForeColor = c; textBox.BackColor = BoxBack(c); }
        if (sel != null && sel.Color.ToArgb() != c.ToArgb())
        {
            var s = sel; var old = s.Color;
            Exec(() => s.Color = c, () => s.Color = old);
        }
        UpdateColorButtons();
        if (sel == null && textBox == null && tool != Tool.Text && tool != Tool.Step) SetTool(Tool.Text);
    }

    void ResizeSel(float f)
    {
        if (textBox != null)
        {
            // textBox font is in screen px at the current zoom; lastTextPx is at the fit size
            float k = scale / fitScale;
            float px = Math.Clamp(textBox.Font.Size * f, 10 * k, 120 * k);
            lastTextPx = px / k;
            var old = textBox.Font; textBox.Font = TextShape.MakeFont(px); old.Dispose(); FitTextBox();
            return;
        }
        if (sel != null)
        {
            var s = sel; float old = s.Width, nw = Math.Clamp(old * f, 4, 2000);
            Exec(() => s.Width = nw, () => s.Width = old);
            if (s is TextShape) lastTextPx = nw * fitScale; else lastStepR = nw * fitScale;
            return;
        }
        if (tool == Tool.Step) { lastStepR = Math.Clamp(lastStepR * f, 8, 60); Notice($"Number size {Math.Round(lastStepR * 2)} px"); }
        else { lastTextPx = Math.Clamp(lastTextPx * f, 10, 120); Notice($"Text size {Math.Round(lastTextPx)} px"); }
    }

    static Color BoxBack(Color c) =>
        c.GetBrightness() > 0.6f ? Color.FromArgb(40, 40, 44) : Color.FromArgb(250, 250, 250);

    // ---------- undo / redo ----------

    void Exec(Action doIt, Action undoIt)
    {
        doIt();
        undoStack.Push((doIt, undoIt));
        redoStack.Clear();
        AfterChange();
    }

    void Undo()
    {
        CommitText();
        if (undoStack.Count == 0) return;
        var a = undoStack.Pop();
        a.Undo();
        redoStack.Push(a);
        AfterChange();
    }

    void Redo()
    {
        if (redoStack.Count == 0) return;
        var a = redoStack.Pop();
        a.Do();
        undoStack.Push(a);
        AfterChange();
    }

    void AfterChange()
    {
        if (sel != null && !shapes.Contains(sel)) sel = null;
        UpdateColorButtons();
        RebuildComposite();
        Changed();
    }

    void Add(Shape s) => Exec(() => shapes.Add(s), () => shapes.Remove(s));

    void Remove(Shape s)
    {
        int i = shapes.IndexOf(s);
        if (i < 0) return;
        Exec(() => shapes.Remove(s), () => shapes.Insert(Math.Min(i, shapes.Count), s));
    }

    // ---------- rendering ----------

    void RebuildComposite()
    {
        int n = 0;
        foreach (var s in shapes) if (s is StepShape st) st.Number = ++n;   // steps number themselves in order

        composite?.Dispose();
        composite = new Bitmap(baseImg.Width, baseImg.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(composite))
        {
            g.DrawImageUnscaled(baseImg, 0, 0);
            Setup(g);
            foreach (var s in shapes) if (s != hidden) s.Draw(g, composite);
        }
        if (imgScale == 2) composite.SetResolution(Upscale.Dpi, Upscale.Dpi);   // after drawing: GDI+ scales by dpi
        RebuildView();
    }

    static void Setup(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    int Margin16 => (int)(16 * DeviceDpi / 96f);

    /// <summary>Re-render at the current zoom. keepOrg = leave the image where it is (drawing, panning);
    /// otherwise centre it.</summary>
    void RebuildView() => RebuildView(true);

    void RebuildView(bool keepOrg)
    {
        if (composite == null || canvas.ClientSize.Width < 10 || canvas.ClientSize.Height < 10) return;
        int m = Margin16;
        var cs = canvas.ClientSize;
        // never larger than it was on screen; this also makes marks (and blur blocks) 2× as big on a 2× image
        fitScale = Math.Min(1f / imgScale, Math.Min((float)(cs.Width - 2 * m) / composite.Width, (float)(cs.Height - 2 * m) / composite.Height));
        if (fitScale <= 0) fitScale = 0.01f;
        scale = zoom ?? fitScale;
        viewW = Math.Max(1, (int)Math.Round(composite.Width * scale));
        viewH = Math.Max(1, (int)Math.Round(composite.Height * scale));
        view?.Dispose();
        view = null;
        if (scale < 0.999f)
        {
            view = new Bitmap(viewW, viewH, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(view);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(composite, 0, 0, viewW, viewH);
        }
        if (!keepOrg || zoom == null) org = new Point((cs.Width - viewW) / 2, (cs.Height - viewH) / 2);
        ClampOrg();
        if (zoomLabel != null) zoomLabel.Text = zoom == null ? $"Fit {Math.Round(scale * 100)}%" : $"{Math.Round(scale * 100)}%";
        canvas.Invalidate();
    }

    /// <summary>Smaller than the window → centred on that axis; bigger → no empty gap past the edge.</summary>
    void ClampOrg()
    {
        int m = Margin16;
        var cs = canvas.ClientSize;
        static int Axis(int v, int c, int o, int m) => v + 2 * m <= c ? (c - v) / 2 : Math.Clamp(o, c - v - m, m);
        org = new Point(Axis(viewW, cs.Width, org.X, m), Axis(viewH, cs.Height, org.Y, m));
    }

    // ---------- zoom / pan ----------

    /// <summary>Zoom to a new scale, keeping the image point under <paramref name="anchor"/> (canvas px) still.</summary>
    void SetZoom(float? z, Point? anchor)
    {
        CommitText();
        if (z is float f) z = Math.Clamp(f, 0.05f, 16f);
        var a = anchor ?? new Point(canvas.ClientSize.Width / 2, canvas.ClientSize.Height / 2);
        var ip = ToImage(a);
        zoom = z;
        if (z != null && Math.Abs(z.Value - fitScale) < 0.001f && fitScale < 1f) zoom = null;   // landed on "fit"
        RebuildView(false);
        if (zoom != null)
        {
            org = new Point((int)Math.Round(a.X - ip.X * scale), (int)Math.Round(a.Y - ip.Y * scale));
            ClampOrg();
            canvas.Invalidate();
        }
    }

    void ZoomStep(int dir, Point? anchor)
    {
        float cur = scale, next = dir > 0 ? ZoomSteps[^1] : ZoomSteps[0];
        if (dir > 0) { foreach (var z in ZoomSteps) if (z > cur * 1.01f) { next = z; break; } }
        else { for (int i = ZoomSteps.Length - 1; i >= 0; i--) if (ZoomSteps[i] < cur * 0.99f) { next = ZoomSteps[i]; break; } }
        // passing the fit size on the way out snaps to it once
        if (dir < 0 && zoom != null && cur > fitScale * 1.01f && next < fitScale) next = fitScale;
        SetZoom(next, anchor);
    }

    void ToggleFit() => SetZoom(zoom == null ? 1f : null, null);

    void PanBy(int dx, int dy)
    {
        org = new Point(org.X + dx, org.Y + dy);
        ClampOrg();
        canvas.Invalidate();
    }

    void CanvasWheel(object sender, MouseEventArgs e)
    {
        if (ModifierKeys.HasFlag(Keys.Control)) { ZoomStep(e.Delta > 0 ? 1 : -1, e.Location); return; }
        if (textBox != null) CommitText();
        int step = e.Delta * Math.Max(40, canvas.ClientSize.Height / 6) / 120;
        if (ModifierKeys.HasFlag(Keys.Shift) || viewH <= canvas.ClientSize.Height) PanBy(step, 0);
        else PanBy(0, step);
    }

    Cursor ToolCursor => panning ? HandCursors.Grab : spaceDown || tool == Tool.Hand ? HandCursors.Open : tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;

    bool CanPan => viewW + 2 * Margin16 > canvas.ClientSize.Width || viewH + 2 * Margin16 > canvas.ClientSize.Height;

    Rectangle ToScreen(RectangleF r) => Rectangle.Round(new RectangleF(org.X + r.X * scale, org.Y + r.Y * scale, r.Width * scale, r.Height * scale));

    void PaintCanvas(object sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        if (composite == null) return;
        if (view != null) g.DrawImageUnscaled(view, org);
        else
        {
            // 100 % and up: draw only the visible part. Enlarged a little = smooth (150 % with hard pixels makes strokes
            // unevenly thick and jagged); enlarged a lot = hard pixels, to inspect them. 100 % is an exact copy.
            var dest = Rectangle.Intersect(new Rectangle(org, new Size(viewW, viewH)), canvas.ClientRectangle);
            if (!dest.IsEmpty)
            {
                var src = new RectangleF((dest.X - org.X) / scale, (dest.Y - org.Y) / scale, dest.Width / scale, dest.Height / scale);
                var (im, pm) = (g.InterpolationMode, g.PixelOffsetMode);
                bool smooth = scale > 1.001f && scale < 4f * imgScale;
                g.InterpolationMode = smooth ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                using var ia = new ImageAttributes();
                ia.SetWrapMode(WrapMode.TileFlipXY);   // no dark line along the image's edge
                g.DrawImage(composite, dest, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                (g.InterpolationMode, g.PixelOffsetMode) = (im, pm);
            }
        }
        using (var p = new Pen(Color.FromArgb(70, 255, 255, 255)))
            g.DrawRectangle(p, org.X - 1, org.Y - 1, viewW + 1, viewH + 1);

        if (dragging && dragItem != null) dragItem.DrawScreen(g, org, scale);

        if (sel != null && shapes.Contains(sel) && textBox == null)
        {
            var r = ToScreen(sel.Bounds);
            r.Inflate(4, 4);
            using var pen = new Pen(Color.FromArgb(30, 136, 229), 1.5f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, r);
        }

        if (live != null)
        {
            var st = g.Save();
            g.TranslateTransform(org.X, org.Y);
            g.ScaleTransform(scale, scale);
            Setup(g);
            live.Draw(g, null);
            g.Restore(st);
        }
    }

    PointF ToImage(Point p) => new((p.X - org.X) / scale, (p.Y - org.Y) / scale);

    Movable HitMovable(PointF p)
    {
        float pad = 4 / scale;
        for (int i = shapes.Count - 1; i >= 0; i--)
            if (shapes[i] is Movable m)
            {
                var b = m.Bounds;
                b.Inflate(pad, pad);
                if (b.Contains(p)) return m;
            }
        return null;
    }

    // ---------- mouse ----------

    void CanvasDown(object sender, MouseEventArgs e)
    {
        // Hand tool, middle button, or Space + left button = grab and move the image
        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && (spaceDown || tool == Tool.Hand)))
        {
            CommitText();
            panning = true;
            panFrom = e.Location;
            panOrg = org;
            canvas.Cursor = HandCursors.Grab;
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (textBox != null) { CommitText(); return; }
        var p = ToImage(e.Location);

        var hit = HitMovable(p);
        if (hit != null)
        {
            // grab an existing text / number: select it, and move it if the mouse moves
            dragItem = hit;
            dragFrom = p;
            dragOrigin = hit.P;
            dragging = false;
            SelectItem(hit);
            Notice(hit is TextShape
                ? "Text selected — drag to move · colour / A− A+ change it · Del delete · double-click to edit"
                : "Number selected — drag to move · colour / A− A+ change it · Del delete (the rest renumber)");
            return;
        }
        if (sel != null) SelectItem(null);

        switch (tool)
        {
            case Tool.Text:
                StartText(e.Location, p, null);
                return;
            case Tool.Step:
            {
                var st = new StepShape { P = p, Width = lastStepR / fitScale, Color = lastColor };
                Add(st);
                SelectItem(st);
                return;
            }
        }
        live = tool switch
        {
            Tool.Rect => new RectShape { A = p, B = p },
            Tool.Arrow => new ArrowShape { A = p, B = p },
            _ => new BlurShape { A = p, B = p, Block = Math.Max(3, (int)Math.Round(BlurPx / fitScale)) },
        };
        live.Width = LinePx / fitScale;   // same thickness in the saved image whatever the zoom
    }

    void CanvasMove(object sender, MouseEventArgs e)
    {
        if (panning)
        {
            org = new Point(panOrg.X + e.X - panFrom.X, panOrg.Y + e.Y - panFrom.Y);
            ClampOrg();
            canvas.Invalidate();
            return;
        }
        if (spaceDown || tool == Tool.Hand) { canvas.Cursor = HandCursors.Open; return; }
        var p = ToImage(e.Location);
        if (dragItem != null && e.Button == MouseButtons.Left)
        {
            if (!dragging && (Math.Abs(p.X - dragFrom.X) + Math.Abs(p.Y - dragFrom.Y)) * scale > 3)
            {
                dragging = true;
                hidden = dragItem;
                RebuildComposite();   // composite without the dragged item; it is drawn live on top
            }
            if (dragging)
            {
                dragItem.P = new PointF(dragOrigin.X + p.X - dragFrom.X, dragOrigin.Y + p.Y - dragFrom.Y);
                canvas.Invalidate();
            }
            return;
        }
        if (live == null)
        {
            canvas.Cursor = textBox == null && HitMovable(p) != null ? Cursors.SizeAll
                          : tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
            return;
        }
        switch (live)
        {
            case RectShape r: r.B = p; break;
            case ArrowShape a: a.B = p; break;
            case BlurShape b: b.B = p; break;
        }
        canvas.Invalidate();
    }

    void CanvasUp(object sender, MouseEventArgs e)
    {
        if (panning)
        {
            panning = false;
            canvas.Cursor = ToolCursor;
            return;
        }
        if (dragItem != null)
        {
            var s = dragItem;
            dragItem = null;
            if (dragging)
            {
                dragging = false;
                hidden = null;
                PointF to = s.P, from = dragOrigin;
                s.P = from;
                Exec(() => s.P = to, () => s.P = from);
            }
            return;
        }
        if (live == null) return;
        var shape = live;
        live = null;
        if (!shape.IsEmpty) Add(shape);
        else canvas.Invalidate();
    }

    void CanvasDoubleClick(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || textBox != null || tool == Tool.Hand) return;
        if (HitMovable(ToImage(e.Location)) is not TextShape hit) return;
        dragItem = null;
        dragging = false;
        StartText(ToScreen(hit.Bounds).Location, hit.P, hit);
    }

    // ---------- text ----------

    void StartText(Point screen, PointF img, TextShape existing)
    {
        textAt = img;
        editing = existing;
        var color = existing?.Color ?? lastColor;
        float px = existing != null ? existing.Width * scale : lastTextPx * scale / fitScale;
        textBox = new TextBox
        {
            Multiline = true,
            BorderStyle = BorderStyle.None,   // no frame around the text
            Font = TextShape.MakeFont(px),
            ForeColor = color,
            BackColor = BoxBack(color),
            Location = screen,
            Text = existing?.Text ?? "",
        };
        if (existing != null) { hidden = existing; RebuildComposite(); }
        FitTextBox();
        textBox.TextChanged += (_, _) => FitTextBox();
        textBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; CommitText(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CommitText(false); }
        };
        textBox.LostFocus += (_, _) => { if (!IsDisposed && !Disposing) BeginInvoke(() => CommitText()); };
        canvas.Controls.Add(textBox);
        textBox.Focus();
        textBox.SelectAll();
        Notice("Type, then press Enter  (Shift+Enter = new line, Esc = cancel)  ·  colour / A− A+ work while typing");
    }

    void FitTextBox()
    {
        if (textBox == null) return;
        var sz = TextRenderer.MeasureText(textBox.Text.Length == 0 ? "Type here" : textBox.Text + "W", textBox.Font);
        textBox.Size = new Size(sz.Width + 6, sz.Height + 4);
    }

    void CommitText(bool keep = true)
    {
        var tb = textBox;
        if (tb == null) return;
        textBox = null;
        var text = tb.Text.TrimEnd();
        var color = tb.ForeColor;
        float px = tb.Font.Size;
        canvas.Controls.Remove(tb);
        tb.Dispose();
        var ex = editing;
        editing = null;
        hidden = null;

        if (ex == null)
        {
            if (keep && text.Length > 0)
            {
                var s = new TextShape { P = textAt, Text = text, Color = color, Width = px / scale };
                Add(s);
                SelectItem(s);
            }
            else RebuildComposite();
        }
        else if (!keep) RebuildComposite();
        else if (text.Length == 0) Remove(ex);
        else
        {
            string oldT = ex.Text; Color oldC = ex.Color; float oldW = ex.Width, newW = px / scale;
            if (oldT != text || oldC.ToArgb() != color.ToArgb() || Math.Abs(oldW - newW) > 0.01f)
                Exec(() => { ex.Text = text; ex.Color = color; ex.Width = newW; },
                     () => { ex.Text = oldT; ex.Color = oldC; ex.Width = oldW; });
            else RebuildComposite();
            SelectItem(ex);
        }
        statusReset.Stop();
        status.Text = Hint;
        canvas.Focus();
    }

    // ---------- output ----------

    void CopyOut()
    {
        CommitText();
        try { Clip.CopyBitmap(composite); Notice("Copied — paste with Ctrl+V ✓"); }
        catch (Exception ex) { Notice("Copy failed: " + ex.Message); }
    }

    // ---------- auto-save ----------
    // The first change creates a new capture (Capture_NN.png, the original is kept); later changes overwrite it.
    // Undoing everything removes it again. Closing copies the result and shows it on the shelf.

    void Changed()
    {
        dirty = true;
        saveTimer.Stop();
        saveTimer.Start();   // debounce: save ~0.4 s after the last change
    }

    void SaveNow()
    {
        saveTimer.Stop();
        if (!dirty || dragging) return;
        dirty = false;
        try
        {
            if (shapes.Count == 0)
            {
                if (savedPath != null) { Store.Delete(new[] { savedPath }); savedPath = null; }
                Notice("No changes — nothing saved");
                return;
            }
            if (savedPath == null || !File.Exists(savedPath)) savedPath = Store.Save(composite);
            else Store.Overwrite(savedPath, composite);
            Notice($"Auto-saved as {Path.GetFileName(savedPath)} ✓");
        }
        catch (Exception ex) { Program.Log(ex); Notice("Save failed: " + ex.Message); }
    }

    void Done() => Close();

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (textBox != null && textBox.Focused) return base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.Control | Keys.Z: Undo(); return true;
            case Keys.Control | Keys.Y:
            case Keys.Control | Keys.Shift | Keys.Z: Redo(); return true;
            case Keys.Control | Keys.C: CopyOut(); return true;
            case Keys.Control | Keys.S: Done(); return true;
            case Keys.Delete:
            case Keys.Back:
                if (sel != null) { var s = sel; sel = null; Remove(s); }
                return true;
            case Keys.Escape:
                if (sel != null) SelectItem(null);
                else Close();
                return true;
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Add: ZoomStep(+1, null); return true;
            case Keys.Control | Keys.OemMinus:
            case Keys.Control | Keys.Subtract: ZoomStep(-1, null); return true;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0: SetZoom(null, null); return true;
            case Keys.Control | Keys.D1:
            case Keys.Control | Keys.NumPad1: SetZoom(1f, null); return true;
            case Keys.Space:
                if (!spaceDown && CanPan) { spaceDown = true; if (!panning) canvas.Cursor = HandCursors.Open; }
                return true;
            case Keys.OemOpenBrackets: ResizeSel(0.8f); return true;
            case Keys.OemCloseBrackets: ResizeSel(1.25f); return true;
            case Keys.R: SetTool(Tool.Rect); return true;
            case Keys.A: SetTool(Tool.Arrow); return true;
            case Keys.T: SetTool(Tool.Text); return true;
            case Keys.N: SetTool(Tool.Step); return true;
            case Keys.B: SetTool(Tool.Blur); return true;
            case Keys.H: SetTool(Tool.Hand); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space && spaceDown)
        {
            spaceDown = false;
            if (!panning) canvas.Cursor = ToolCursor;
        }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        spaceDown = false;   // the key-up may go to another window
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        CommitText();
        if (dragging) { dragging = false; hidden = null; RebuildComposite(); }
        SaveNow();   // flush any pending auto-save, no prompt
        if (savedPath != null)
        {
            try { Clip.CopyImage(savedPath); } catch (Exception ex) { Program.Log(ex); }
            onSaved?.Invoke(savedPath);
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { baseImg.Dispose(); composite?.Dispose(); view?.Dispose(); statusReset.Dispose(); saveTimer.Dispose(); }
        base.Dispose(disposing);
    }

    /// <summary>Flicker-free drawing surface.</summary>
    sealed class Canvas : Control
    {
        public Canvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }
    }
}
