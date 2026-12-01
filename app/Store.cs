using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ItsCopy;

// Filnavne laves på samme måde som Get-SafeName i itscopy.ps1, så app og script deler mappestruktur
static class Names
{
    public static string Safe(string? name, int max = 80)
    {
        var n = string.IsNullOrWhiteSpace(name) ? "unavngivet" : name;
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim().TrimEnd('.');
        if (n.Length > max) n = n[..max].Trim();
        if (n.Length == 0) n = "unavngivet";
        if (Regex.IsMatch(n, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)$", RegexOptions.IgnoreCase)) n = "_" + n;
        return n;
    }

    // Titel uden endelse (hvis titlen allerede ender på den), som sikkert filnavn
    public static string BaseFor(string title, string ext)
    {
        var b = title;
        if (ext.Length > 0 && b.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) b = b[..^ext.Length];
        return Safe(b);
    }

    public static string Extension(string? name)
    {
        var ext = Path.GetExtension(name ?? "");
        return Regex.IsMatch(ext, @"^\.[A-Za-z0-9]{1,8}$") ? ext.ToLowerInvariant() : "";
    }
}

class Settings
{
    static readonly string FilePath = Path.Combine(AppDirs.Roaming, "settings.json");

    public string Site { get; set; } = "";
    public string? OutputDir { get; set; }

    /// <summary>Hovedvinduets placering og størrelse (null = ikke gemt endnu).</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>Sprogkode (fx "da", "en"); null = følg Windows.</summary>
    public string? Language { get; set; }

    /// <summary>System, Light, Dark eller Pink.</summary>
    public string Theme { get; set; } = "System";

    /// <summary>Guiden er vist (vises automatisk første gang).</summary>
    public bool GuideShown { get; set; }

    /// <summary>Enhjørningen nederst i vinduet (kun i pink tema).</summary>
    public bool Unicorn { get; set; } = true;

    /// <summary>null = ikke spurgt endnu om genvej på skrivebordet (spørges ved første start).</summary>
    public bool? DesktopShortcut { get; set; }

    /// <summary>null = ikke spurgt endnu (spørges ved første start).</summary>
    public bool? AutoUpdate { get; set; }

    public string EffectiveOutputDir =>
        OutputDir ?? Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? ".", "itslearning-backup");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppDirs.Roaming);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

static class AppDirs
{
    public static string Roaming => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "itscopy");
    public static string Local => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "itscopy");
}

// Samme fil som itscopy.ps1 -Setup skriver (Export-Clixml af et PSCredential).
// Kodeordet er DPAPI-krypteret til den aktuelle Windows-bruger.
static class CredStore
{
    static readonly XNamespace Ns = "http://schemas.microsoft.com/powershell/2004/04";
    public static string FilePath => Path.Combine(AppDirs.Roaming, "cred.xml");

    public static (string User, string Password)? Load()
    {
        try
        {
            var doc = XDocument.Load(FilePath);
            var user = doc.Descendants(Ns + "S").FirstOrDefault(e => (string?)e.Attribute("N") == "UserName")?.Value;
            var hex = doc.Descendants(Ns + "SS").FirstOrDefault(e => (string?)e.Attribute("N") == "Password")?.Value;
            if (user is null || hex is null) return null;
            var plain = ProtectedData.Unprotect(Convert.FromHexString(hex), null, DataProtectionScope.CurrentUser);
            return (user, Encoding.Unicode.GetString(plain));
        }
        catch { return null; }
    }

    public static void Save(string user, string password)
    {
        var blob = ProtectedData.Protect(Encoding.Unicode.GetBytes(password), null, DataProtectionScope.CurrentUser);
        var doc = new XDocument(
            new XElement(Ns + "Objs", new XAttribute("Version", "1.1.0.1"),
                new XElement(Ns + "Obj", new XAttribute("RefId", "0"),
                    new XElement(Ns + "TN", new XAttribute("RefId", "0"),
                        new XElement(Ns + "T", "System.Management.Automation.PSCredential"),
                        new XElement(Ns + "T", "System.Object")),
                    new XElement(Ns + "ToString", "System.Management.Automation.PSCredential"),
                    new XElement(Ns + "Props",
                        new XElement(Ns + "S", new XAttribute("N", "UserName"), user),
                        new XElement(Ns + "SS", new XAttribute("N", "Password"), Convert.ToHexString(blob).ToLowerInvariant())))));
        Directory.CreateDirectory(AppDirs.Roaming);
        doc.Save(FilePath);
    }

    public static void Delete()
    {
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }
}

// .itscopy-manifest.json: "<id>|<url>" -> sti relativt til backup-mappen
class Manifest
{
    readonly string _path;
    readonly Dictionary<string, string> _map;
    readonly object _lock = new();

    public Manifest(string outputDir)
    {
        _path = Path.Combine(outputDir, ".itscopy-manifest.json");
        try { _map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? new(); }
        catch { _map = new(); }
    }

    public string? Get(string key) { lock (_lock) return _map.TryGetValue(key, out var v) ? v : null; }

    public string? OwnerOf(string rel)
    {
        lock (_lock) return _map.FirstOrDefault(kv => string.Equals(kv.Value, rel, StringComparison.OrdinalIgnoreCase)).Key;
    }

    public void Set(string key, string rel)
    {
        lock (_lock)
        {
            _map[key] = rel;
            Save();
        }
    }

    /// <summary>Glem et element, så det hentes forfra næste gang.</summary>
    public void Remove(string key)
    {
        lock (_lock)
        {
            if (_map.Remove(key)) Save();
        }
    }

    void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllText(_path, JsonSerializer.Serialize(_map, opts), new UTF8Encoding(true));
    }
}

// _logs\hentet.csv i samme format som scriptet (semikolon, UTF-8 med BOM så Excel viser æøå)
class History(string outputDir)
{
    readonly string _path = Path.Combine(outputDir, "_logs", "hentet.csv");

    public void Append(string kind, string folder, string title, string file, long bytes, string? url)
    {
        static string Q(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var line = string.Join(";", Q(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")), Q(kind), Q(folder), Q(title), Q(file), Q(bytes.ToString()), Q(url));
        if (!File.Exists(_path))
            File.WriteAllText(_path, "\"Tid\";\"Type\";\"Mappe\";\"Titel\";\"Fil\";\"Bytes\";\"Url\"" + Environment.NewLine, new UTF8Encoding(true));
        File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false));
    }
}
