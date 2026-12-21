using System.Windows;
using System.Windows.Interop;
using FilesCollector.Presentation;
using Microsoft.Win32;

namespace FilesCollector.App;

/// <summary>
/// The palette of every window: light, dark or the Windows high contrast colors. The user's
/// choice (follow Windows, light, dark) is kept in <c>theme.txt</c> in the data folder.
/// </summary>
/// <remarks>
/// While the choice is "follow Windows", a change of the Windows app theme switches the
/// palette at once; turning high contrast on or off, or changing its colors, too. Title bars
/// follow the palette on Windows 10 1809 and later (see <see cref="ThemeSelection.DarkTitleBarAttribute"/>);
/// on earlier builds they stay light. Called on the UI thread.
/// </remarks>
public static class ThemeManager
{
    private const string LightSource = "Themes/Colors.Light.xaml";
    private const string DarkSource = "Themes/Colors.Dark.xaml";
    private const string HighContrastSource = "Themes/Colors.HighContrast.xaml";
    private const string ThemeFileName = "theme.txt";

    private const int WmSysColorChange = 0x0015;
    private const int WmSettingChange = 0x001A;
    private const int WmThemeChanged = 0x031A;

    private static string? _storageDirectory;
    private static bool _isInitialized;

    /// <summary>What the user chose.</summary>
    public static ThemePreference Preference { get; private set; }

    /// <summary>The palette shown now.</summary>
    public static ThemeVariant Current { get; private set; }

    public static bool IsDark => Current == ThemeVariant.Dark;

    /// <summary>Raised after the palette or the choice changed.</summary>
    public static event EventHandler? ThemeChanged;

    /// <summary>Reads the saved choice and shows its palette; every window opened later gets the matching title bar.</summary>
    public static void Initialize(string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);

        _storageDirectory = storageDirectory;
        Preference = ThemeSelection.Parse(ReadSavedTheme());
        if (!_isInitialized)
        {
            _isInitialized = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) => ApplyTitleBar((Window)sender)));
            SystemParameters.StaticPropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SystemParameters.HighContrast))
                {
                    Refresh(reloadAlways: true);
                }
            };
        }

        Apply(Resolve(), force: true);
    }

    /// <summary>Remembers <paramref name="preference"/> and shows its palette.</summary>
    public static void SetPreference(ThemePreference preference)
    {
        Preference = preference;
        WriteSavedTheme(ThemeSelection.Format(preference));
        Apply(Resolve(), force: false);
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Listens to the Windows messages about theme and color changes on <paramref name="window"/>
    /// (the main window, once its handle exists).
    /// </summary>
    public static void WatchSystemChanges(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (PresentationSource.FromVisual(window) is HwndSource source)
        {
            source.AddHook(OnWindowMessage);
        }
    }

    private static IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case WmSettingChange when IsImmersiveColorSetChange(lParam):
            case WmThemeChanged:
                Refresh(reloadAlways: false);
                break;
            case WmSysColorChange:
                // New high contrast colors: the dictionary reads them when it is loaded.
                Refresh(reloadAlways: Current == ThemeVariant.HighContrast);
                break;
        }

        return IntPtr.Zero;
    }

    private static bool IsImmersiveColorSetChange(IntPtr lParam)
    {
        try
        {
            return lParam != IntPtr.Zero && System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet";
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void Refresh(bool reloadAlways)
    {
        var resolved = Resolve();
        if (reloadAlways || resolved != Current)
        {
            Apply(resolved, force: true);
            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    private static ThemeVariant Resolve()
    {
        return ThemeSelection.Resolve(Preference, ThemeSelection.AppsUseDarkTheme(ReadAppsUseLightTheme()), SystemParameters.HighContrast);
    }

    private static void Apply(ThemeVariant variant, bool force)
    {
        if (!force && variant == Current)
        {
            return;
        }

        Current = variant;
        if (Application.Current is null)
        {
            return;
        }

        var dictionary = new ResourceDictionary
        {
            Source = new Uri(variant switch
            {
                ThemeVariant.Dark => DarkSource,
                ThemeVariant.HighContrast => HighContrastSource,
                _ => LightSource
            }, UriKind.Relative)
        };
        var mergedDictionaries = Application.Current.Resources.MergedDictionaries;
        var replaced = false;
        for (var index = 0; index < mergedDictionaries.Count; index++)
        {
            var source = mergedDictionaries[index].Source?.OriginalString;
            if (source is not null && source.Contains("Colors.", StringComparison.OrdinalIgnoreCase))
            {
                mergedDictionaries[index] = dictionary;
                replaced = true;
                break;
            }
        }

        if (!replaced)
        {
            mergedDictionaries.Insert(0, dictionary);
        }

        foreach (Window window in Application.Current.Windows)
        {
            ApplyTitleBar(window);
        }
    }

    /// <summary>
    /// A dark title bar for the dark palette, where Windows offers one (light for the light
    /// palette and high contrast, whose title bar Windows draws itself); failures leave the
    /// title bar as it is.
    /// </summary>
    private static void ApplyTitleBar(Window window)
    {
        var attribute = ThemeSelection.DarkTitleBarAttribute(Environment.OSVersion.Version);
        var handle = new WindowInteropHelper(window).Handle;
        if (attribute == 0 || handle == IntPtr.Zero)
        {
            return;
        }

        var useDark = Current == ThemeVariant.Dark ? 1 : 0;
        _ = NativeMethods.DwmSetWindowAttribute(handle, attribute, ref useDark, sizeof(int));
    }

    private static object? ReadAppsUseLightTheme()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ReadSavedTheme()
    {
        try
        {
            if (_storageDirectory is null)
            {
                return null;
            }

            var path = Path.Combine(_storageDirectory, ThemeFileName);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteSavedTheme(string value)
    {
        try
        {
            if (_storageDirectory is null)
            {
                return;
            }

            Directory.CreateDirectory(_storageDirectory);
            File.WriteAllText(Path.Combine(_storageDirectory, ThemeFileName), value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The theme preference is cosmetic; failing to persist it must not break the app.
        }
    }
}
