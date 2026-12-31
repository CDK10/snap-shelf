using System.Runtime.InteropServices;

namespace SnapShelf;

/// <summary>The thumbnail list of the History window, with a pencil button on the top-left corner of every picture.</summary>
sealed class HistoryList : ListView
{
    const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203;
    const int WM_REFLECT_NOTIFY = 0x204E, NM_CUSTOMDRAW = -12;
    const int CDDS_PREPAINT = 0x1, CDDS_ITEMPREPAINT = 0x10001, CDDS_ITEMPOSTPAINT = 0x10002;
    const int CDRF_DODEFAULT = 0, CDRF_NOTIFYPOSTPAINT = 0x10, CDRF_NOTIFYITEMDRAW = 0x20;

    static readonly Color Red = Color.FromArgb(229, 57, 53);
    ListViewItem hot, pressed;   // item whose pencil is under the mouse / held down
    Font glyphFont;

    /// <summary>The pencil of an item was clicked (this does not select the item).</summary>
    public event Action<ListViewItem> EditClicked;

    public HistoryList() => DoubleBuffered = true;   // no flicker when a pencil lights up

    [StructLayout(LayoutKind.Sequential)]
    struct NmHdr { public IntPtr Hwnd, Id; public int Code; }

    [StructLayout(LayoutKind.Sequential)]
    struct NmLvCustomDraw
    {
        public NmHdr Hdr;
        public int Stage;
        public IntPtr Hdc;
        public int L, T, R, B;
        public IntPtr Item;
        public int State;
        public IntPtr LParam;
        public int Text, TextBack, SubItem, ItemType;   // ItemType 1 = a group header
    }

    /// <summary>Where the pencil of an item is: the top-left corner of the picture itself, not of its (padded) cell.</summary>
    public Rectangle EditRect(ListViewItem it)
    {
        if (LargeImageList == null) return Rectangle.Empty;
        var cell = LargeImageList.ImageSize;
        var icon = it.GetBounds(ItemBoundsPortion.Icon);
        int d = cell.Height * 26 / 115, gap = cell.Height * 4 / 115;
        int x = icon.X + (icon.Width - cell.Width) / 2, y = icon.Y + (icon.Height - cell.Height) / 2;
        if (it.Tag is string path && Thumbs.Info(path) is { } info)
        {
            var pic = Thumbs.PaddedRect(info.Dim, cell.Width, cell.Height);
            // a very flat or narrow picture: stay inside the cell
            x += Math.Min(pic.X, cell.Width - d - gap * 2);
            y += Math.Min(pic.Y, cell.Height - d - gap * 2);
        }
        return new Rectangle(x + gap, y + gap, d, d);
    }

    ListViewItem PencilAt(Point p) => GetItemAt(p.X, p.Y) is { } it && EditRect(it).Contains(p) ? it : null;

    void SetHot(ListViewItem it)
    {
        if (it == hot) return;
        var old = hot;
        hot = it;
        Cursor = it != null ? Cursors.Hand : Cursors.Default;
        foreach (var i in new[] { old, it })
            if (i?.ListView == this) Invalidate(EditRect(i));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHot(e.Button == MouseButtons.None || pressed != null ? PencilAt(e.Location) : null);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        SetHot(null);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            // Pencil clicks never reach the list, so they don't select, deselect, drag or open the picture.
            case WM_LBUTTONDOWN:
            case WM_LBUTTONDBLCLK:
                if (PencilAt(At(m.LParam)) is { } down)
                {
                    pressed = m.Msg == WM_LBUTTONDOWN ? down : null;   // a double click opens the editor once
                    Focus();
                    return;
                }
                break;
            case WM_LBUTTONUP when pressed != null:
                var up = PencilAt(At(m.LParam));
                bool click = up == pressed;
                pressed = null;
                if (click) EditClicked?.Invoke(up);
                return;
            case WM_REFLECT_NOTIFY when Marshal.PtrToStructure<NmHdr>(m.LParam).Code == NM_CUSTOMDRAW:
                m.Result = CustomDraw(Marshal.PtrToStructure<NmLvCustomDraw>(m.LParam));
                return;
        }
        base.WndProc(ref m);
    }

    static Point At(IntPtr lParam) => new((short)(long)lParam, (short)((long)lParam >> 16));

    /// <summary>Let Windows draw the item, then put the pencil on top.</summary>
    IntPtr CustomDraw(NmLvCustomDraw cd)
    {
        if (cd.Stage == CDDS_PREPAINT) return CDRF_NOTIFYITEMDRAW;
        if (cd.ItemType == 1) return CDRF_DODEFAULT;
        if (cd.Stage == CDDS_ITEMPREPAINT) return CDRF_NOTIFYPOSTPAINT;
        int i = (int)cd.Item;
        if (cd.Stage == CDDS_ITEMPOSTPAINT && i >= 0 && i < Items.Count)
            using (var g = Graphics.FromHdc(cd.Hdc)) DrawPencil(g, EditRect(Items[i]), Items[i] == hot);
        return CDRF_DODEFAULT;
    }

    void DrawPencil(Graphics g, Rectangle r, bool lit)
    {
        if (r.IsEmpty) return;
        if (glyphFont == null || Math.Abs(glyphFont.Size - r.Height * 0.5f) > 0.1f)
        {
            glyphFont?.Dispose();
            glyphFont = new Font(Gfx.IconFont, r.Height * 0.5f, GraphicsUnit.Pixel);
        }
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (var b = new SolidBrush(lit ? Red : Color.FromArgb(215, 20, 20, 24))) g.FillEllipse(b, r);
        // light ring: the button must also stand out on dark-mode captures
        using (var p = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1f, r.Height / 20f))) g.DrawEllipse(p, r);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(Gfx.EditGlyph, glyphFont, Brushes.White, r, sf);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) glyphFont?.Dispose();
        base.Dispose(disposing);
    }
}
