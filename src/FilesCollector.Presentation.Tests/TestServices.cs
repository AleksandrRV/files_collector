using System.Diagnostics.CodeAnalysis;
using FilesCollector.Presentation.Services;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Records every message and question and answers with the configured functions. The
/// defaults are what closing the dialog would mean: no text, "Cancel", "No".
/// </summary>
public sealed class TestDialogService : IDialogService
{
    public List<(string Title, string Message, DialogSeverity Severity)> Messages { get; } = [];

    public List<(string Title, string Message)> Questions { get; } = [];

    public List<(string Title, string Prompt, string InitialValue)> Prompts { get; } = [];

    /// <summary>Answer to <see cref="Confirm"/>; receives the title and the message.</summary>
    public Func<string, string, bool> ConfirmAnswer { get; set; } = (_, _) => false;

    /// <summary>Answer to <see cref="AskToSaveChanges"/>; receives the message.</summary>
    public Func<string, UnsavedChangesDecision> SaveChangesAnswer { get; set; } = _ => UnsavedChangesDecision.Cancel;

    /// <summary>Answer to <see cref="PromptForText"/>; receives the title.</summary>
    public Func<string, string?> PromptAnswer { get; set; } = _ => null;

    public void ShowMessage(string title, string message, DialogSeverity severity = DialogSeverity.Warning)
    {
        Messages.Add((title, message, severity));
    }

    public bool Confirm(string title, string message, DialogSeverity severity = DialogSeverity.Question)
    {
        Questions.Add((title, message));
        return ConfirmAnswer(title, message);
    }

    public UnsavedChangesDecision AskToSaveChanges(string title, string message)
    {
        Questions.Add((title, message));
        return SaveChangesAnswer(message);
    }

    public string? PromptForText(string title, string prompt, string initialValue)
    {
        Prompts.Add((title, prompt, initialValue));
        return PromptAnswer(title);
    }
}

/// <summary>Answers file and folder dialogs with configured paths (<see langword="null"/>: cancelled).</summary>
public sealed class TestFilePickerService : IFilePickerService
{
    public List<string> Titles { get; } = [];

    public string? Folder { get; set; }

    public string? FileToOpen { get; set; }

    public string? FileToSave { get; set; }

    public string? PickFolder(string title, string? initialDirectory)
    {
        Titles.Add(title);
        return Folder;
    }

    public string? PickFileToOpen(string title, IReadOnlyList<FileTypeFilter> filters, string? initialDirectory = null, string? initialFileName = null)
    {
        Titles.Add(title);
        return FileToOpen;
    }

    public string? PickFileToSave(string title, IReadOnlyList<FileTypeFilter> filters, string suggestedFileName)
    {
        Titles.Add(title);
        return FileToSave;
    }
}

/// <summary>Records the paths that would be opened.</summary>
public sealed class TestShellService : IShellService
{
    public List<string> Opened { get; } = [];

    /// <summary>Error to return instead of opening; <see langword="null"/> opens successfully.</summary>
    public string? Error { get; set; }

    public bool TryOpen(string path, [NotNullWhen(false)] out string? error)
    {
        error = Error;
        if (error is not null)
        {
            return false;
        }

        Opened.Add(path);
        return true;
    }
}

/// <summary>A clipboard that can be busy: always (<see cref="IsAvailable"/>) or for the next attempts (<see cref="BusyAttempts"/>).</summary>
public sealed class TestClipboardService : IClipboardService
{
    public string? Text { get; private set; }

    /// <summary>False simulates a clipboard held by another program for too long.</summary>
    public bool IsAvailable { get; set; } = true;

    /// <summary>The number of next attempts that find the clipboard busy.</summary>
    public int BusyAttempts { get; set; }

    /// <summary>Every attempt, successful or not.</summary>
    public int Attempts { get; private set; }

    /// <summary>The threads the attempts ran on (the clipboard belongs to the UI thread).</summary>
    public List<int> AttemptThreadIds { get; } = [];

    public bool TrySetText(string text)
    {
        Attempts++;
        AttemptThreadIds.Add(Environment.CurrentManagedThreadId);
        if (!IsAvailable)
        {
            return false;
        }

        if (BusyAttempts > 0)
        {
            BusyAttempts--;
            return false;
        }

        Text = text;
        return true;
    }
}

/// <summary>Posts into the queue of the test's synchronization context, so callbacks run when the test drains it.</summary>
public sealed class TestUiDispatcher : IUiDispatcher
{
    private readonly SynchronizationContext _context;

    public TestUiDispatcher(SynchronizationContext context)
    {
        _context = context;
    }

    public void Post(Action action)
    {
        _context.Post(_ => action(), null);
    }
}
