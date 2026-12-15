using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using AppProof.Models;

namespace AppProof.Services;

public sealed class LocalizationService : INotifyPropertyChanged
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private readonly IReadOnlyDictionary<string, string> _dutchStrings;
    private readonly IReadOnlyDictionary<string, string> _englishStrings;
    private AppLanguage _selectedLanguage = AppLanguage.Auto;
    private string _effectiveLanguageCode;

    public static LocalizationService Instance { get; } = new();

    private LocalizationService()
    {
        _dutchStrings = LoadCatalog("Strings.nl.xaml");
        _englishStrings = LoadCatalog("Strings.en.xaml");
        _effectiveLanguageCode = ResolveEffectiveLanguage(AppLanguage.Auto);
    }

    internal IReadOnlyDictionary<string, string> DutchStrings => _dutchStrings;
    internal IReadOnlyDictionary<string, string> EnglishStrings => _englishStrings;

    public AppLanguage SelectedLanguage => _selectedLanguage;
    public string EffectiveLanguageCode => _effectiveLanguageCode;
    public bool IsDutch => string.Equals(_effectiveLanguageCode, "nl", StringComparison.OrdinalIgnoreCase);
    public bool IsEnglish => string.Equals(_effectiveLanguageCode, "en", StringComparison.OrdinalIgnoreCase);
    public CultureInfo CurrentCulture => IsEnglish
        ? CultureInfo.GetCultureInfo("en-US")
        : CultureInfo.GetCultureInfo("nl-NL");

    public string this[string key] => Get(key);

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public static string ResolveEffectiveLanguage(AppLanguage setting, CultureInfo? uiCulture = null)
    {
        return setting switch
        {
            AppLanguage.Dutch => "nl",
            AppLanguage.English => "en",
            _ => string.Equals((uiCulture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName, "nl", StringComparison.OrdinalIgnoreCase)
                ? "nl"
                : "en"
        };
    }

    public void SetLanguage(AppLanguage language, CultureInfo? uiCultureOverride = null)
    {
        var nextEffective = ResolveEffectiveLanguage(language, uiCultureOverride);
        var selectedChanged = _selectedLanguage != language;
        var effectiveChanged = !string.Equals(_effectiveLanguageCode, nextEffective, StringComparison.OrdinalIgnoreCase);

        _selectedLanguage = language;
        _effectiveLanguageCode = nextEffective;

        if (!selectedChanged && !effectiveChanged)
        {
            return;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedLanguage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EffectiveLanguageCode)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentCulture)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDutch)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnglish)));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        var active = IsEnglish ? _englishStrings : _dutchStrings;
        if (active.TryGetValue(key, out var value))
        {
            return value;
        }

        if (_dutchStrings.TryGetValue(key, out var fallback))
        {
            return fallback;
        }

        return key;
    }

    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        return string.Format(CurrentCulture, template, args);
    }

    private static Dictionary<string, string> LoadCatalog(string fileName)
    {
        var assembly = typeof(LocalizationService).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith($".{fileName}", StringComparison.OrdinalIgnoreCase));

        if (resourceName is null)
        {
            throw new InvalidOperationException($"Embedded localization resource '{fileName}' was not found.");
        }

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Failed to open embedded resource '{resourceName}'.");

        var doc = XDocument.Load(stream);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (doc.Root is null)
        {
            return result;
        }

        var keyAttrName = XamlNs + "Key";
        foreach (var element in doc.Root.Elements())
        {
            var key = element.Attribute(keyAttrName)?.Value;
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            result[key] = element.Value;
        }

        return result;
    }
}

public static class Loc
{
    public static CultureInfo CurrentCulture => LocalizationService.Instance.CurrentCulture;
    public static string Get(string key) => LocalizationService.Instance.Get(key);
    public static string Format(string key, params object?[] args) => LocalizationService.Instance.Format(key, args);
}
