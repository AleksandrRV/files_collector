using System.Windows;
using FilesCollector.Core.Secrets;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App;

/// <summary>
/// Asks what to do with the files of an export that may hold secrets: leave them out, export
/// them anyway, or cancel (also Esc and closing the window).
/// </summary>
public partial class SecretsWarningWindow : Window
{
    public SecretsWarningWindow(IReadOnlyList<SecretFinding> findings, bool excludeAddsRules)
    {
        ArgumentNullException.ThrowIfNull(findings);
        InitializeComponent();
        HeadlineText.Text = findings.Count == 1
            ? "1 file may hold a secret"
            : $"{findings.Count} files may hold secrets";
        FindingsList.ItemsSource = findings;
        ExcludeNoteText.Text = excludeAddsRules
            ? "Exclude and continue: the files are left out of this export and get an \"Excluded\" rule, so later exports leave them out too (Reset local rule includes a file again; the preset changes only when you save it)."
            : "Exclude and continue: the files are left out of this export.";
    }

    /// <summary>The user's answer; <see cref="SecretsDecision.Cancel"/> until a button is pressed.</summary>
    public SecretsDecision Decision { get; private set; } = SecretsDecision.Cancel;

    private void OnExcludeClick(object sender, RoutedEventArgs e)
    {
        Decision = SecretsDecision.ExcludeAndContinue;
        DialogResult = true;
    }

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        Decision = SecretsDecision.Continue;
        DialogResult = true;
    }
}
