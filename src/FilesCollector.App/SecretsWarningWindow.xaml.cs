using System.Windows;
using FilesCollector.Core.Secrets;
using FilesCollector.Presentation.Localization;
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
            ? UiText.OneFileMayHoldSecret
            : UiText.FilesMayHoldSecrets(findings.Count);
        FindingsList.ItemsSource = findings;
        ExcludeNoteText.Text = excludeAddsRules
            ? UiText.ExcludeAndContinueWithRule
            : UiText.ExcludeAndContinueNote;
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
