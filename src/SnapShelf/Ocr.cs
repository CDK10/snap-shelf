using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace SnapShelf;

/// <summary>
/// Text recognition. Two engines, both offline:
///  - Tesseract (Thai + English) when tesseract.exe + tessdata\tha.traineddata are found — the default;
///  - Windows OCR (English only) otherwise, or when chosen in the tray menu.
/// </summary>
static class Ocr
{
    /// <summary>"auto" (Tesseract if available), "tesseract" or "windows". Set from Settings.OcrEngine.</summary>
    public static string Mode = "auto";

    public static bool UseTesseract => Mode != "windows" && Tess.Available;
    public static string EngineName => UseTesseract ? (Tess.HasThai ? "Thai + English (Tesseract)" : "English (Tesseract)") : "English (Windows OCR)";

    public static async Task<string> ReadAsync(string path)
    {
        using var src = Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
        // the OCR settings below are tuned for screen-sized text, so 2× captures go back to 1× first
        using var bmp = Upscale.ScaleOf(src) == 2 ? Prepare((Bitmap)src, 0.5f) : new Bitmap(src);
        return await ReadAsync(bmp);
    }

    public static Task<string> ReadAsync(Bitmap bmp) => UseTesseract ? Tess.ReadAsync(bmp) : WinOcr.ReadAsync(bmp);

    /// <summary>Opaque 24-bit copy on white, scaled by k (screen text is small; both engines like ~2×).</summary>
    /// <param name="pad">white margin added around the image (Tesseract segments lines much better with one)</param>
    public static Bitmap Prepare(Bitmap bmp, float k, int pad = 0)
    {
        int w = Math.Max(1, (int)(bmp.Width * k)), h = Math.Max(1, (int)(bmp.Height * k));
        var scaled = new Bitmap(w + pad * 2, h + pad * 2, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(scaled);
        g.Clear(Color.White);   // transparent pixels (images copied from other apps) would otherwise read as black
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(bmp, pad, pad, w, h);
        return scaled;
    }

    /// <summary>
    /// Dark mode → solid black text on white, which is what Tesseract is trained on: grey, inverted, then
    /// levels so faint boxes behind text (code spans, highlights) turn white. Returns null for a light
    /// background — those read best as they are (levels would wash out grey text and tinted diagram boxes).
    /// </summary>
    public static Bitmap DarkToLight(Bitmap bmp)
    {
        using var opaque = Prepare(bmp, 1f);   // transparent pixels → white first
        int w = opaque.Width, h = opaque.Height, n = w * 3;
        var rect = new Rectangle(0, 0, w, h);
        var gray = new byte[(long)w * h];
        var hist = new long[256];
        var row = new byte[n];
        var ds = opaque.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(ds.Scan0 + y * ds.Stride, row, 0, n);
                for (int x = 0; x < w; x++)
                {
                    int v = (row[x * 3 + 2] * 299 + row[x * 3 + 1] * 587 + row[x * 3] * 114) / 1000;
                    gray[(long)y * w + x] = (byte)v;
                    hist[v]++;
                }
            }
        }
        finally { opaque.UnlockBits(ds); }

        // Background = the most common shade; dark background (dark mode) → flip so text is dark.
        int bg = 0;
        for (int v = 1; v < 256; v++) if (hist[v] > hist[bg]) bg = v;
        if (bg >= 128) return null;
        bg = 255 - bg;
        // Ink = the darkest 1 % (after the flip).
        long need = Math.Max(1, (long)w * h / 100), acc = 0;
        int ink = 0;
        for (int v = 0; v < 256; v++)
        {
            acc += hist[255 - v];
            if (acc >= need) { ink = v; break; }
        }
        int black = 0, white = 255;
        if (bg - ink >= 40)
        {
            black = ink + (bg - ink) * 15 / 100;
            white = bg - (bg - ink) * 30 / 100;
        }
        var lut = new byte[256];
        for (int v = 0; v < 256; v++)
        {
            int g = 255 - v;
            lut[v] = (byte)Math.Clamp((g - black) * 255 / Math.Max(1, white - black), 0, 255);
        }

