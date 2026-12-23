using System.Windows;
using System.Windows.Input;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public partial class App : Application
{
    /// <summary>True once the operator has closed the console and the process is leaving. Windows
    /// that normally hide instead of closing (Stream Studio with a running push) must close fully
    /// then, or WPF cancels the shutdown and the process stays in Task Manager.</summary>
    public static bool IsShuttingDown { get; private set; }

    /// <summary>Closes every window and ends the process. A guard thread is started first so a
    /// native component, a finalizer or a window that keeps WPF from finishing the shutdown can
    /// never leave the process in Task Manager.</summary>
    public static void ShutdownForExit()
    {
        if (IsShuttingDown) return;
        IsShuttingDown = true;
        StartExitGuard();
        var windows = Current?.Windows.Cast<Window>().ToArray() ?? [];
        for (var i = windows.Length - 1; i >= 0; i--)
        {
            try { windows[i].Close(); } catch { }
        }
        try { Current?.Shutdown(); } catch { }
    }

    /// <summary>Starts the watchdog before any shutdown step can block. It ends the process even
    /// when OnExit is never reached.</summary>
    static void StartExitGuard()
    {
        var guard = new Thread(() => { Thread.Sleep(3000); HardExit(); })
        {
            IsBackground = true,
            Name = "ScorePlus exit guard"
        };
        guard.Start();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool TerminateProcess(IntPtr process, uint exitCode);

    /// <summary>Ends the process now with exit code 0. TerminateProcess cannot be blocked by a
    /// hung finalizer or a native thread, which is what Environment.Exit was waiting on: the old
    /// exit call ran finalizers on the UI thread and left one thread in Task Manager.</summary>
    static void HardExit()
    {
        try { TerminateProcess(GetCurrentProcess(), 0); } catch { }
        Environment.Exit(0);
    }

    // Held for the life of the process; the OS releases it when ScorePlus exits.
    static Mutex? _singleInstance;
    static NodeAgent? _nodeAgent;
    static ImageSource? _windowIcon;

    static App()
    {
        // Only the XAML windows name their icon. Every window built in code (Venue Control, the
        // clip and replay desks, the dialogs) was left with the stock Windows application icon on
        // the taskbar; this gives them the ScorePlus mark before it is ever painted.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(ApplyWindowIcon));
    }

    static void ApplyWindowIcon(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || window.Icon is not null) return;
        try
        {
            _windowIcon ??= BitmapFrame.Create(new Uri("pack://application:,,,/ScorePlus;component/app.ico", UriKind.Absolute));
            window.Icon = _windowIcon;
        }
        catch { }
    }

    /// <summary>
    /// The smoke harness sets this environment variable before creating the App. It is read in
    /// every build, because the harness is normally run with -c Release; a Debug-only hook let
    /// the real launcher open over the operator's full-screen app during a release smoke run.
    /// </summary>
    public static bool SuppressStartupForSmoke =>
        Environment.GetEnvironmentVariable("SCOREPLUS_SMOKE") == "1";

    const int GwlExStyle = -20;
    const int WsExNoActivate = 0x08000000;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr handle, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr handle, int index, int value);

    /// <summary>
    /// Shows a window. The smoke suite runs on an operator's machine while a game holds exclusive
    /// full screen, and a game in that mode minimises the moment another window takes the
    /// foreground. So every window the suite opens is shown off-screen, out of the taskbar, never
    /// topmost, without activation and with the no-activate style, and it cannot take focus later.
    /// </summary>
    public static void ShowQuiet(Window window)
    {
        if (!SuppressStartupForSmoke) { window.Show(); return; }
        PrepareQuiet(window);
        window.Show();
    }

    /// <summary>Shows one of the app's own dialogs; in the smoke suite it opens off-screen and inactive.</summary>
    public static bool? ShowDialogQuiet(Window window)
    {
        if (!SuppressStartupForSmoke) return window.ShowDialog();
        PrepareQuiet(window);
        return window.ShowDialog();
    }

    /// <summary>Brings a window forward for the operator, and does nothing at all in the smoke suite.</summary>
    public static void ActivateQuiet(Window window)
    {
        if (SuppressStartupForSmoke) return;
        window.Activate();
    }

    /// <summary>
    /// The state every window the suite opens is put in before it is shown. The no-activate style is
    /// applied through SourceInitialized, which WPF raises once the handle exists and before Windows
    /// shows the window, so even the first activation — the one that minimises a full-screen game —
    /// never happens.
    /// </summary>
    static void PrepareQuiet(Window window)
    {
        // A window that opens maximized snaps onto the monitor, off-screen coordinates or not.
        window.WindowState = WindowState.Normal;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Topmost = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.Opacity = 0;
        window.SourceInitialized += (_, _) => KeepUnfocused(window);
    }

    /// <summary>The no-activate style stops the window ever becoming the foreground window.</summary>
    static void KeepUnfocused(Window window)
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            var style = GetWindowLong(handle, GwlExStyle);
            if ((style & WsExNoActivate) == 0) SetWindowLong(handle, GwlExStyle, style | WsExNoActivate);
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (SuppressStartupForSmoke) return;
        // Node mode is the same executable with no console and no single-instance mutex, so an
        // output PC can run beside the control room. It is opt-in; a normal launch never sees it.
        if (NodeAgent.TryParseLaunch(e.Args, out var nodeOptions))
        {
            StartNode(nodeOptions);
            return;
        }
        // Media decoders and other native components can fail on threads the dispatcher never
        // sees. Log those too, so a window that closes on its own leaves a trace to diagnose.
        // F11 belongs to the application, not to one window: the studio, output, media panel and
        // dialogs all get the same true fullscreen behavior.
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(HandleWindowKey));
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
            NoticeWindow.Tell(MainWindow, "ScorePlus hit an unexpected error",
                "Your game autosave was kept.\n\n" + args.Exception.Message, warning: true);
            args.Handled = true;
        };
        base.OnStartup(e);

        // One copy per desktop. Two copies share %LOCALAPPDATA%\ScorePlus, and each keeps its own
        // layout and preferences in memory — so the older one silently overwrites the newer one's
        // edits, which reads as accents and backgrounds snapping back on their own.
        _singleInstance = new Mutex(true, "ScorePlus.SingleInstance", out var isFirstCopy);
        if (!isFirstCopy)
        {
            NoticeWindow.Tell(null, "ScorePlus is already running",
                "Close the other copy first.\n\nTwo copies share the same layouts and preferences, so the older one undoes the newer one's edits.",
                warning: true);
            Shutdown();
            return;
        }

        // The main window opens first and stays locked behind the launch box, so the operator can
        // see the workspace they are about to load into before choosing a game.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        MainWindow window;
        try { window = new MainWindow(waitForLaunch: true); }
        catch (Exception ex)
        {
            LogCrash(ex);
            NoticeWindow.Tell(null, "ScorePlus could not start", ex.Message, warning: true);
            Shutdown();
            return;
        }
        window.Closed += (_, _) => ShutdownForExit();
        // The console opens filling the screen — full windowed, so the title bar and taskbar stay —
        // and ScreenFit keeps that true on a portrait monitor as well as a wide one.
        window.WindowState = WindowState.Maximized;
        window.Show();

        var launcher = new LauncherWindow { Owner = window };
        if (launcher.ShowDialog() != true) { window.Close(); return; }
        window.StartFromLauncher(launcher.Mode, launcher.GamePath, launcher.SportId, launcher.GameName, launcher.TemplateId);
    }

    void StartNode(NodeAgentOptions options)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _nodeAgent = new NodeAgent(options, Dispatcher);
        if (!_nodeAgent.Start())
        {
            NoticeWindow.Tell(null, "ScorePlus node could not start",
                _nodeAgent.Error ?? "The node port is not available.", warning: true);
            Shutdown();
            return;
        }
        if (!options.Headless) _nodeAgent.ShowOutput(options.Fullscreen);
    }

    static void HandleWindowKey(object sender, KeyEventArgs e)
    {
        if (sender is not Window window || e.Handled) return;
        if (e.Key == Key.Escape && WindowFullscreen.IsFullscreen(window))
        {
            WindowFullscreen.Exit(window);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.F11) return;
        // F11 on the console, a detached panel or the audience output all mean real fullscreen:
        // no title bar, no frame and no taskbar. The old maximize toggle made a maximized console
        // look like it had been returned to a window at the side of the screen.
        WindowFullscreen.Toggle(window);
        e.Handled = true;
    }

    /// <summary>
    /// A wheel over a closed picker should scroll the surrounding panel, not change its value. The
    /// panel is scrolled directly: forwarding a synthetic event was occasionally dropped when a
    /// property row sat at the edge of a ScrollViewer, which made the property list stop until the
    /// pointer was moved off the picker.
    /// </summary>
    void ComboBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } combo || e.Handled) return;
        e.Handled = true;
        for (var parent = VisualTreeHelper.GetParent(combo); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer scroller) continue;
            // Skip a horizontal-only strip and keep walking to the vertical property panel. This is
            // what lets a wheel over a picker in a wide row still move the editor.
            if (scroller.ScrollableHeight > 0)
            {
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta / 3.0);
                return;
            }
            if (scroller.ScrollableWidth > 0)
            {
                scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta / 3.0);
                return;
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;
        try { _nodeAgent?.Dispose(); } catch { }
        base.OnExit(e);
        // The smoke harness shares this App but creates and closes windows all run; don't terminate
        // it before its own cleanup and result reporting.
        if (SuppressStartupForSmoke) return;
        // A native codec, capture driver or audio endpoint can keep a thread alive after WPF has
        // closed every window, and Environment.Exit runs finalizers on the UI thread where one of
        // them can block forever. The operator closed ScorePlus, so terminate the process directly
        // instead of waiting for a clean runtime shutdown.
        HardExit();
    }

    /// <summary>Appends a timestamped error to <c>%LOCALAPPDATA%\ScorePlus\logs\errors.log</c>.</summary>
    static void LogCrash(Exception? error)
    {
        try
        {
            var folder = AppPaths.Combine("logs");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "errors.log"), $"{DateTimeOffset.Now:u} {error}\n\n");
        }
        catch
        {
            // Logging must never be the reason the app fails to report a problem.
        }
    }
}
