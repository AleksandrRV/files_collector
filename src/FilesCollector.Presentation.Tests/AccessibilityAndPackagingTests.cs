using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 23: names for screen readers, the keyboard focus ring, dialogs in the theme colors,
/// the manifest (DPI, long paths), the icon and the version information of the EXE.
/// </summary>
public sealed class AccessibilityAndPackagingTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace AssemblyV1 = "urn:schemas-microsoft-com:asm.v1";
    private static readonly XNamespace AssemblyV3 = "urn:schemas-microsoft-com:asm.v3";

    [Fact]
    public void Every_button_without_readable_text_has_a_name()
    {
        // An icon from Segoe MDL2 Assets is read out as a private-use character, or not at all.
        var problems = new List<string>();
        foreach (var (file, element) in Elements("Button", "ToggleButton", "RepeatButton"))
        {
            if (HasName(element) || element.Ancestors().Any(ancestor => ancestor.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) || ancestor.Name.LocalName == "Style"))
            {
                continue;
            }

            var content = (string?)element.Attribute("Content");
            var texts = element.Descendants(Presentation + "TextBlock")
                .Where(text => ((string?)text.Attribute("FontFamily"))?.Contains("MDL2", StringComparison.Ordinal) != true)
                .Select(text => (string?)text.Attribute("Text") ?? string.Empty)
                .Where(text => text.Any(char.IsLetter))
                .ToList();
            var readable = (content is not null && content.Count(char.IsLetter) >= 2) || texts.Count > 0;
            if (!readable)
            {
                problems.Add($"{Path.GetFileName(file)}({((System.Xml.IXmlLineInfo)element).LineNumber})");
            }
        }

        problems.Should().BeEmpty();
    }

    [Fact]
    public void Every_field_list_and_table_has_a_name()
    {
        // The label next to a field is only text on the screen; a screen reader needs the name on the field.
        var problems = Elements("TextBox", "ComboBox", "ListBox", "ListView", "DataGrid", "TreeView", "PasswordBox")
            .Where(item => !HasName(item.Element) && !item.Element.Ancestors().Any(ancestor => ancestor.Name.LocalName.EndsWith("Template", StringComparison.Ordinal)))
            .Select(item => $"{Path.GetFileName(item.File)}({((System.Xml.IXmlLineInfo)item.Element).LineNumber}) {item.Element.Name.LocalName}")
            .ToList();

        problems.Should().BeEmpty();
    }

    [Fact]
    public void The_order_of_the_keyboard_is_the_order_of_the_layout()
    {
        // TabIndex would make Tab jump around; the order of the XAML is the order on the screen.
        foreach (var file in AppFiles.Xaml())
        {
            File.ReadAllText(file).Should().NotContain("TabIndex=", Path.GetFileName(file));
        }
    }

    [Fact]
    public void Controls_that_take_the_focus_show_the_focus_ring_of_the_theme()
    {
        // The standard dotted rectangle is black: invisible in the dark theme.
        var styles = XDocument.Load(AppFiles.Find("Themes/ControlStyles.xaml")).Root!.Elements(Presentation + "Style").ToList();
        foreach (var type in new[] { "Button", "CheckBox", "ComboBox", "TabItem", "ListBoxItem" })
        {
            var style = styles.Single(element => (string?)element.Attribute("TargetType") == type && element.Attribute(AppFiles.Xaml2006 + "Key") is null);
            style.Elements(Presentation + "Setter").Should().Contain(setter => (string?)setter.Attribute("Property") == "FocusVisualStyle", type);
        }

        styles.Single(element => (string?)element.Attribute(AppFiles.Xaml2006 + "Key") == "ToggleChipStyle")
            .Elements(Presentation + "Setter").Should().Contain(setter => (string?)setter.Attribute("Property") == "FocusVisualStyle");
        File.ReadAllText(AppFiles.Find("Themes/ControlStyles.xaml")).Should().Contain("x:Name=\"FocusRing\"", "a text field shows a 2 px ring");
    }

    [Fact]
    public void A_local_item_style_keeps_the_theme()
    {
        // A local ItemContainerStyle replaces the style of the theme unless it is based on it.
        var problems = AppFiles.Xaml()
            .SelectMany(file => XDocument.Load(file, LoadOptions.SetLineInfo).Descendants()
                .Where(element => element.Name.LocalName.EndsWith(".ItemContainerStyle", StringComparison.Ordinal))
                .SelectMany(element => element.Elements(Presentation + "Style"))
                .Where(style => style.Attribute("BasedOn") is null)
                .Select(style => $"{Path.GetFileName(file)}({((System.Xml.IXmlLineInfo)style).LineNumber})"))
            .ToList();

        problems.Should().BeEmpty();
    }

    [Fact]
    public void Messages_and_questions_use_the_dialog_in_the_theme_colors()
    {
        // The standard message box stays light in the dark theme. It remains only as the fallback
        // before the main window is shown (MessageDialog) and when the themed window itself fails.
        var users = Directory.EnumerateFiles(AppFiles.Directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !AppFiles.IsBuildOutput(path) && File.ReadAllText(path).Contains("MessageBox.Show(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        users.Should().BeEquivalentTo(["MessageDialog.xaml.cs", "App.xaml.cs"]);
        var app = File.ReadAllText(AppFiles.Find("App.xaml.cs"));
        app.Split("MessageBox.Show(").Length.Should().Be(2, "App uses it once: when even the themed dialog fails");
        File.ReadAllText(AppFiles.Find("Services/WpfDialogService.cs")).Should().Contain("MessageDialog.Show(").And.NotContain("MessageBox");
    }

    [Fact]
    public void Item20_the_name_dialog_takes_every_color_from_the_theme()
    {
        // Audit item 20: the dialog for a name stayed light in the dark theme. It is built in
        // code, so it must follow the theme through resource references, like the XAML windows.
        var code = File.ReadAllText(AppFiles.Find("TextInputDialog.cs"));

        code.Should().Contain("SetResourceReference(BackgroundProperty, \"AppBackgroundBrush\")")
            .And.Contain("SetResourceReference(TextBlock.ForegroundProperty, \"TextPrimaryBrush\")");
        code.Should().NotContain("Brushes.").And.NotContain("Colors.").And.NotContain("new SolidColorBrush", "a fixed color would not follow the theme");
    }

    [Fact]
    public void The_manifest_makes_the_program_sharp_at_every_scale_and_allows_long_paths()
    {
        var manifest = XDocument.Load(AppFiles.Find("app.manifest"));
        var settings = manifest.Root!.Element(AssemblyV3 + "application")!.Element(AssemblyV3 + "windowsSettings")!;

        settings.Elements().Single(element => element.Name.LocalName == "dpiAwareness").Value.Should().StartWith("PerMonitorV2");
        settings.Elements().Single(element => element.Name.LocalName == "dpiAware").Value.Should().Be("true/pm");
        settings.Elements().Single(element => element.Name.LocalName == "longPathAware").Value.Should().Be("true");
        manifest.Descendants().Should().Contain(element => element.Name.LocalName == "supportedOS" && (string?)element.Attribute("Id") == "{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}", "Windows 10 and 11");
        manifest.Descendants(AssemblyV1 + "assemblyIdentity").Should().Contain(element => (string?)element.Attribute("name") == "Microsoft.Windows.Common-Controls" && (string?)element.Attribute("version") == "6.0.0.0");
        manifest.Descendants().Should().Contain(element => element.Name.LocalName == "requestedExecutionLevel" && (string?)element.Attribute("level") == "asInvoker");
    }

    [Fact]
    public void The_EXE_has_an_icon_with_every_size_Windows_shows()
    {
        var project = XDocument.Load(AppFiles.Find("FilesCollector.App.csproj"));
        var iconName = project.Descendants("ApplicationIcon").Single().Value;
        var icon = File.ReadAllBytes(AppFiles.Find(iconName));

        BitConverter.ToUInt16(icon, 0).Should().Be(0, "an ICO file starts with 0");
        BitConverter.ToUInt16(icon, 2).Should().Be(1, "type 1 is an icon");
        var count = BitConverter.ToUInt16(icon, 4);
        var sizes = new List<int>();
        for (var index = 0; index < count; index++)
        {
            var entry = 6 + index * 16;
            var width = icon[entry] == 0 ? 256 : icon[entry];
            var height = icon[entry + 1] == 0 ? 256 : icon[entry + 1];
            width.Should().Be(height);
            BitConverter.ToUInt16(icon, entry + 6).Should().Be(32, "32-bit color with transparency");
            var length = BitConverter.ToInt32(icon, entry + 8);
            var offset = BitConverter.ToInt32(icon, entry + 12);
            (offset + length).Should().BeLessThanOrEqualTo(icon.Length);
            sizes.Add(width);
        }

        // Small icons (title bar, taskbar at 100–200 %), Explorer views and the large tile.
        sizes.Should().Contain([16, 20, 24, 32, 40, 48, 64, 256]);
    }

    [Fact]
    public void The_EXE_and_the_libraries_carry_version_information()
    {
        var props = XDocument.Load(Path.Combine(AppFiles.Directory, "..", "Directory.Build.props"));
        string Property(string name) => props.Descendants(name).Single().Value;

        Property("Version").Should().MatchRegex(@"^\d+\.\d+\.\d+$");
        Property("Product").Should().Be("Files Collector");
        Property("Company").Should().NotBeNullOrWhiteSpace();
        Property("Copyright").Should().Contain("©");
        var project = XDocument.Load(AppFiles.Find("FilesCollector.App.csproj"));
        project.Descendants("AssemblyTitle").Single().Value.Should().Be("Files Collector", "the file description in the properties of the EXE");
        project.Descendants("Description").Single().Value.Should().NotBeNullOrWhiteSpace();
    }

    private static bool HasName(XElement element)
    {
        return element.Attributes().Any(attribute => attribute.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy");
    }

    private static IEnumerable<(string File, XElement Element)> Elements(params string[] names)
    {
        foreach (var file in AppFiles.Xaml())
        {
            foreach (var element in XDocument.Load(file, LoadOptions.SetLineInfo).Descendants().Where(element => names.Contains(element.Name.LocalName)))
            {
                yield return (file, element);
            }
        }
    }
}
