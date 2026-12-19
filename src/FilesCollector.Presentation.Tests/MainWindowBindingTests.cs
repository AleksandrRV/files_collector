using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FilesCollector.Core.Presets;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Checks the bindings of <c>MainWindow.xaml</c> against the view models without starting
/// WPF: every path must exist, and a binding that writes back (the default for
/// <c>TextBox.Text</c>, <c>CheckBox.IsChecked</c>, the selection of a combo box and an
/// editable grid column) must target a property with a public setter. WPF reports either
/// mistake only at run time; a read-only target even stops the window from opening.
/// </summary>
public sealed partial class MainWindowBindingTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Targets whose binding is two-way unless it says otherwise.</summary>
    private static readonly HashSet<(string Element, string Property)> TwoWayTargets =
    [
        ("TextBox", "Text"),
        ("CheckBox", "IsChecked"),
        ("ToggleButton", "IsChecked"),
        ("ComboBox", "SelectedItem"),
        ("ComboBox", "SelectedValue"),
        ("ComboBox", "Text")
    ];

    [Fact]
    public void Every_binding_path_exists_and_every_two_way_binding_can_write()
    {
        var document = XDocument.Load(FindMainWindowXaml(), LoadOptions.SetLineInfo);
        var problems = new List<string>();
        var checkedBindings = 0;
        foreach (var element in document.Descendants())
        {
            foreach (var attribute in element.Attributes())
            {
                var match = BindingPattern().Match(attribute.Value);
                if (!match.Success)
                {
                    continue;
                }

                var path = match.Groups["path"].Value;
                var settings = match.Groups["settings"].Value;
                if (path.Length == 0 || path.StartsWith('(') || attribute.Value.Contains("ElementName=", StringComparison.Ordinal))
                {
                    // The whole data item, an attached property or another element: no view model path.
                    continue;
                }

                var context = settings.Contains("RelativeSource", StringComparison.Ordinal) && path.StartsWith("DataContext.", StringComparison.Ordinal)
                    ? typeof(MainWindowViewModel)
                    : GetDataContext(element);
                if (path.StartsWith("DataContext.", StringComparison.Ordinal))
                {
                    path = path["DataContext.".Length..];
                }

                checkedBindings++;
                var line = $"line {((System.Xml.IXmlLineInfo)element).LineNumber}: {element.Name.LocalName}.{attribute.Name.LocalName} = {{Binding {path}}}";
                var property = Resolve(context, path);
                if (property is null)
                {
                    problems.Add($"{line}: {context.Name} has no property '{path}'");
                }
                else if (WritesBack(element, attribute.Name.LocalName, settings) && property.SetMethod is not { IsPublic: true })
                {
                    problems.Add($"{line}: two-way binding to the read-only {context.Name}.{path}; add Mode=OneWay");
                }
            }
        }

        checkedBindings.Should().BeGreaterThan(90);
        problems.Should().BeEmpty(string.Join(Environment.NewLine, problems));
    }

    /// <summary>The type of the data item where <paramref name="element"/> sits.</summary>
    private static Type GetDataContext(XElement element)
    {
        // A template's own attributes (ItemsSource of a HierarchicalDataTemplate) already see its item.
        foreach (var ancestor in element.AncestorsAndSelf())
        {
            switch (ancestor.Name.LocalName)
            {
                case "HierarchicalDataTemplate":
                case "TreeView.ItemContainerStyle":
                    return typeof(FileTreeNode);
                case "DataTemplate" when (string?)ancestor.Attribute(Xaml + "Key") == "PresetNameItemTemplate":
                    // Used for presets and prefix presets; both items have the same properties here.
                    return typeof(PresetListItem);
                case "DataGrid.Columns":
                case "DataGrid.RowStyle":
                    var itemsSource = (string?)ancestor.Parent?.Attribute("ItemsSource") ?? string.Empty;
                    return itemsSource switch
                    {
                        _ when itemsSource.Contains("Formats.Items", StringComparison.Ordinal) => typeof(ExtensionRuleItem),
                        _ when itemsSource.Contains("Search.Results", StringComparison.Ordinal) => typeof(SearchResultItem),
                        _ => typeof(ReportHistoryItem)
                    };
            }
        }

        return typeof(MainWindowViewModel);
    }

    private static bool WritesBack(XElement element, string property, string settings)
    {
        if (settings.Contains("Mode=OneWay", StringComparison.Ordinal) || settings.Contains("Mode=OneTime", StringComparison.Ordinal))
        {
            return false;
        }

        if (settings.Contains("Mode=TwoWay", StringComparison.Ordinal))
        {
            return true;
        }

        if (element.Name.LocalName == "DataGridTextColumn" && property == "Binding")
        {
            // Editable unless the column or its grid is read-only.
            return (string?)element.Attribute("IsReadOnly") != "True" &&
                (string?)element.Parent?.Parent?.Attribute("IsReadOnly") != "True";
        }

        return TwoWayTargets.Contains((element.Name.LocalName, property));
    }

    private static PropertyInfo? Resolve(Type type, string path)
    {
        PropertyInfo? property = null;
        foreach (var part in path.Split('.'))
        {
            property = type.GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
            if (property is null)
            {
                return null;
            }

            type = property.PropertyType;
        }

        return property;
    }

    [Theory]
    [InlineData("C", "Control+Shift", "Export.CopyReportToClipboardCommand")]
    [InlineData("P", "Control+Shift", "Export.ExportPdfCommand")]
    [InlineData("E", "Control", "Export.ExportArchiveCommand")]
    [InlineData("S", "Control", "Presets.SaveCommand")]
    [InlineData("S", "Control+Shift", "Presets.SaveAsCommand")]
    [InlineData("F5", null, "ReloadCommand")]
    public void Keyboard_shortcuts_run_their_commands(string key, string? modifiers, string command)
    {
        var document = XDocument.Load(FindMainWindowXaml());

        var bindings = document.Descendants().Where(element => element.Name.LocalName == "KeyBinding"
            && (string?)element.Attribute("Key") == key
            && (string?)element.Attribute("Modifiers") == modifiers);

        bindings.Should().ContainSingle().Which.Attribute("Command")!.Value.Should().Be($"{{Binding {command}}}");
    }

    private static string FindMainWindowXaml()
    {
        // The test assembly lies in src\FilesCollector.Presentation.Tests\bin\<configuration>\<framework>.
        var start = Path.GetDirectoryName(typeof(MainWindowBindingTests).Assembly.Location) ?? AppContext.BaseDirectory;
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "FilesCollector.App", "MainWindow.xaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("MainWindow.xaml was not found above the test output folder.");
    }

    [GeneratedRegex(@"^\{Binding(?:\s+(?:Path=)?(?<path>[^,}\s=]*))?(?<settings>[^}]*(?:\}[^}]*)*)\}$")]
    private static partial Regex BindingPattern();
}
