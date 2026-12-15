using System.ComponentModel;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Data;
using System.Windows.Markup;

namespace ItsCopy;

public record LangInfo(string Code, string Name, bool FromGitHub);

/// <summary>
/// Oversættelser. Teksterne ligger i languages/*.json i repoet (dansk er grundsproget, som alt andet falder tilbage til).
/// Filerne er bygget ind i programmet, og nye/opdaterede sprog kan hentes direkte fra GitHub uden en ny version.
/// </summary>
public sealed class Lang : INotifyPropertyChanged
{
    const string Repo = "roessum/itscopy";
    const string Fallback = "da";

    public static Lang Instance { get; } = new();
    public static string Code { get; private set; } = Fallback;
    public static event Action? Changed;
    public event PropertyChangedEventHandler? PropertyChanged;

    static Dictionary<string, string> _fallback = [];
    static Dictionary<string, string> _current = [];

    static string DownloadDir => Path.Combine(AppDirs.Roaming, "languages");

    /// <summary>Tekst for en nøgle i det valgte sprog (ellers dansk, ellers nøglen selv).</summary>
    public string this[string key] =>
        _current.TryGetValue(key, out var v) ? v : _fallback.TryGetValue(key, out v) ? v : key;

    public static string T(string key) => Instance[key];
    public static string T(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Instance[key], args);

    #region Indlæsning

    /// <summary>Sprogfil som tekst: hentet fra GitHub hvis den findes, ellers den indbyggede.</summary>
    static string? ReadFile(string code)
    {
        try
        {
            var downloaded = Path.Combine(DownloadDir, code + ".json");
            if (File.Exists(downloaded)) return File.ReadAllText(downloaded);
        }
        catch { }
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"lang.{code}.json");
        if (s is null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    static Dictionary<string, string> Parse(string? json)
    {
        var d = new Dictionary<string, string>();
        if (json is null) return d;
        try
        {
            if (JsonNode.Parse(json) is JsonObject obj)
                foreach (var kv in obj)
                    if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s)) d[kv.Key] = s;
        }
        catch { }
        return d;
    }

    static IEnumerable<string> EmbeddedCodes() =>
        Assembly.GetExecutingAssembly().GetManifestResourceNames()
            .Where(n => n.StartsWith("lang.") && n.EndsWith(".json"))
            .Select(n => n[5..^5]);

    static IEnumerable<string> DownloadedCodes()
    {
        try { return Directory.Exists(DownloadDir) ? Directory.GetFiles(DownloadDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)) : []; }
        catch { return []; }
    }

    /// <summary>Sprogets engelske navn fra filen (_english_name), hvis det findes.</summary>
    public static string? EnglishName(string code) => Parse(ReadFile(code)).GetValueOrDefault("_english_name");

    /// <summary>Alle sprog der kan vælges.</summary>
    public static List<LangInfo> Available()
    {
        var embedded = EmbeddedCodes().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return embedded.Union(DownloadedCodes(), StringComparer.OrdinalIgnoreCase)
            .Select(c => new LangInfo(c, Parse(ReadFile(c)).GetValueOrDefault("_name") ?? c, !embedded.Contains(c)))
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Det sprog Windows bruger, hvis der findes en oversættelse; ellers engelsk eller dansk.</summary>
    public static string DefaultCode()
    {
        var codes = Available().Select(l => l.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ui = CultureInfo.CurrentUICulture;
        if (codes.Contains(ui.Name)) return ui.Name;
        if (codes.Contains(ui.TwoLetterISOLanguageName)) return ui.TwoLetterISOLanguageName;
        return codes.Contains("en") ? "en" : Fallback;
    }

    public static void Load(string? code)
    {
        code = string.IsNullOrWhiteSpace(code) ? DefaultCode() : code;
        _fallback = Parse(ReadFile(Fallback));
        _current = code.Equals(Fallback, StringComparison.OrdinalIgnoreCase) ? _fallback : Parse(ReadFile(code));
        Code = code;
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs("Item[]"));
        Changed?.Invoke();
    }

    #endregion

    #region GitHub

    /// <summary>
    /// Henter alle sprogfiler fra languages/ i GitHub-repoet, så nye sprog kan bruges uden en ny version.
    /// Returnerer hvor mange sprog der blev hentet.
    /// </summary>
    public static async Task<int> DownloadFromGitHubAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("itscopy", Updater.Current.ToString()));
        var list = JsonNode.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/contents/languages"))?.AsArray() ?? [];
        Directory.CreateDirectory(DownloadDir);
        var count = 0;
        foreach (var f in list)
        {
            var name = f?["name"]?.GetValue<string>() ?? "";
            var url = f?["download_url"]?.GetValue<string>();
            if (url is null || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var code = Path.GetFileNameWithoutExtension(name);
            if (!System.Text.RegularExpressions.Regex.IsMatch(code, @"^[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8})?$")) continue;
            var json = await http.GetStringAsync(url);
            if (Parse(json).Count == 0) continue;   // ikke en gyldig sprogfil
            await File.WriteAllTextAsync(Path.Combine(DownloadDir, code + ".json"), json);
            count++;
        }
        return count;
    }

    #endregion
}

/// <summary>Bruges i XAML: Text="{l:T main.download}". Skifter med det samme, når sproget skiftes.</summary>
[MarkupExtensionReturnType(typeof(object))]
public class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Lang.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
