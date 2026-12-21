using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FilesCollector.Core.Presets;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Checks the bindings of <c>MainWindow.xaml</c> and <c>QuickReportWindow.xaml</c> (both bound
/// to the main view model) against the view models without starting WPF: every path must exist, and a binding that writes back (the default for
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
        ("RadioButton", "IsChecked"),
        ("Run", "Text"),
        ("ComboBox", "SelectedItem"),
        ("ComboBox", "SelectedValue"),
        ("ComboBox", "Text")
    ];

    [Theory]
    [InlineData("MainWindow.xaml", 90)]
    [InlineData("QuickReportWindow.xaml", 20)]
    public void Every_binding_path_exists_and_every_two_way_binding_can_write(string fileName, int minimumBindings)
    {
        var document = XDocument.Load(FindXaml(fileName), LoadOptions.SetLineInfo);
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

        checkedBindings.Should().BeGreaterThan(minimumBindings);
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
                case "ListView.ItemTemplate" or "ListView.ItemContainerStyle"
                    when ((string?)ancestor.Parent?.Attribute("ItemsSource") ?? string.Empty).Contains("Plan.HeaviestFiles", StringComparison.Ordinal):
                    return typeof(HeavyFileItem);
                case "ListBox.ItemTemplate":
                    return ((string?)ancestor.Parent?.Attribute("ItemsSource") ?? string.Empty).Contains("QuickReport.Lines", StringComparison.Ordinal)
                        ? typeof(QuickReportLineItem)
                        : throw new InvalidOperationException($"Unknown list: {ancestor.Parent}");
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
    [InlineData("F5", null, "RefreshCommand")]
    [InlineData("R", "Control", "OpenQuickReportCommand")]
    public void Keyboard_shortcuts_run_their_commands(string key, string? modifiers, string command)
    {
        KeyBindings("MainWindow.xaml", key, modifiers).Should().ContainSingle().Which.Attribute("Command")!.Value.Should().Be($"{{Binding {command}}}");
    }

    [Fact]
    public void Ctrl_Enter_creates_the_report_also_while_typing_in_a_multi_line_box()
    {
        // Step 22. A box that takes Enter for a new line would swallow Ctrl+Enter without its own binding.
        var document = XDocument.Load(FindXaml("MainWindow.xaml"));
        var editors = document.Descendants().Where(element => element.Name.LocalName == "TextBox"
            && (string?)element.Attribute("AcceptsReturn") == "True"
            && (string?)element.Attribute("IsReadOnly") != "True").ToList();
        editors.Should().HaveCount(3, "include patterns, exclude patterns and the prefix text");

        KeyBindings("MainWindow.xaml", "Enter", "Control").Select(element => (element.Parent!.Name.LocalName, element.Attribute("Command")!.Value))
            .Should().BeEquivalentTo(
            [
                ("Window.InputBindings", "{Binding Export.GenerateReportCommand}"),
                ("TextBox.InputBindings", "{Binding Export.GenerateReportCommand}"),
                ("TextBox.InputBindings", "{Binding Export.GenerateReportCommand}"),
                ("TextBox.InputBindings", "{Binding Export.GenerateReportCommand}")
            ]);
        editors.Should().OnlyContain(editor => editor.Elements().Any(child => child.Name.LocalName == "TextBox.InputBindings"));
    }

    [Fact]
    public void There_is_one_refresh_button_and_the_rule_panel_can_undo_and_redo()
    {
        var text = File.ReadAllText(FindXaml("MainWindow.xaml"));

        text.Should().NotContain("RefreshInventoryCommand").And.NotContain("ReloadCommand").And.NotContain("RefreshPreviewCommand").And.NotContain("History.RefreshCommand");
        System.Text.RegularExpressions.Regex.Matches(text, @"Command=""\{Binding RefreshCommand\}""").Should().HaveCount(2, "the F5 binding and the button");
        text.Should().Contain("{Binding Tree.UndoRuleChangeCommand}").And.Contain("{Binding Tree.RedoRuleChangeCommand}");
        text.Should().Contain("PreviewKeyDown=\"OnTreeViewPreviewKeyDown\"");
    }

    [Theory]
    [InlineData("C", "Control+Shift", "QuickReport.CopyToClipboardCommand")]
    [InlineData("E", "Control", "QuickReport.ExportArchiveCommand")]
    [InlineData("P", "Control+Shift", "QuickReport.ExportPdfCommand")]
    public void The_quick_report_window_has_its_own_shortcuts(string key, string? modifiers, string command)
    {
        KeyBindings("QuickReportWindow.xaml", key, modifiers).Should().ContainSingle().Which.Attribute("Command")!.Value.Should().Be($"{{Binding {command}}}");
    }

    private static readonly string[] WindowFiles = ["MainWindow.xaml", "QuickReportWindow.xaml"];

    [Fact]
    public void Every_automation_id_the_UI_tests_look_for_is_in_the_window_markup_once()
    {
        // WPF takes AutomationProperties.AutomationId, or x:Name when no id is set.
        var ids = WindowFiles
            .SelectMany(file => XDocument.Load(FindXaml(file)).Descendants())
            .SelectMany(element => element.Attributes())
            .Where(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId" || attribute.Name == Xaml + "Name")
            .Select(attribute => attribute.Value)
            .ToList();

        FilesCollector.UiTests.AutomationIds.All.Should().OnlyHaveUniqueItems()
            .And.OnlyContain(id => ids.Count(candidate => candidate == id) == 1, "a UI test finds the element by this id");
        var code = string.Concat(Directory.EnumerateFiles(Path.GetDirectoryName(FindXaml("MainWindow.xaml"))!, "*.cs").Select(File.ReadAllText));
        FilesCollector.UiTests.AutomationIds.SetInCode.Should().OnlyContain(id => code.Contains($"SetAutomationId(this, \"{id}\")", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("QuickReport.CreateReportCommand")]
    [InlineData("QuickReport.CopyToClipboardCommand")]
    [InlineData("QuickReport.ExportArchiveCommand")]
    [InlineData("QuickReport.ExportPdfCommand")]
    public void The_quick_report_window_has_a_button_for_each_export(string command)
    {
        XDocument.Load(FindXaml("QuickReportWindow.xaml")).Descendants()
            .Where(element => element.Name.LocalName == "Button" && (string?)element.Attribute("Command") == $"{{Binding {command}}}")
            .Should().ContainSingle().Which.Attribute("ToolTip").Should().NotBeNull("the button explains what it makes");
    }

    [Fact]
    public void Ctrl_Enter_creates_the_quick_report_also_while_typing_in_the_list()
    {
        // The editor takes Enter for a new line; its own binding makes sure Ctrl+Enter reaches the command.
        KeyBindings("QuickReportWindow.xaml", "Enter", "Control").Select(element => (element.Parent!.Name.LocalName, element.Attribute("Command")!.Value))
            .Should().BeEquivalentTo([("Window.InputBindings", "{Binding QuickReport.CreateReportCommand}"), ("TextBox.InputBindings", "{Binding QuickReport.CreateReportCommand}")]);
    }

    private static List<XElement> KeyBindings(string fileName, string key, string? modifiers)
    {
        return XDocument.Load(FindXaml(fileName)).Descendants().Where(element => element.Name.LocalName == "KeyBinding"
            && (string?)element.Attribute("Key") == key
            && (string?)element.Attribute("Modifiers") == modifiers).ToList();
    }

    private static string FindXaml(string fileName)
    {
        // The test assembly lies in src\FilesCollector.Presentation.Tests\bin\<configuration>\<framework>.
        var start = Path.GetDirectoryName(typeof(MainWindowBindingTests).Assembly.Location) ?? AppContext.BaseDirectory;
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "FilesCollector.App", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"{fileName} was not found above the test output folder.");
    }

    [GeneratedRegex(@"^\{Binding(?:\s+(?:Path=)?(?<path>[^,}\s=]*))?(?<settings>[^}]*(?:\}[^}]*)*)\}$")]
    private static partial Regex BindingPattern();
}