        var res = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        var dd = res.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                    row[x * 3] = row[x * 3 + 1] = row[x * 3 + 2] = lut[gray[(long)y * w + x]];
                Marshal.Copy(row, 0, dd.Scan0 + y * dd.Stride, n);
            }
        }
        finally { res.UnlockBits(dd); }
        return res;
    }
}

/// <summary>Windows.Media.Ocr — English only on this machine.</summary>
static class WinOcr
{
    static OcrEngine engine;

    static OcrEngine Engine =>
        engine ??= OcrEngine.TryCreateFromUserProfileLanguages()
                   ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
                   ?? throw new InvalidOperationException("No OCR language is installed in Windows.");

    public static async Task<string> ReadAsync(Bitmap bmp)
    {
        int max = (int)OcrEngine.MaxImageDimension;
        float k = Math.Max(bmp.Width, bmp.Height) * 2 <= max ? 2f : Math.Min(1f, (float)max / Math.Max(bmp.Width, bmp.Height));
        using var scaled = Ocr.Prepare(bmp, k);
        using var ms = new MemoryStream();
        scaled.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        var decoder = await BitmapDecoder.CreateAsync(ms.AsRandomAccessStream());
        using var sb = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await Engine.RecognizeAsync(sb);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
    }
}

/// <summary>Tesseract (UB-Mannheim build) via its command line; Thai data in &lt;app&gt;\tessdata.</summary>
static class Tess
{
    static readonly Lazy<string> exe = new(FindExe);
    public static string Exe => exe.Value;
    public static bool Available => Exe != null;

    /// <summary>Our tessdata (tha + eng, "best" models) next to the exe; else Tesseract's own (English only).</summary>
    static string DataDir
    {
        get
        {
            var mine = Path.Combine(Store.AppDir, "tessdata");
            if (File.Exists(Path.Combine(mine, "eng.traineddata"))) return mine;
            return Exe == null ? null : Path.Combine(Path.GetDirectoryName(Exe), "tessdata");
        }
    }

    public static bool HasThai => DataDir != null && File.Exists(Path.Combine(DataDir, "tha.traineddata"));

