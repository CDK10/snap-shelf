namespace SnapShelf;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // SnapShelf.exe --edit <image>  → just the mark-up editor (also works as "Open with")
        if (args.Length == 2 && args[0] == "--edit" && File.Exists(args[1]))
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new EditorForm(Path.GetFullPath(args[1]), null));
            return;
        }

        // SnapShelf.exe --ocr <image>  → read the text in an image (copied + shown)
        if (args.Length == 2 && args[0] == "--ocr" && File.Exists(args[1]))
        {
            ApplicationConfiguration.Initialize();
            Ocr.Mode = Settings.Load().OcrEngine;
            var file = Path.GetFullPath(args[1]);
            Application.Run(OcrResultForm.Run(() => Ocr.ReadAsync(file)));
            return;
        }

        using var mutex = new Mutex(true, "SnapShelf.SingleInstance", out bool created);
        if (!created)
        {
            // Already running: ask the running copy to open its history window.
            try { EventWaitHandle.OpenExisting(AppCore.ShowEventName).Set(); } catch { }
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception);

        ApplicationConfiguration.Initialize();
        Application.Run(new AppCore());
    }

    public static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Store.AppDir);
            File.AppendAllText(Path.Combine(Store.AppDir, "error.log"), $"[{DateTime.Now:O}] {ex}\r\n\r\n");
        }
        catch { }
    }
}
