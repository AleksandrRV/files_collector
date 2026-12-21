using System.Windows;
using System.Windows.Threading;
using FilesCollector.App.Services;
using FilesCollector.Core;
using FilesCollector.Core.Signatures;
using FilesCollector.Extractors;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.SingleInstance;
using FilesCollector.Presentation;
using FilesCollector.Presentation.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FilesCollector.App;

public partial class App : Application
{
    private readonly UnhandledExceptionPolicy _exceptionPolicy = new();
    private SingleInstanceLock? _instanceLock;
    private FileLoggerProvider? _fileLoggerProvider;
    private ServiceProvider? _serviceProvider;
    private InstanceActivationServer? _activationServer;
    private bool _isShowingError;

    /// <summary>
    /// Set when the application shuts down because of an unrecoverable error; the main
    /// window then closes without asking about unsaved changes.
    /// </summary>
    public static bool IsFatalShutdown { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var executablePath = Environment.ProcessPath ?? throw new InvalidOperationException("The process path could not be determined.");
            var appPaths = new AppPaths(executablePath);

            // Before anything opens files in the data directory: a second instance only shows
            // the window of the first one and exits.
            var identity = SingleInstanceIdentity.ForDataDirectory(appPaths.LocalDataDirectory);
            var instance = SingleInstanceStartup.Run(identity, SingleInstanceStartup.DefaultActivationTimeout, AllowForegroundActivation);
            if (instance.Role != SingleInstanceRole.Primary)
            {
                ShowOtherInstanceProblem(instance.Role);
                Shutdown(instance.Role == SingleInstanceRole.ActivatedExisting ? 0 : 1);
                return;
            }

            _instanceLock = instance.Lock;
            _fileLoggerProvider = new FileLoggerProvider(appPaths.LogsDirectory, DateTimeOffset.Now);
            _serviceProvider = ConfigureServices(executablePath, _fileLoggerProvider, Dispatcher);
            var logger = _serviceProvider.GetRequiredService<ILogger<App>>();
            ConfigureExceptionHandling(logger, _fileLoggerProvider.LogFilePath);
            LogSingleInstanceState(logger, instance);
            _activationServer = InstanceActivationServer.Start(
                identity.PipeName,
                ActivateFromAnotherInstanceAsync,
                _serviceProvider.GetRequiredService<ILogger<InstanceActivationServer>>());
            SessionEnding += OnSessionEnding;
            ThemeManager.Initialize(appPaths.LocalDataDirectory);
            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception exception)
        {
            WriteStartupFailure(exception);
            IsFatalShutdown = true;
            ShowFatalError(exception, _fileLoggerProvider?.LogFilePath);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Stop answering other instances first and release the lock last: an instance started
        // during shutdown waits, sees the lock released and starts normally.
        _activationServer?.Dispose();
        _serviceProvider?.Dispose();
        _fileLoggerProvider?.Dispose();
        _instanceLock?.Dispose();
        base.OnExit(e);
    }

