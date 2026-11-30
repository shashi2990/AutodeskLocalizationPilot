using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutodeskLocalizationPilot.Utilities;

/// <summary>
/// Which help content is expected to be localized. Books listed in <see cref="EnglishOnlyBooks"/>
/// are published in English only, so a German navigation node pointing at the English topic is by design.
/// </summary>
public sealed class LocalizationScope
{
    public List<string> EnglishOnlyBooks { get; set; } = new();

    public static LocalizationScope Load(string path) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<LocalizationScope>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip }) ?? new()
            : new();

    /// <summary>Book folder of a help topic URL: /cloudhelp/2027/ENU/&lt;book&gt;/files/... → &lt;book&gt;.</summary>
    public static string Book(string url)
    {
        var m = Regex.Match(url ?? "", @"(?i)/cloudhelp/\d{4}/[A-Z]{3}/([^/]+)/");
        return m.Success ? m.Groups[1].Value : "";
    }

    public bool IsEnglishOnly(string url)
    {
        var book = Book(url);
        return book.Length > 0 && EnglishOnlyBooks.Contains(book, StringComparer.OrdinalIgnoreCase);
    }
}
