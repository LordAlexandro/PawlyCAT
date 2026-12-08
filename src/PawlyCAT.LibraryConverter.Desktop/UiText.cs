using System.Globalization;
using System.Text.Json;

namespace PawlyCAT.LibraryConverter.Desktop;

internal static class UiText
{
    internal static IReadOnlyDictionary<string, string> Strings { get; } = Load();

    internal static string Get(string key) => Strings[key];

    internal static string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    private static Dictionary<string, string> Load()
    {
        var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "zh" => "zh-CN",
            "es" => "es-ES",
            _ => "en-US"
        };
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream(
            $"PawlyCAT.LibraryConverter.Desktop.Assets.Locales.{locale}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}