    private static ServiceProvider ConfigureServices(string executablePath, FileLoggerProvider fileLoggerProvider, Dispatcher uiDispatcher)
    {
        var services = new ServiceCollection();

        services.AddFilesCollectorInfrastructure(executablePath);
        services.AddSingleton<ISignatureExtractor, CSharpSignatureExtractor>();
        services.AddSingleton<ISignatureExtractor, JavaScriptTypeScriptSignatureExtractor>();
        services.AddSingleton<ISignatureExtractor, PythonSignatureExtractor>();
        services.AddSingleton<ISignatureExtractor, StructuredDataSignatureExtractor>();
        services.AddLogging(builder => builder.AddProvider(fileLoggerProvider));

        // Platform services used by the view models (FilesCollector.Presentation knows only the interfaces).
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<IFilePickerService, WpfFilePickerService>();
        services.AddSingleton<IShellService, WpfShellService>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<IUiDispatcher>(new WpfUiDispatcher(uiDispatcher));
        services.AddSingleton<UiServices>();

        services.AddFilesCollectorPresentation();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static void AllowForegroundActivation(int processId)
    {
        // This process was just started by the user and may take the foreground; the running
        // instance may not, unless the right is passed on to it.
        _ = NativeMethods.AllowSetForegroundWindow(processId);
    }

    private static void ShowOtherInstanceProblem(SingleInstanceRole role)
    {
        if (role == SingleInstanceRole.ActivatedExisting)
        {
            return;
        }

        var message = role == SingleInstanceRole.ExistingNotResponding
            ? $"Files Collector is already running but is not responding.{Environment.NewLine}{Environment.NewLine}Wait until it finishes the current operation and try again, or close it in Task Manager."
            : $"Files Collector is already running, but its window could not be shown.{Environment.NewLine}{Environment.NewLine}Switch to it using the taskbar.";
        // No window is shown yet: this is the standard message box (see MessageDialog.Show).
        MessageDialog.Show("Files Collector", message, MessageDialogButtons.Ok, DialogSeverity.Warning);
    }

    private static void LogSingleInstanceState(ILogger<App> logger, SingleInstanceStartupResult instance)
    {
        if (instance.LockError is not null)
        {
            logger.LogWarning(instance.LockError, "The single-instance check is unavailable; the program started without it.");
        }
        else if (instance.Lock?.PreviousOwnerTerminated == true)
        {
            logger.LogWarning("The previous instance ended unexpectedly.");
        }
    }

    private async Task ActivateFromAnotherInstanceAsync(CancellationToken cancellationToken)
    {
        // Called on a thread-pool thread by the activation server. If the UI thread is busy for
        // too long, the token cancels the queued operation and the other instance reports that
        // this one is not responding.
        var activated = await Dispatcher.InvokeAsync(ActivateMainWindow, DispatcherPriority.Normal, cancellationToken).Task.ConfigureAwait(false);
        if (!activated)
        {
            throw new InvalidOperationException("The main window is not available.");
        }
    }

    private bool ActivateMainWindow()
    {
        if (MainWindow is not FilesCollector.App.MainWindow mainWindow)
        {
            return false;
        }

        try
        {
            MainWindowActivator.Activate(mainWindow);
            return true;
        }
        catch (InvalidOperationException exception)
        {
            // For example, the window is closing.
            _serviceProvider?.GetService<ILogger<App>>()?.LogWarning(exception, "The main window could not be shown.");
            return false;
        }
    }

    private void ConfigureExceptionHandling(ILogger<App> logger, string? logFilePath)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            var action = _exceptionPolicy.Decide(args.Exception);
            logger.LogCritical(args.Exception, "An unhandled UI exception occurred; action: {Action}.", action);

            if (action == UnhandledExceptionAction.Shutdown)
            {
                IsFatalShutdown = true;
                ShowFatalError(args.Exception, logFilePath);
                Shutdown(-1);
                return;
            }

            // A second exception while the dialog is open (for example from a timer) is
            // logged only; nested message boxes would pile up.
            if (_isShowingError)
            {
                return;
            }

            _isShowingError = true;
            try
            {
                ShowRecoverableError(args.Exception, logFilePath);
            }
            finally
            {
                _isShowingError = false;
            }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            // Exceptions on non-UI threads terminate the process; only logging is possible.
            var exception = args.ExceptionObject as Exception ?? new InvalidOperationException("An unknown unhandled exception occurred.");
            logger.LogCritical(exception, "An unhandled application-domain exception occurred (terminating: {IsTerminating}).", args.IsTerminating);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger.LogError(args.Exception, "An unobserved task exception occurred.");
            args.SetObserved();
        };
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows is logging off or shutting down. The windows are then closed by
        // Application.Shutdown, where Cancel in Closing is ignored, so unsaved changes are
        // handled here (the window remembers the answer and does not ask again).
        if (MainWindow is FilesCollector.App.MainWindow mainWindow && !mainWindow.ConfirmClose())
        {
            e.Cancel = true;
        }
    }

    private static void ShowRecoverableError(Exception exception, string? logFilePath)
    {
        var logHint = logFilePath is null
            ? "The log file could not be opened, so the details were not saved."
            : $"Details were written to the log:{Environment.NewLine}{logFilePath}";
        MessageDialog.Show(
            "Files Collector",
            $"An unexpected error occurred. The last operation may not have completed, but the application keeps running.{Environment.NewLine}{Environment.NewLine}{exception.Message}{Environment.NewLine}{Environment.NewLine}{logHint}",
            MessageDialogButtons.Ok,
            DialogSeverity.Warning);
    }

    private static void WriteStartupFailure(Exception exception)
    {
        try
        {
            var executablePath = Environment.ProcessPath ?? throw new InvalidOperationException("The process path could not be determined.");
            var applicationDirectory = Path.GetDirectoryName(executablePath) ?? throw new InvalidOperationException("The application directory could not be determined.");
            var portableDataDirectory = Path.Combine(applicationDirectory, "outputs", "app-data", "logs");
            var localDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FilesCollector", "logs");
            var logsDirectory = File.Exists(Path.Combine(applicationDirectory, "portable.mode")) ? portableDataDirectory : localDataDirectory;
            Directory.CreateDirectory(logsDirectory);
            var path = Path.Combine(logsDirectory, $"files-collector-startup-{DateTimeOffset.Now:yyyy-MM-dd}.log");
            File.AppendAllText(path, $"{DateTimeOffset.Now:O}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
        }
    }

    private static void ShowFatalError(Exception exception, string? logFilePath)
    {
        var logHint = logFilePath is null
            ? "Details were written to the log when possible."
            : $"Details were written to the log:{Environment.NewLine}{logFilePath}";
        var message = $"The application could not continue and will close.{Environment.NewLine}{Environment.NewLine}{exception.Message}{Environment.NewLine}{Environment.NewLine}{logHint}";
        try
        {
            MessageDialog.Show("Files Collector", message, MessageDialogButtons.Ok, DialogSeverity.Error);
        }
        catch (Exception)
        {
            // The themed window itself failed (for example, its resources): the standard box always works.
            MessageBox.Show(message, "Files Collector", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
