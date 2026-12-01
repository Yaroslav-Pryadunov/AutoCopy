using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoCopy;

/// <summary>
/// RU: Загружает JSON-словари интерфейса и предоставляет переводы с резервным русским вариантом.
/// EN: Loads JSON interface dictionaries and provides translations with Russian fallback.
/// </summary>
internal sealed class LocalizationService
{
    public const string DefaultLocale = "ru-RU";

    private readonly Dictionary<string, LanguageDictionary> _languages = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<LanguageOption> Languages { get; }

    public string CurrentLocale { get; private set; } = DefaultLocale;

    public LocalizationService(string languagesDirectory)
    {
        if (!Directory.Exists(languagesDirectory))
        {
            throw new DirectoryNotFoundException($"Localization directory was not found: {languagesDirectory}");
        }

        foreach (var filePath in Directory.EnumerateFiles(languagesDirectory, "*.json"))
        {
            var json = File.ReadAllText(filePath);
            var dictionary = JsonSerializer.Deserialize<LanguageDictionary>(json)
                ?? throw new InvalidDataException($"Localization file is empty: {filePath}");

            if (string.IsNullOrWhiteSpace(dictionary.Locale) ||
                string.IsNullOrWhiteSpace(dictionary.DisplayName) ||
                dictionary.Strings is null)
            {
                throw new InvalidDataException($"Localization file is missing required fields: {filePath}");
            }

            if (!_languages.TryAdd(dictionary.Locale, dictionary))
            {
                throw new InvalidDataException($"Duplicate localization locale '{dictionary.Locale}' in file: {filePath}");
            }
        }

        if (!_languages.ContainsKey(DefaultLocale))
        {
            throw new FileNotFoundException($"The required default localization '{DefaultLocale}' was not found.", languagesDirectory);
        }

        Languages = _languages.Values
            .Select(language => new LanguageOption(language.Locale, language.DisplayName))
            .OrderBy(language => language.Locale == DefaultLocale ? 0 : 1)
            .ThenBy(language => language.DisplayName, StringComparer.CurrentCulture)
            .ToArray();
    }

    public void SetLanguage(string? locale)
    {
        CurrentLocale = locale is not null && _languages.ContainsKey(locale)
            ? _languages.Keys.First(key => string.Equals(key, locale, StringComparison.OrdinalIgnoreCase))
            : DefaultLocale;
    }

    public string GetString(string key, params object?[] arguments)
    {
        var selectedLanguage = _languages[CurrentLocale];
        if (!selectedLanguage.Strings.TryGetValue(key, out var value) &&
            !_languages[DefaultLocale].Strings.TryGetValue(key, out value))
        {
            throw new KeyNotFoundException($"Localization key '{key}' was not found in '{CurrentLocale}' or '{DefaultLocale}'.");
        }

        return arguments.Length == 0 ? value : string.Format(value, arguments);
    }

    private sealed class LanguageDictionary
    {
        [JsonPropertyName("locale")]
        public string Locale { get; set; } = string.Empty;

        [JsonPropertyName("displayName")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonPropertyName("strings")]
        public Dictionary<string, string>? Strings { get; set; }
    }
}

internal sealed record LanguageOption(string Locale, string DisplayName);
