using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;
using NUnit.Framework.Internal;

namespace AutodeskLocalizationPilot.Tests;

/// <summary>
/// Supplies one <see cref="LocalizationPilotTests"/> fixture per target language in languages.json.
/// LANGUAGES=DEU,ITA (or "all") selects which ones run; by default all Enabled languages run.
/// </summary>
public static class LanguageMatrix
{
    private static readonly Lazy<LanguageSettings> settings = new(() =>
        LanguageSettings.Load(Path.Combine(AppContext.BaseDirectory, "languages.json")));

    public static LanguageSettings Settings => settings.Value;

    /// <summary>One timestamp per test run, so every language's output lands in the same run folder.</summary>
    public static string RunStamp { get; } = DateTime.Now.ToString("yyyyMMdd-HHmmss");

    public static IEnumerable<TestFixtureData> Fixtures()
    {
        var selected = Settings.Selected(Environment.GetEnvironmentVariable("LANGUAGES"));
        // An empty selection would make the run green without testing anything.
        if (selected.Count == 0)
            throw new InvalidOperationException("No language selected: enable a target in languages.json or set LANGUAGES=DEU,ITA");
        foreach (var locale in selected)
        {
            var fixture = new TestFixtureData(locale).SetArgDisplayNames(locale.Code);
            fixture.Properties.Add(PropertyNames.Category, locale.Code);
            yield return fixture;
        }
    }
}
