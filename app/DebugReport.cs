using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ItsCopy;

/// <summary>Kort log over hvad der er sket i denne kørsel (fejl ved hentning m.m.). Kommer med i fejlrapporten.</summary>
static class SessionLog
{
    static readonly List<string> _lines = [];

    public static void Add(string line)
    {
        lock (_lines)
        {
            _lines.Add($"{DateTime.Now:HH:mm:ss} {line}");
            if (_lines.Count > 500) _lines.RemoveAt(0);
        }
    }

    public static string Text { get { lock (_lines) return string.Join(Environment.NewLine, _lines); } }
}

/// <summary>
/// Laver en zip-fil, man kan sende til udvikleren, når en bestemt fil ikke vil hentes:
/// hvert trin itscopy tager, hvad itslearning svarer, og siderne undervejs. Hemmeligheder fjernes.
/// </summary>
static class DebugReport
{
    // Værdier der aldrig må med i rapporten
    static readonly Regex SecretParams = new(
        // (?<![A-Za-z]) i stedet for \b, så det også virker i JS-kodede adresser som ...\x2526FirstName\x253d...
        @"(?i)(?<![A-Za-z])(access_token|access_token_ttl|ApiSessionId|Signature|sig|sign|signedFileRepoId|fileRepoId|FileId|SnapshotFileRepoSignature|SignedSourceUniqueId|token|ticket|code|password|SessionId|ASP\.NET_SessionId|CUI|" +
        @"FirstName|LastName|FullName|DisplayName|profileName|personName|Email|EMail|UserName|SyncKey|Custom\d+|PersonId|UserId|ExternalId|Ssn)" +
        // Værdien slutter ved & (også kodet som %26 / \x2526), anførselstegn eller mellemrum; \x252b (+) i navne hører med
        @"(=|%3d|%253d|\\x253d|""\s*:\s*""?|'\s*:\s*'?)((?:[^&""'\s<>\\,}%]|%(?!26)[0-9a-fA-F]{2}|\\x25(?!26)[0-9a-fA-F]{2})+)");
    static readonly Regex NamesInPage = new(
        @"(?i)(?:""(?:profileName|fullName|displayName)""\s*:\s*""([^""]+)""|(?<![A-Za-z])(?:FirstName|LastName)(?:=|%3d|\\x253d)((?:[^&""'\\%]|%(?!26)[0-9a-fA-F]{2}|\\x25(?!26)[0-9a-fA-F]{2})+))");
    static readonly Regex AccessTokenJs = new(@"(?i)(accessTokenInput\.value\s*=\s*['""])[^'""]+");
    static readonly Regex HiddenInputs = new(@"(?i)(<input[^>]+type=[""']?hidden[^>]+value=[""'])[^""']{12,}");
    static readonly Regex Emails = new(@"[A-Za-z0-9._%+-]+(@|%40|%2540|\\x2540)[A-Za-z0-9.-]+\.[A-Za-z]{2,}");

