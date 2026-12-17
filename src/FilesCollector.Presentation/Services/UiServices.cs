namespace FilesCollector.Presentation.Services;

/// <summary>
/// The platform services a view model needs, as one constructor argument. The WPF
/// implementations are registered by FilesCollector.App; tests pass test doubles.
/// </summary>
public sealed record UiServices(
    IDialogService Dialogs,
    IFilePickerService FilePicker,
    IShellService Shell,
    IClipboardService Clipboard,
    IUiDispatcher Dispatcher);
