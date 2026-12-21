using System.Diagnostics;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Settings;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Presets;
using FilesCollector.Infrastructure.Settings;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilesCollector.UiTests;

/// <summary>
/// One run of the real application for a test. A private copy of the build output runs in
/// portable mode, so its settings, presets, outputs and single-instance lock are its own: an
/// installed or running Files Collector is not touched. The copy opens the sample project
/// through its default preset, in the language and theme the test asks for.
/// </summary>
internal sealed class AppSession : IDisposable
{
    public const string ExecutableName = "FilesCollector.App.exe";

    /// <summary>How long the window may take to open and read the folder.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long one step (a search, a check, an export) may take.</summary>
    public static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    private readonly string _workDirectory;
    private readonly Application _application;
    private readonly UIA3Automation _automation;
    private readonly string _screenshotSuffix;

    private AppSession(string workDirectory, AppPaths paths, string projectRoot, Application application, UIA3Automation automation, Window mainWindow, string screenshotSuffix)
    {
        _workDirectory = workDirectory;
        Paths = paths;
        ProjectRoot = projectRoot;
        _application = application;
        _automation = automation;
        MainWindow = mainWindow;
        _screenshotSuffix = screenshotSuffix;
    }

    /// <summary>The folders of the copy under test (outputs, data, logs).</summary>
    public AppPaths Paths { get; }

    /// <summary>The sample project the application opened.</summary>
    public string ProjectRoot { get; }

    public Window MainWindow { get; }

    /// <summary>
    /// Copies the application, prepares its data folder and starts it.
    /// </summary>
    /// <param name="language">The interface language: <c>en</c> or <c>ru</c>.</param>
    /// <param name="theme">The theme: <c>light</c> or <c>dark</c>.</param>
    public static AppSession Start(string language = "en", string theme = "light")
    {
        var source = UiTestPaths.AppOutputDirectory;
        if (!File.Exists(Path.Combine(source, ExecutableName)))
        {
            throw new FileNotFoundException($"{ExecutableName} was not found in {source}. Build the application first (run-ui-tests.bat does).");
        }

        var workDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorUiTests", Guid.NewGuid().ToString("N"));
        var appDirectory = Path.Combine(workDirectory, "app");
        CopyDirectory(source, appDirectory);
        File.WriteAllText(Path.Combine(appDirectory, "portable.mode"), string.Empty);
        var projectRoot = SampleProject.Create(workDirectory);
        var paths = new AppPaths(Path.Combine(appDirectory, ExecutableName));
        PrepareData(paths, projectRoot, language, theme);

        var application = Application.Launch(new ProcessStartInfo(paths.ExecutablePath)
        {
            WorkingDirectory = appDirectory,
            UseShellExecute = false
        });
        var automation = new UIA3Automation();
        try
        {
            var mainWindow = application.GetMainWindow(automation, StartTimeout)
                ?? throw new TimeoutException($"The main window did not open within {StartTimeout.TotalSeconds} s.");
            var session = new AppSession(workDirectory, paths, projectRoot, application, automation, mainWindow, $"{language}-{theme}");
            session.ArrangeWindow();
            return session;
        }
        catch
        {
            KillQuietly(application);
            automation.Dispose();
            application.Dispose();
            throw;
        }
    }

    /// <summary>Waits until the folder is read and the plan is ready (the export buttons are enabled).</summary>
    public void WaitUntilReady()
    {
        var createReport = Find(AutomationIds.CreateReportButton);
        WaitUntil(() => createReport.IsEnabled, "the folder is read and the report can be created", StartTimeout);
    }

    /// <summary>The element with <paramref name="automationId"/> in the main window, once it is shown.</summary>
    public AutomationElement Find(string automationId)
    {
        return Find(MainWindow, automationId);
    }

    /// <summary>The element with <paramref name="automationId"/> under <paramref name="scope"/>, once it is shown.</summary>
    public static AutomationElement Find(AutomationElement scope, string automationId)
    {
        AutomationElement? found = null;
        WaitUntil(() => (found = scope.FindFirstDescendant(condition => condition.ByAutomationId(automationId))) is not null, $"'{automationId}' is shown");
        return found!;
    }