    static string FindExe()
    {
        var candidates = new List<string>
        {
            Environment.GetEnvironmentVariable("TESSERACT_EXE"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Tesseract-OCR", "tesseract.exe"),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), "tesseract.exe"));
        return candidates.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }

    public static async Task<string> ReadAsync(Bitmap bmp)
    {
        // 2× helps a lot with screen-sized text, but on a full screen it takes 10 s+; keep 1× for big images.
        float k = (long)bmp.Width * bmp.Height <= 1_000_000 ? 2f : 1f;
        // psm 6 = one block of text (best for a dragged text area); psm 3 = automatic layout (full screens).
        int psm = bmp.Height <= 400 ? 6 : 3;
        var tmp = Path.Combine(Path.GetTempPath(), $"snapshelf-ocr-{Guid.NewGuid():N}.png");
        try
        {
            using (var light = Ocr.DarkToLight(bmp))
            using (var scaled = Ocr.Prepare(light ?? bmp, k, (int)(20 * k)))
                scaled.Save(tmp, ImageFormat.Png);

            var psi = new ProcessStartInfo(Exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { tmp, "stdout", "--tessdata-dir", DataDir, "-l", HasThai ? "tha+eng" : "eng",
                                      "--psm", psm.ToString(), "-c", "preserve_interword_spaces=1" })
                psi.ArgumentList.Add(a);

            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start Tesseract.");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw new TimeoutException("Tesseract took too long."); }
            var text = await outTask;
            if (p.ExitCode != 0 && string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("Tesseract: " + (await errTask).Trim());
            return Clean(text);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }
    static readonly Regex Spaces = new(@"[ \t]{2,}");
    static readonly Regex SaraAm = new("ํ([่-๋]?)า");   // ํ + า (Tesseract's way of writing ำ)
    static readonly Regex Bullet = new(@"^[๑•·]\s+");                       // a list bullet read as Thai "1"

    /// <summary>Collapse wide gaps, drop "noise" lines (scattered 1–2 char fragments from icons / cut-off edges).</summary>
    public static string Clean(string s)
    {
        s = SaraAm.Replace(s, "$1ำ");
        var lines = s.Replace("\r", "").Split('\n')
            .Select(l => Bullet.Replace(Spaces.Replace(l, " ").Trim(), "• "))
            .Where(l => !IsNoise(l)).ToList();
        var sb = new StringBuilder();
        bool blank = false;
        foreach (var l in lines)
        {
            if (l.Length == 0) { blank = sb.Length > 0; continue; }
            if (blank) sb.AppendLine();
            blank = false;
            sb.AppendLine(l);
        }
        return sb.ToString().Trim();
    }

    static bool IsNoise(string line)
    {
        if (line.Length == 0) return false;
        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool hasWord = tokens.Any(t => t.Count(char.IsLetterOrDigit) >= 3);
        return !hasWord && tokens.Length >= 3;
    }
}

/// <summary>Opens straight away ("Reading text…"), then shows the recognised text (already copied).</summary>
sealed class OcrResultForm : Form
{
    readonly TextBox box = new();
    readonly Label note = new();

    /// <summary>Open the window, run the OCR, copy + show the result. Closing early cancels the copy.</summary>
    public static OcrResultForm Run(Func<Task<string>> work)
    {
        var f = new OcrResultForm();
        f.Shown += async (_, _) =>
        {
            try
            {
                var text = await work();
                if (f.IsDisposed) return;
                if (text.Length > 0) try { Clip.CopyText(text); } catch (Exception ex) { Program.Log(ex); }
                f.SetResult(text);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                if (!f.IsDisposed) f.note.Text = "Text recognition failed: " + ex.Message;
            }
        };
        return f;
    }

    void SetResult(string text)
    {
        box.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        box.ReadOnly = false;
        box.SelectionStart = 0;
        box.SelectionLength = 0;
        string engine = SafeEngine();
        note.Text = text.Length > 0
            ? $"Copied {text.Split('\n').Length} line(s) ✓  ·  {engine}  ·  check 1/l, 0/O before pasting"
            : $"No text found  ·  {engine}";
        Activate();
        box.Focus();
    }

    OcrResultForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SnapShelf — Text (OCR)";
        Icon = Icons.App;
        Font = new Font(Gfx.UiFont, 10f);
        ClientSize = new Size(560, 320);
        MinimumSize = new Size(380, 220);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        KeyPreview = true;

        box.Multiline = true;
        box.ScrollBars = ScrollBars.Vertical;
        box.Dock = DockStyle.Fill;
        box.BorderStyle = BorderStyle.None;
        box.Font = new Font(Gfx.UiFont, 10.5f);
        box.ReadOnly = true;

        var inner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10), BackColor = SystemColors.Window };
        inner.Controls.Add(box);

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 44,
            Padding = new Padding(8, 6, 8, 6),
        };
        var close = new Button { Text = "Close", AutoSize = true };
        close.Click += (_, _) => Close();
        var copy = new Button { Text = "Copy", AutoSize = true };
        copy.Click += (_, _) => CopyNow();
        note.AutoSize = true;
        note.Padding = new Padding(0, 7, 12, 0);
        note.ForeColor = Color.FromArgb(90, 90, 100);
        note.Text = $"Reading text…  ({SafeEngine()})";
        bar.Controls.Add(close);
        bar.Controls.Add(copy);
        bar.Controls.Add(note);

        Controls.Add(inner);
        Controls.Add(bar);
        AcceptButton = copy;
        CancelButton = close;
        ResumeLayout(false);
        PerformLayout();
    }

    static string SafeEngine() { try { return Ocr.EngineName; } catch { return "OCR"; } }

    void CopyNow()
    {
        var t = box.SelectionLength > 0 ? box.SelectedText : box.Text;
        if (t.Length == 0) return;
        try
        {
            Clip.CopyText(t);
            note.Text = box.SelectionLength > 0 ? "Copied the selection ✓" : "Copied all ✓";
        }
        catch (Exception ex) { note.Text = "Copy failed: " + ex.Message; }
    }
}
