using System.IO;
using System.Windows;
using System.Windows.Media;
using Peek.Services;
using Peek.Shell;

namespace Peek;

public partial class App : Application
{
    private Mutex? _mutex;
    private TrayService? _tray;

    public static AppSettings Settings => SettingsService.Current;

    /// <summary>
    /// The UI font: Latin in SF Pro when installed, otherwise the bundled Inter; Bengali always in the
    /// bundled Noto Sans Bengali, even inside mixed strings. Both variants are composite fonts shipped
    /// in Fonts/*.CompositeFont, whose targets are relative to the file. (A composite built in code
    /// can't point at pack:// resources: those targets silently fall back to Windows' Bengali font.)
    /// Nothing is installed, and the SF Pro check is one lookup instead of a scan of every system font.
    /// </summary>
    private static FontFamily BuildUiFont()
    {
        var sf = new Typeface("SF Pro Text").TryGetGlyphTypeface(out _);
        return new FontFamily(new Uri("pack://application:,,,/Fonts/"), sf ? "./#PeekUI SF" : "./#PeekUI");
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, "Peek.SingleInstance", out var created);
        if (!created)
        {
            _mutex = null;
            ExternalCommands.SendToRunning(e.Args); // links and --open reach the running copy
            Shutdown();
            return;
        }

        base.OnStartup(e);
        Field.Register(); // class handlers for the themed text fields
        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true;
        };
        // Fire-and-forget tasks and background threads (Kestrel, watchers) fail outside the dispatcher.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log(args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) Log(ex);
        };

        try
        {
            // Before any UI measures text.
            Resources["UiFont"] = BuildUiFont();
            ThemeService.Apply();
            SettingsService.ApplyFirstRunDefaults(); // weather city, units, a shorter tab bar (first launch only)
            var window = new NotchWindow();
            MainWindow = window;
            window.Show();
            _tray = new TrayService(window);
            _ = StartupService.SyncAsync(); // open-at-login: on by default, kept in step with Windows
            _ = PhoneTransferService.Instance.SyncAsync(); // LAN server, only when the user turned it on
            UpdateService.Instance.Start(); // first look a couple of minutes in, then daily
            CalendarFeedService.Instance.Start(); // subscribed calendars, every 30 minutes

            _ = PeekApiService.Instance.SyncAsync(); // localhost alerts for scripts, only when turned on
            ExternalCommands.RegisterLinks();
            ExternalCommands.Listen();

            // `Peek.exe --open weather` starts with the panel open on a tool; a peek:// link runs.
            if (e.Args.Length > 0) ExternalCommands.Run(e.Args);
            else if (SettingsService.FirstRun) window.OpenSettings("tabs"); // welcome: pick your tools
            if (NotchWindow.ShotsDir is not null) window.RunShots(); // Store screenshots (dev only)
        }
        catch (Exception ex)
        {
            // Something above could not start (a damaged asset, a service that failed). Say so and leave: without
            // this the app would close with no window and no explanation.
            Log(ex);
            MessageBox.Show(
                $"Peek could not start.\n\n{ex.GetType().Name}: {ex.Message}\n\nThe details are in {Storage.PathOf("error.log")}.",
                "Peek", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        ShelfService.Instance.Save();
        ScreenTimeService.Instance.Save();
        ClipboardService.Instance.Flush();
        SettingsService.Flush();
        VolumeService.Instance.Stop();
        _ = PhoneTransferService.Instance.StopAsync(); // sockets close with the process anyway
        _ = PeekApiService.Instance.StopAsync();
        _mutex?.ReleaseMutex();
        base.OnExit(e);
    }

    private const long MaxLogBytes = 1 << 20;
    private static readonly object LogLock = new();

    /// <summary>Appends to error.log; past 1 MB the old log becomes error.old.log, so it never grows without end.</summary>
    public static void Log(Exception ex)
    {
        try
        {
            lock (LogLock) // services log from several threads at once
            {
                var path = Storage.PathOf("error.log");
                if (new FileInfo(path) is { Exists: true, Length: > MaxLogBytes })
                    File.Move(path, Storage.PathOf("error.old.log"), overwrite: true);
                File.AppendAllText(path, $"[{DateTime.Now:u}] {ex}\n\n");
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