    /// <summary>Presses the button <paramref name="automationId"/> of <paramref name="scope"/> once it is enabled.</summary>
    public static void Press(AutomationElement scope, string automationId)
    {
        var button = Find(scope, automationId);
        WaitUntil(() => button.IsEnabled, $"'{automationId}' is enabled");
        button.AsButton()!.Invoke();
    }

    /// <summary>Presses a button of the main window once it is enabled.</summary>
    public void Press(string automationId)
    {
        Press(MainWindow, automationId);
    }

    /// <summary>Selects the tab <paramref name="automationId"/> of the main window.</summary>
    public void SelectTab(string automationId)
    {
        Find(automationId).AsTabItem()!.Select();
    }

    /// <summary>
    /// Presses an export button and waits for the new file with <paramref name="extension"/> in
    /// the outputs folder; returns its path once it is complete.
    /// </summary>
    public string Export(AutomationElement scope, string buttonId, string extension)
    {
        var before = OutputFiles(extension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Press(scope, buttonId);
        string? created = null;
        WaitUntil(
            () => (created = OutputFiles(extension).FirstOrDefault(path => !before.Contains(path) && IsComplete(path))) is not null,
            $"a new {extension} file is in the outputs folder");
        return created!;
    }

    /// <summary>The top-level window of the application with <paramref name="automationId"/>, once it is open.</summary>
    public Window WaitForWindow(string automationId)
    {
        Window? found = null;
        WaitUntil(() => (found = FindWindow(automationId)) is not null, $"the window '{automationId}' is open");
        return found!;
    }

    /// <summary>The top-level window with <paramref name="automationId"/>, or null when it is not open.</summary>
    public Window? FindWindow(string automationId)
    {
        return _application.GetAllTopLevelWindows(_automation).FirstOrDefault(window => window.AutomationId == automationId);
    }

    /// <summary>A menu item of an open context menu of the application, by its name.</summary>
    public AutomationElement FindMenuItem(string name)
    {
        var desktop = _automation.GetDesktop();
        AutomationElement? found = null;
        WaitUntil(
            () => (found = desktop.FindFirstDescendant(condition => condition.ByProcessId(_application.ProcessId)
                .And(condition.ByControlType(ControlType.MenuItem))
                .And(condition.ByName(name)))) is not null,
            $"the menu item '{name}' is shown");
        return found!;
    }

    /// <summary>
    /// Saves a picture of <paramref name="window"/> as <c>NN-name.lang-theme.png</c> in
    /// artifacts\ui-screenshots, for the documentation.
    /// </summary>
    public string Screenshot(Window window, string name)
    {
        Directory.CreateDirectory(UiTestPaths.ScreenshotDirectory);
        var path = Path.Combine(UiTestPaths.ScreenshotDirectory, $"{name}.{_screenshotSuffix}.png");
        window.SetForeground();
        // Lets the window finish drawing (focus rings, the selection) before the picture.
        Thread.Sleep(400);
        using var image = Capture.Element(window);
        image.ToFile(path);
        return path;
    }

    /// <summary>Saves a picture of the main window (see <see cref="Screenshot(Window, string)"/>).</summary>
    public string Screenshot(string name)
    {
        return Screenshot(MainWindow, name);
    }

    /// <summary>
    /// Runs the steps of a test. When one fails, a picture of the screen and the log of the
    /// application are saved in artifacts\ui-test-results\&lt;test&gt;\ before the failure is reported.
    /// </summary>
    public void Run(string testName, Action steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        try
        {
            steps();
        }
        catch
        {
            SaveFailureDetails(testName);
            throw;
        }
    }

    /// <summary>
    /// The median brightness of what <paramref name="window"/> shows, from 0 (black) to 1
    /// (white), over a grid of points: a window in the light theme is mostly light, one in the
    /// dark theme mostly dark, whatever texts it shows.
    /// </summary>
    public static double Brightness(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.SetForeground();
        Thread.Sleep(300);
        using var image = Capture.Element(window);
        var bitmap = image.Bitmap;
        var samples = new List<double>();
        for (var row = 1; row < 16; row++)
        {
            for (var column = 1; column < 16; column++)
            {
                var pixel = bitmap.GetPixel(bitmap.Width * column / 16, bitmap.Height * row / 16);
                samples.Add(((0.2126 * pixel.R) + (0.7152 * pixel.G) + (0.0722 * pixel.B)) / 255);
            }
        }

        samples.Sort();
        return samples[samples.Count / 2];
    }

    /// <summary>The names of <paramref name="element"/> and every element inside it (the texts it shows).</summary>
    public static IReadOnlyList<string> Texts(AutomationElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [element.Name, .. element.FindAllDescendants().Select(child => child.Name)];
    }

    /// <summary>Polls <paramref name="condition"/> until it holds; a UI element that is being rebuilt meanwhile is tried again.</summary>
    public static void WaitUntil(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var limit = timeout ?? StepTimeout;
        var stopwatch = Stopwatch.StartNew();
        Exception? lastError = null;
        while (stopwatch.Elapsed < limit)
        {
            try
            {
                if (condition())
                {
                    return;
                }
            }
            catch (Exception exception) when (IsTransient(exception))
            {
                lastError = exception;
            }

            Thread.Sleep(100);
        }

        throw new TimeoutException($"Waited {limit.TotalSeconds} s until {what}.", lastError);
    }

    public void Dispose()
    {
        KillQuietly(_application);
        _automation.Dispose();
        _application.Dispose();
        DeleteQuietly(_workDirectory);
    }

    private static void PrepareData(AppPaths paths, string projectRoot, string language, string theme)
    {
        var presets = new JsonPresetRepository(paths, NullLogger<JsonPresetRepository>.Instance);
        var preset = presets.Get(PresetDefaults.DefaultPresetId) ?? throw new InvalidOperationException("The default preset was not created.");
        preset.ScanRootPath = projectRoot;
        preset.RememberScanRoot = true;
        presets.Save(preset);

        var store = new JsonAppSessionStore(paths);
        store.SetLastPresetId(PresetDefaults.DefaultPresetId);
        store.SaveSettings(AppSettings.Default with { Language = language });
        Directory.CreateDirectory(paths.LocalDataDirectory);
        File.WriteAllText(Path.Combine(paths.LocalDataDirectory, "theme.txt"), theme);
    }

    /// <summary>
    /// The same place in every run. The size stays the window's own (1080 × 700): it fits a
    /// laptop screen at 150 % scale, and the screenshots show the window as users first see it.
    /// </summary>
    private void ArrangeWindow()
    {
        WaitUntil(() => MainWindow.IsAvailable, "the main window is available");
        MainWindow.Patterns.Transform.PatternOrDefault?.Move(40, 40);
        MainWindow.SetForeground();
    }

    private IEnumerable<string> OutputFiles(string extension)
    {
        return Directory.Exists(Paths.OutputsDirectory)
            ? Directory.EnumerateFiles(Paths.OutputsDirectory).Where(path => string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
            : [];
    }

    /// <summary>Whether the file is written to the end (nobody holds it open any more).</summary>
    private static bool IsComplete(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return stream.Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void SaveFailureDetails(string testName)
    {
        var directory = Path.Combine(UiTestPaths.FailureDirectory, testName);
        try
        {
            Directory.CreateDirectory(directory);
            using (var screen = Capture.MainScreen())
            {
                screen.ToFile(Path.Combine(directory, "screen.png"));
            }

            if (Directory.Exists(Paths.LogsDirectory))
            {
                CopyDirectory(Paths.LogsDirectory, Path.Combine(directory, "logs"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            // The failure of the test is what matters; missing details are not a second failure.
            File.AppendAllText(Path.Combine(directory, "details-missing.txt"), exception + Environment.NewLine);
        }
    }

    private static bool IsTransient(Exception exception)
    {
        // An element can disappear between finding and reading it while WPF rebuilds a list.
        return exception is System.Runtime.InteropServices.COMException or InvalidOperationException or IOException
            || exception.GetType().Namespace == "FlaUI.Core.Exceptions";
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static void KillQuietly(Application application)
    {
        try
        {
            if (!application.HasExited)
            {
                application.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // The process is gone already.
        }
    }

    private static void DeleteQuietly(string directory)
    {
        // The killed process may hold its files for a moment.
        for (var attempt = 0; attempt < 10 && Directory.Exists(directory); attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }
}
