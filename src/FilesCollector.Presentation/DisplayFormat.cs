using FilesCollector.Presentation.Localization;

namespace FilesCollector.Presentation;

/// <summary>Formatting shared by the view models.</summary>
internal static class DisplayFormat
{
    /// <summary>"512 B", "1.5 KiB", "3.2 MiB" (numbers in the culture of Windows, units in the interface language).</summary>
    public static string Size(long sizeBytes)
    {
        return sizeBytes switch
        {
            < 1024 => UiText.SizeBytes(sizeBytes),
            < 1024 * 1024 => UiText.SizeKib(sizeBytes / 1024d),
            _ => UiText.SizeMib(sizeBytes / 1024d / 1024d)
        };
    }

    /// <summary>"~800 tokens", "~13K tokens", "~1.3M tokens" (rounded up; "~800 токенов", "~13 тыс. токенов" in Russian).</summary>
    public static string Tokens(long tokens)
    {
        return tokens switch
        {
            < 1000 => UiText.TokenCount(tokens),
            < 1_000_000 => UiText.TokensThousands((tokens + 999) / 1000),
            _ => UiText.TokensMillions(Math.Ceiling(tokens / 100_000d) / 10)
        };
    }

    /// <summary>"1 file", "12 files" ("1 файл", "3 файла", "12 файлов").</summary>
    public static string Files(int count)
    {
        return UiText.FileCount(count);
    }

    /// <summary>"1 folder", "12 folders" ("1 папка", "3 папки", "12 папок").</summary>
    public static string Folders(int count)
    {
        return UiText.FolderCount(count);
    }
}
