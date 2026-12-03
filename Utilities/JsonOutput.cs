using System.Text.Encodings.Web;
using System.Text.Json;

namespace AutodeskLocalizationPilot.Utilities;

/// <summary>
/// Settings for every JSON file the framework writes: indented UTF-8 with characters such as
/// "帮助" or "ü" written as-is instead of \u escapes, so result files stay readable for every language.
/// </summary>
public static class JsonOutput
{
    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Write<T>(string path, T data) =>
        File.WriteAllText(path, JsonSerializer.Serialize(data, Indented), new System.Text.UTF8Encoding(false));
}