    public static string Redact(string? s, IEnumerable<string>? extra = null)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        s = SecretParams.Replace(s, m => m.Groups[1].Value + m.Groups[2].Value + "***");
        s = AccessTokenJs.Replace(s, "$1***");
        s = HiddenInputs.Replace(s, "$1***");
        s = Emails.Replace(s, "***@***");
        // Brugerens eget brugernavn og navn, også hvor de står som almindelig tekst på siden
        foreach (var word in extra ?? [])
            if (word.Length >= 3) s = Regex.Replace(s, Regex.Escape(word), "***", RegexOptions.IgnoreCase);
        return s;
    }

    static void CollectNames(System.Text.Json.Nodes.JsonNode? node, List<string> into)
    {
        switch (node)
        {
            case System.Text.Json.Nodes.JsonObject o:
                foreach (var kv in o)
                {
                    if (kv.Value is System.Text.Json.Nodes.JsonValue v && Regex.IsMatch(kv.Key, "(?i)^(FirstName|LastName|FullName|DisplayName)$") && v.TryGetValue<string>(out var s))
                        foreach (var part in s.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)) into.Add(part);
                    else CollectNames(kv.Value, into);
                }
                break;
            case System.Text.Json.Nodes.JsonArray a:
                foreach (var x in a) CollectNames(x, into);
                break;
        }
    }

    /// <summary>Laver rapporten for et eller flere elementer og returnerer stien til zip-filen.</summary>
    public static async Task<string> CreateAsync(ItslClient client, IReadOnlyList<Node> items, IEnumerable<Node> allItems)
    {
        var stamp = DateTime.Now.ToString("yyyy-MM-dd-HHmm");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var zipPath = Path.Combine(desktop, $"itscopy-fejlrapport-{stamp}.zip");
        var tmpDir = Path.Combine(AppDirs.Local, "debug", stamp);
        Directory.CreateDirectory(tmpDir);

        // Brugernavn og navn fjernes overalt i rapporten
        var secrets = new List<string>();
        if (client.User is { } user) { secrets.Add(user); secrets.Add(user.Split('@')[0]); }
        try
        {
            foreach (var (_, data) in await client.GetProfileAsync())
                CollectNames(data, secrets);
        }
        catch { }
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var words = new List<string>();
        void AddSecret(string raw)
        {
            // Navne kan stå JS-/URL-kodet: Fornavn\x252bEfternavn, Fornavn+Efternavn, R%C3%B8ssum ...
            var plain = Regex.Replace(raw, @"(?i)\\x([0-9a-f]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            for (var i = 0; i < 3 && plain.Contains('%'); i++) { try { plain = Uri.UnescapeDataString(plain); } catch { break; } }
            plain = plain.Replace('+', ' ');
            foreach (var part in plain.Split([' ', '-', '@'], StringSplitOptions.RemoveEmptyEntries).Append(plain))
                foreach (var form in new[] { part, Uri.EscapeDataString(part), part.Replace(" ", "+") })
                    if (form.Length >= 3 && known.Add(form)) words.Add(form);
            words.Sort((a, b) => b.Length.CompareTo(a.Length));
        }
        foreach (var w in secrets) AddSecret(w);
        string R(string? s) => Redact(s, words);

        var report = new StringBuilder();
        report.AppendLine("itscopy fejlrapport");
        report.AppendLine("===================");
        report.AppendLine($"Tid:      {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"Version:  {Updater.Current} ({(Environment.ProcessPath is { } p ? Path.GetFileName(p) : "?")})");
        report.AppendLine($"Windows:  {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}");
        report.AppendLine($".NET:     {RuntimeInformation.FrameworkDescription}");
        report.AppendLine($"Sprog:    {Lang.Code}");
        report.AppendLine($"Skole:    {client.BaseUrl}");
        report.AppendLine();
        report.AppendLine("Følsomme værdier (adgangsnøgler, session-id'er, e-mails) er erstattet med ***. Kodeord er aldrig med.");
        report.AppendLine();

        var pageNo = 0;
        var files = new List<(string Name, string Content)>();
        var n = 0;
        foreach (var item in items)
        {
            n++;
            report.AppendLine($"--- Element {n}: {item.Title}");
            report.AppendLine($"Mappe:    {item.RelDir}");
            report.AppendLine($"Id:       {item.Element?.Id}");
            report.AppendLine($"Type:     {item.Element?.Type}");
            report.AppendLine($"Adresse:  {R(item.Element?.Url)}");
            report.AppendLine($"Hentet:   {item.LocalRel ?? "nej"}");
            report.AppendLine($"Fejl:     {item.Error ?? "-"}");
            report.AppendLine();

            var trace = new StringBuilder();
            client.Trace = line => trace.AppendLine(R(line));
            client.TraceHtml = (url, html) =>
            {
                // Saml navnet op fra siden selv (fx menuen øverst), før den renses
                foreach (Match m in NamesInPage.Matches(html + " " + url))
                    AddSecret(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
                pageNo++;
                files.Add(($"side-{n}-{pageNo}.html", $"<!-- {R(url)} -->\n" + R(html)));
                trace.AppendLine($"         (siden er gemt som side-{n}-{pageNo}.html)");
            };
            try
            {
                if (item.Element?.Url is not { } url) trace.AppendLine("Elementet har ingen adresse.");
                else
                {
                    var r = await client.ResolveAsync(url);
                    if (r.DownloadUrl is not null)
                    {
                        // Prøv selve hentningen til en midlertidig mappe (filen kommer ikke med i rapporten)
                        var path = await client.DownloadAsync(r.DownloadUrl, item.Title, (b, ext) => Path.Combine(tmpDir, "fil" + ext), null, default, r.FileName);
                        if (path is not null)
                        {
                            var head = new byte[8];
                            int read;
                            await using (var fs = File.OpenRead(path)) read = fs.Read(head, 0, head.Length);
                            trace.AppendLine($"Hentet OK: {new FileInfo(path).Length} bytes, endelse {Path.GetExtension(path)}, starter med {Convert.ToHexString(head, 0, read)}");
                            File.Delete(path);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                trace.AppendLine("FEJL: " + R(ex.ToString()));
            }
            finally
            {
                client.Trace = null;
                client.TraceHtml = null;
            }
            report.AppendLine(trace.ToString());
        }

        var failed = allItems.Where(i => i.Error is not null).Take(50).ToList();
        if (failed.Count > 0)
        {
            report.AppendLine("--- Andre elementer med fejl");
            foreach (var f in failed) report.AppendLine($"{f.RelDir}\\{f.Title}: {f.Error}");
            report.AppendLine();
        }
        report.AppendLine("--- Log fra denne kørsel");
        report.AppendLine(R(SessionLog.Text));

        if (File.Exists(zipPath)) File.Delete(zipPath);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            void Add(string name, string content)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(true));
                w.Write(content);
            }
            Add("rapport.txt", R(report.ToString()));
            Add("elementer.json", R(JsonSerializer.Serialize(
                items.Select(i => new { i.Title, i.RelDir, i.Element?.Id, i.Element?.Type, i.Element?.Url, i.Element?.IsFolder, i.LocalRel, i.Error }),
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
            foreach (var (name, content) in files) Add(name, R(content));
        }
        try { Directory.Delete(tmpDir, true); } catch { }
        return zipPath;
    }
}
