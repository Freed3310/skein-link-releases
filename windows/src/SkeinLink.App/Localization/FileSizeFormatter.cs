using SkeinLink.Core.Settings;

namespace SkeinLink.App.Localization;

public static class FileSizeFormatter
{
    public static string Format(long bytes, AppLanguage language = AppLanguage.Ru)
    {
        bool ru = language == AppLanguage.Ru;
        if (bytes < 1024) return ru ? $"{bytes} Б" : $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return ru ? $"{kb:0.#} КБ" : $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return ru ? $"{mb:0.#} МБ" : $"{mb:0.#} MB";
        double gb = mb / 1024.0;
        return ru ? $"{gb:0.##} ГБ" : $"{gb:0.##} GB";
    }
}
