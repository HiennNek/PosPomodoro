using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PosturePomodoro.Agent.Services;

namespace PosturePomodoro.Agent;

public partial class App : Application
{
    private const string SingleInstanceMutex = @"Local\PosturePomodoro.Agent.v1";
    private const string ShowWindowEvent = @"Local\PosturePomodoro.Agent.ShowWindow.v1";
    private const string ShowSetupEvent = @"Local\PosturePomodoro.Agent.ShowSetup.v1";

    private Mutex? _singleInstance;
    private EventWaitHandle? _showWindow;
    private EventWaitHandle? _showSetup;
    private Thread? _showWindowThread;
    private Thread? _showSetupThread;
    private ShellWindow? _shell;
    private AgentHost? _host;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // The Guardian starts the agent silently at logon and after a crash.
        // A manual launch (double-click) opens the window so the app is
        // discoverable even when the tray icon sits in the overflow area.
        var commandLine = Environment.GetCommandLineArgs();
        var background = commandLine.Any(arg => string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase));
        var setupPending = FirstRunService.IsPending();

        _singleInstance = new Mutex(initiallyOwned: true, SingleInstanceMutex, out var created);
        if (!created)
        {
            // Already running: a manual launch asks the running instance to
            // show the right window instead of starting a second copy.
            if (!background)
            {
                if (setupPending)
                {
                    RequestShowSetup();
                }
                else
                {
                    RequestShowWindow();
                }
            }

            Exit();
            return;
        }

        try
        {
            _shell = new ShellWindow();
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            _host = new AgentHost(dispatcher, showWindowOnStart: !background && !setupPending);
            _host.Start();

            if (setupPending)
            {
                _host.ShowSetup();
            }

            _showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEvent);
            _showWindowThread = new Thread(ListenForShowRequests)
            {
                IsBackground = true,
                Name = "ShowWindowListener"
            };
            _showWindowThread.Start();

            _showSetup = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSetupEvent);
            _showSetupThread = new Thread(ListenForSetupRequests)
            {
                IsBackground = true,
                Name = "ShowSetupListener"
            };
            _showSetupThread.Start();
        }
        catch (Exception ex)
        {
            AgentLog.Error("Agent startup failed.", ex);
            Exit();
        }
    }

    private static void RequestShowWindow() => Signal(ShowWindowEvent);

    private static void RequestShowSetup() => Signal(ShowSetupEvent);

    private static void Signal(string name)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            AgentLog.Warn($"Could not signal the running agent: {ex.Message}");
        }
    }

    private void ListenForShowRequests()
    {
        try
        {
            while (_showWindow?.WaitOne() == true)
            {
                _host?.ShowSettings();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ListenForSetupRequests()
    {
        try
        {
            while (_showSetup?.WaitOne() == true)
            {
                _host?.ShowSetup();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        AgentLog.Error("Unhandled UI exception.", e.Exception);
    }
}
