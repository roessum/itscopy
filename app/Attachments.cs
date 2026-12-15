using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ItsCopy;

/// <summary>En fil på en afleveringsside. Section er undermappen den gemmes i.</summary>
record Attachment(string Section, string Name, string Url);

/// <summary>
/// Afleveringer er sider med fillister: CCL.FileList.FileListControl({indstillinger}) efterfulgt af initialize([filer]).
/// Adressen laves som sidens egen Hent-knap: DownloadEndpointUrl med filens signedFileRepoId.
/// Mappenavnene er faste (ikke oversat), så app og script deler mappestruktur.
/// </summary>
static class Attachments
{
    static readonly Regex ListRx = new(@"\.initialize\(\s*(?=\[)");
    static readonly Regex EndpointRx = new(@"""DownloadEndpointUrl""\s*:\s*(""(?:[^""\\]|\\.)*"")");
    static readonly Regex SectionRx = new(@"id=""[^""]*_(\w+?)SectionContent""");

    public static List<Attachment> Parse(string? html, string pageUrl)
    {
        var result = new List<Attachment>();
        if (html is null || !html.Contains("FileListControl")) return result;
        foreach (Match m in ListRx.Matches(html))
        {
            var before = html[..m.Index];
            var endpoint = EndpointRx.Matches(before).LastOrDefault();
            if (endpoint is null) continue;
            var section = SectionRx.Matches(before).LastOrDefault()?.Groups[1].Value switch
            {
                "Answer" => "Aflevering",
                "Introduction" => "Opgavefiler",
                "AssessmentOrFeedback" => "Feedback",
                _ => "Filer",
            };
            try
            {
                var template = JsonSerializer.Deserialize<string>(endpoint.Groups[1].Value)!;
                // Læser kun selve listen; resten af siden efter den ignoreres
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(html[(m.Index + m.Length)..]));
                if (JsonNode.Parse(ref reader) is not JsonArray files) continue;
                foreach (var f in files)
                {
                    var name = f?["Name"]?.GetValue<string>();
                    var id = f?["Metadata"]?["signedFileRepoId"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(id)) continue;   // fx filer i Google Drive
                    var url = new Uri(new Uri(pageUrl), template.Replace("{fileRepoId}", Uri.EscapeDataString(id))).AbsoluteUri;
                    result.Add(new Attachment(section, name, url));
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or UriFormatException) { }
        }
        return result;
    }

    /// <summary>Hvor filerne lægges, når siden gemmes som <paramref name="pagePath"/> (.url). Ens navne får (2), (3) ...</summary>
    public static List<(Attachment File, string Path)> Place(IEnumerable<Attachment> files, string pagePath)
    {
        var root = Path.Combine(Path.GetDirectoryName(pagePath)!, Path.GetFileNameWithoutExtension(pagePath));
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(Attachment, string)>();
        foreach (var f in files)
        {
            var ext = Names.Extension(f.Name);
            var name = Names.BaseFor(f.Name, ext);
            var path = Path.Combine(root, f.Section, name + ext);
            for (var i = 2; !used.Add(path); i++) path = Path.Combine(root, f.Section, $"{name} ({i}){ext}");
            result.Add((f, path));
        }
        return result;
    }

    /// <summary>Er en gemt side en aflevering, hvor nogle af filerne ikke ligger på computeren?</summary>
    public static bool Missing(string pagePath)
    {
        try
        {
            var html = Path.ChangeExtension(pagePath, ".html");
            if (!pagePath.EndsWith(".url", StringComparison.OrdinalIgnoreCase) || !File.Exists(html)) return false;
            return Place(Parse(File.ReadAllText(html), "https://itslearning.com/"), pagePath).Any(x => !File.Exists(x.Path));
        }
        catch { return false; }
    }
}
