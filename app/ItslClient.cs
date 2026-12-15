using System.Net;
using System.Net.Http;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ItsCopy;

public record CourseInfo(string Id, string Title);

record Resolved(string? DownloadUrl, string? Html, string FinalUrl, string? FileName = null, IReadOnlyList<Attachment>? Attachments = null);

public class Element
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Type { get; init; } = "";
    public bool IsFolder { get; init; }
    public string FolderId { get; init; } = "";
    public string? Url { get; init; }
    public string Key => $"{Id}|{Url}";
}

// Samme kald som itslearnings web-app (cookie-session), porteret fra itscopy.ps1
class ItslClient
{
    const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/156.0.0.0 Safari/537.36";

    static readonly Regex LinkRx = new(@"(?i)(?:href|src|data-url|data-download-url)\s*=\s*[""']([^""']+)[""']");
    static readonly Regex IframeRx = new(@"(?i)<iframe[^>]+src\s*=\s*[""']([^""']+)[""']");
    static readonly Regex EmbeddedRx = new(@"(?i)""[^""]*(?:download|file)[^""]*url""\s*:\s*""(https?:[^""]+)""");
    static readonly Regex StaticRx = new(@"(?i)(cdn\.itslearning|\.(js|css|svg|woff2?)(\?|$))");
    static readonly Regex DownloadRx = new(@"(?i)(filecache\.itslearning|isDownloadRequest=1|download\.aspx|/download|downloadredirect|forcedownload)");
    // Inline filecache-links er billeder på siden (fx profilbilledet i topmenuen), ikke filen
    static readonly Regex InlineRx = new(@"(?i)(isDownloadRequest=0|response-content-disposition=inline)");

    readonly HttpClient _http;
    string? _user, _password;

    public string BaseUrl { get; }
    public CookieContainer Cookies { get; } = new();
    public string? User => _user;

    /// <summary>"ek" -> https://ek.itslearning.com</summary>
    public static string ResolveBaseUrl(string site)
    {
        site = site.Trim();
        return site.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? site.TrimEnd('/')
             : site.Contains('.') ? "https://" + site
             : $"https://{site}.itslearning.com";
    }

    /// <summary>itslearnings formular til at få et nyt kodeord tilsendt på mail (LanguageId 9 = dansk).</summary>
    public static string ForgottenPasswordUrl(string baseUrl) => baseUrl.TrimEnd('/') + "/ForgottenPassword?LanguageId=9";

    /// <summary>
    /// Beder itslearning sende en "glemt kodeord"-mail, som formularen på /ForgottenPassword gør.
    /// Returnerer HTTP-statuskoden; itslearning siger normalt ikke om e-mailen findes.
    /// </summary>
    public static async Task<int> RequestPasswordResetAsync(string baseUrl, string email)
    {
        baseUrl = baseUrl.TrimEnd('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.TryParseAdd(UserAgent);
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/restapi/forgottenpassword/api/email")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { email }), System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.ParseAdd("*/*");
        req.Headers.Referrer = new Uri(ForgottenPasswordUrl(baseUrl));
        req.Headers.Add("Origin", baseUrl);
        using var resp = await http.SendAsync(req);
        return (int)resp.StatusCode;
    }

    /// <summary>Forklaring om Microsoft-login vs. itslearning-kodeord (i det valgte sprog).</summary>
    public static string PasswordHelp => Lang.T("password_help");

    /// <summary>Alt itslearning vil fortælle om den indloggede bruger: (kilde, JSON) for hvert endpoint der svarer.</summary>
    public async Task<List<(string Source, JsonNode Data)>> GetProfileAsync()
    {
        string[] paths =
        [
            "/restapi/personal/person/v1",
            "/restapi/personal/person/settings/v1",
            "/restapi/personal/person/v2",
            "/restapi/personal/hierarchies/v1",
            "/restapi/personal/courses/v1?PageIndex=0&PageSize=100",
        ];
        var result = new List<(string, JsonNode)>();
        foreach (var p in paths)
        {
            try
            {
                var (ok, _, body) = await GetTextAsync(p);
                if (ok && LooksLikeJson(body) && JsonNode.Parse(body) is { } node) result.Add((p.Split('?')[0], node));
            }
            catch { }
        }
        return result;
    }

    public async Task<byte[]?> GetBytesAsync(string url)
    {
        try { return await _http.GetByteArrayAsync(Absolute(url, BaseUrl)); }
        catch { return null; }
    }

    public ItslClient(string site)
    {
        BaseUrl = ResolveBaseUrl(site);
        var handler = new HttpClientHandler
        {
            CookieContainer = Cookies,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.All,
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd(UserAgent);
    }

    #region Login

    public async Task LoginAsync(string user, string password)
    {
        _user = user;
        _password = password;
        Cookies.Add(new Cookie("ShowNativeLogin", "true", "/", new Uri(BaseUrl).Host));

        var page = await _http.GetStringAsync(BaseUrl + "/index.aspx");
        var form = HiddenFields(page);
        form["__EVENTTARGET"] = "__Page";
        form["__EVENTARGUMENT"] = "NativeLoginButtonClicked";
        form["ctl00$ContentPlaceHolder1$Username"] = user;
        form["ctl00$ContentPlaceHolder1$Password"] = password;
        form["ctl00$ContentPlaceHolder1$ChromebookApp"] = "false";
        form.TryAdd("ctl00$ContentPlaceHolder1$ErrorMessageForModern", "");
        form.TryAdd("ctl00$ContentPlaceHolder1$showNativeLoginValueField", "");

        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/index.aspx") { Content = new FormUrlEncodedContent(form) };
        req.Headers.Add("Origin", BaseUrl);
        req.Headers.Referrer = new Uri(BaseUrl + "/");
        using var resp = await _http.SendAsync(req);

        if (!await IsLoggedInAsync()) throw new InvalidOperationException(Lang.T("client.login_failed"));
    }

    async Task<bool> IsLoggedInAsync()
    {
        try
        {
            var text = await GetTextAsync("/restapi/personal/courses/cards/starred/v1?PageIndex=0&PageSize=1");
            return LooksLikeJson(text.Body) && text.Ok;
        }
        catch { return false; }
    }

    static Dictionary<string, string> HiddenFields(string html)
    {
        var fields = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(html, @"(?is)<input\b[^>]*>"))
        {
            var tag = m.Value;
            if (!Regex.IsMatch(tag, @"(?i)type\s*=\s*[""']?hidden")) continue;
            var name = Regex.Match(tag, @"(?i)\bname\s*=\s*[""']([^""']*)[""']");
            if (!name.Success) continue;
            var value = Regex.Match(tag, @"(?i)\bvalue\s*=\s*[""']([^""']*)[""']");
            fields[WebUtility.HtmlDecode(name.Groups[1].Value)] = value.Success ? WebUtility.HtmlDecode(value.Groups[1].Value) : "";
        }
        return fields;
    }

    #endregion

    #region API

    async Task<(bool Ok, int Status, string Body)> GetTextAsync(string path)
    {
        var uri = path.StartsWith("http") ? path : BaseUrl + path;
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Referrer = new Uri(BaseUrl + "/");
        using var resp = await _http.SendAsync(req);
        return (resp.IsSuccessStatusCode, (int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    static bool LooksLikeJson(string s)
    {
        var t = s.TrimStart();
        return t.StartsWith('{') || t.StartsWith('[');
    }

    async Task<JsonNode?> GetJsonAsync(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (ok, status, body) = await GetTextAsync(path);
            if (ok && LooksLikeJson(body)) return JsonNode.Parse(body);
            if (status == 404) throw new HttpRequestException($"404: {path}", null, HttpStatusCode.NotFound);
            if (status is 429 or >= 500 && attempt < 4) { await Task.Delay(3000 * attempt); continue; }
            // Ikke-JSON svar = sessionen er udløbet; log ind igen én gang
            if (attempt == 1 && _user is not null) { await LoginAsync(_user, _password!); continue; }
            throw new InvalidOperationException(Lang.T("client.unexpected", status, path));
        }
    }

    // Første ikke-tomme værdi blandt flere mulige property-navne (case-insensitivt som i PowerShell)
    static JsonNode? Prop(JsonNode? node, params string[] names)
    {
        if (node is not JsonObject obj) return null;
        foreach (var name in names)
            foreach (var kv in obj)
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && kv.Value is not null && Str(kv.Value) != "")
                    return kv.Value;
        return null;
    }

    static string Str(JsonNode? n) => n switch
    {
        null => "",
        JsonValue v => v.ToString(),
        _ => n.ToJsonString(),
    };

    async Task<List<JsonNode>> GetPagedAsync(string path)
    {
        var all = new List<JsonNode>();
        var sep = path.Contains('?') ? "&" : "?";
        for (var page = 0; page < 100; page++)
        {
            var r = await GetJsonAsync($"{path}{sep}PageIndex={page}&PageSize=100");
            if (r is JsonArray arr) return arr.Where(x => x is not null).Select(x => x!).ToList();
            var batch = (Prop(r, "EntityArray", "Items", "Cards", "Courses") as JsonArray)?.Where(x => x is not null).Select(x => x!).ToList() ?? [];
            all.AddRange(batch);
            var total = Prop(r, "Total", "TotalCount");
            if (batch.Count == 0 || total is null || !int.TryParse(Str(total), out var t) || all.Count >= t) break;
        }
        return all;
    }

    public async Task<List<CourseInfo>> GetCoursesAsync()
    {
        var list = new List<CourseInfo>();
        var seen = new HashSet<string>();
        // starred er det forsiden bruger; de øvrige er forsøg på at få ikke-stjernemarkerede rum med
        string[] paths =
        [
            "/restapi/personal/courses/cards/starred/v1?SortBy=LastUpdated&isShowMore=false",
            "/restapi/personal/courses/cards/unstarred/v1?SortBy=LastUpdated&isShowMore=false",
            "/restapi/personal/courses/cards/v1?SortBy=LastUpdated&isShowMore=false",
        ];
        foreach (var p in paths)
        {
            List<JsonNode> items;
            try { items = await GetPagedAsync(p); } catch { continue; }
            foreach (var c in items)
            {
                var id = Str(Prop(c, "CourseId", "Id", "LocationId"));
                if (id != "" && seen.Add(id))
                    list.Add(new CourseInfo(id, Str(Prop(c, "Title", "Name", "CourseTitle", "FriendlyName"))));
            }
        }
        return list;
    }

    // Rummets rod-mappe: findes i navigationspanelet, ellers på rummets forside
    public async Task<string?> GetRootFolderIdAsync(string courseId)
    {
        try
        {
            var panel = await GetJsonAsync($"/restapi/resources/navigation/panel/1/{courseId}/v1?pageId=content-map-page");
            var json = panel?.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "";
            var m = Regex.Match(json, @"(?i)""(?:Root)?FolderId""\s*:\s*""?(\d+)");
            if (m.Success) return m.Groups[1].Value;
            m = Regex.Match(json, @"(?i)FolderID=(\d+)");
            if (m.Success) return m.Groups[1].Value;
        }
        catch { }

        foreach (var u in new[] { $"{BaseUrl}/Resources?LocationID={courseId}&LocationType=1", $"{BaseUrl}/ContentArea/ContentArea.aspx?LocationID={courseId}&LocationType=1" })
        {
            try
            {
                var m = Regex.Match(await _http.GetStringAsync(u), @"(?i)FolderID=(\d+)");
                if (m.Success) return m.Groups[1].Value;
            }
            catch { }
        }
        return null;
    }

    public async Task<List<Element>> GetFolderItemsAsync(string folderId)
    {
        var map = await GetJsonAsync($"/restapi/resources/content/map/{folderId}/v1");
        var result = new List<Element>();
        FindElements(map, folderId, result);
        return result;
    }

    // Ligner objektet et ressource-element (har både en titel og et id)?
    static bool IsElementLike(JsonNode? n) =>
        n is JsonObject && Prop(n, "Title", "Name", "DisplayName") is not null
                        && Prop(n, "ElementId", "Id", "ResourceId", "FolderId", "LearningToolElementId", "ItemId") is not null;

    Element ToElement(JsonNode o)
    {
        var url = Str(Prop(o, "Url", "ContentUrl", "ElementUrl", "Href", "Link", "NavigateUrl"));
        var type = Str(Prop(o, "ElementType", "Type", "ResourceType", "ItemType", "Kind"));
        var icon = Str(Prop(o, "IconUrl", "Icon", "IconName"));
        var isFolder = Str(Prop(o, "IsFolder")).Equals("true", StringComparison.OrdinalIgnoreCase)
                    || Regex.IsMatch(type, "(?i)folder")
                    || Regex.IsMatch(url, @"(?i)(ContentMap|Resources|Folder\w*\.aspx)\?FolderID=")
                    || Regex.IsMatch(icon, @"(?i)/folder\.");
        var fid = "";
        if (isFolder)
        {
            fid = Str(Prop(o, "FolderId", "ElementId", "Id"));
            var m = Regex.Match(url, @"(?i)FolderID=(\d+)");
            if (m.Success) fid = m.Groups[1].Value;
        }
        return new Element
        {
            Id = Str(Prop(o, "ElementId", "Id", "ResourceId", "LearningToolElementId", "ItemId", "FolderId")),
            Title = Str(Prop(o, "Title", "Name", "DisplayName")),
            Type = type,
            IsFolder = isFolder,
            FolderId = fid,
            Url = Absolute(url, BaseUrl),
        };
    }

    // Går ikke ned i selve elementerne, undtagen den mappe vi står i (hvis svaret indeholder mappen selv med børn)
    void FindElements(JsonNode? node, string currentFolderId, List<Element> result)
    {
        switch (node)
        {
            case JsonArray arr:
                foreach (var x in arr) FindElements(x, currentFolderId, result);
                return;
            case JsonObject obj:
                if (IsElementLike(obj))
                {
                    var e = ToElement(obj);
                    if (!(e.IsFolder && e.FolderId == currentFolderId)) { result.Add(e); return; }
                }
                foreach (var kv in obj)
                    if (kv.Value is JsonArray or JsonObject) FindElements(kv.Value, currentFolderId, result);
                return;
        }
    }

    #endregion

    #region Åbn element og hent fil

    public static bool IsItsl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && Regex.IsMatch(u.Host, @"(^|\.)itslearning\.");

    static string? Absolute(string? url, string baseUrl)
    {
        if (string.IsNullOrEmpty(url)) return null;
        try { return new Uri(new Uri(baseUrl), WebUtility.HtmlDecode(url).Trim()).AbsoluteUri; }
        catch { return null; }
    }

    static IEnumerable<string> Links(string html, string baseUrl, Regex rx)
    {
        foreach (Match m in rx.Matches(html))
        {
            var href = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            if (href.Length == 0 || Regex.IsMatch(href, "^(#|javascript:|mailto:|data:)")) continue;
            var abs = Absolute(href, baseUrl);
            if (abs is not null) yield return abs;
        }
    }

    /// <summary>Fejlsøgning: får en linje for hvert trin (bruges af fejlrapporten).</summary>
    public Action<string>? Trace { get; set; }
    /// <summary>Fejlsøgning: får hver side der bliver læst (adresse, html).</summary>
    public Action<string, string>? TraceHtml { get; set; }

    void Log(string line) => Trace?.Invoke(line);

    // Svarer til at klikke "Åbn"/"Download": følger iframes (op til 4 niveauer) til fil-linket
    public async Task<Resolved> ResolveAsync(string url, CancellationToken ct = default)
    {
        string? download = null, html = null, next = url;
        var finalUrl = url;
        for (var i = 0; i < 4 && next is not null; i++)
        {
            Log($"[trin {i + 1}] GET {next}");
            using var resp = await _http.GetAsync(next, HttpCompletionOption.ResponseHeadersRead, ct);
            var final = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? next;
            var type = resp.Content.Headers.ContentType?.MediaType;
            Log($"         -> {(int)resp.StatusCode} {resp.StatusCode}, type={type ?? "-"}, længde={resp.Content.Headers.ContentLength?.ToString() ?? "-"}, endte på {final}");
            resp.EnsureSuccessStatusCode();
            if (i == 0) finalUrl = final;
            if (!IsItsl(final)) { Log("         eksternt link (ikke itslearning), stopper"); break; }

            if (!string.IsNullOrEmpty(type) && !type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            {
                Log("         svaret er selve filen");
                download = final;
                break;
            }

            html = await resp.Content.ReadAsStringAsync(ct);
            TraceHtml?.Invoke(final, html);

            // Aflevering: siden har flere filer (egen aflevering, lærerens opgavefiler, feedback)
            var attachments = Attachments.Parse(html, final);
            if (attachments.Count > 0)
            {
                Log($"         aflevering med {attachments.Count} filer");
                foreach (var a in attachments) Log($"           {a.Section}: {a.Name} -> {a.Url}");
                return new Resolved(null, html, finalUrl, null, attachments);
            }

            var links = Links(html, final, LinkRx).Where(l => IsItsl(l) && !StaticRx.IsMatch(l)).ToList();
            // JSON-indlejrede links (fx "DownloadUrl":"https:\/\/filecache...")
            foreach (Match m in EmbeddedRx.Matches(html))
                links.Add(m.Groups[1].Value.Replace("\\/", "/").Replace("\\u0026", "&"));
            var candidates = links.Where(l => DownloadRx.IsMatch(l)).ToList();
            Log($"         html {html.Length} tegn, {links.Count} itslearning-links, {candidates.Count} ligner download-links");
            foreach (var c in candidates.Take(10)) Log($"           {(InlineRx.IsMatch(c) ? "(springes over, inline) " : "")}{c}");
            download = links.FirstOrDefault(l => DownloadRx.IsMatch(l) && !InlineRx.IsMatch(l));
            if (download is not null) { Log($"         valgt download-link: {download}"); break; }

            // Office-filer (pptx/docx/xlsx) vises via Office Online (WOPI); filen ligger på <WOPISrc>/contents
            if (await WopiAsync(html, ct) is { } wopi)
            {
                Log($"         Office-fil via WOPI, filnavn={wopi.FileName ?? "-"}: {wopi.Url}");
                return new Resolved(wopi.Url, html, finalUrl, wopi.FileName);
            }

            next = Links(html, final, IframeRx).FirstOrDefault(IsItsl);
            Log(next is null ? "         ingen iframe at følge, stopper" : $"         følger iframe: {next}");
        }
        Log(download is null ? "Resultat: intet download-link fundet (gemmes som side/link)" : $"Resultat: {download}");
        return new Resolved(download, html, finalUrl);
    }

    static readonly Regex WopiTokenRx = new(@"(?i)accessTokenInput\.value\s*=\s*['""]([^'""]+)['""]");
    static readonly Regex WopiSrcRx = new(@"(?i)WOPISrc(?:=|\\x253d|%3d)([^&'""\\]+(?:\\x25[0-9a-f]{2}[^&'""\\]*)*)");

    async Task<(string Url, string? FileName)?> WopiAsync(string html, CancellationToken ct)
    {
        var tok = WopiTokenRx.Match(html);
        var src = WopiSrcRx.Match(html);
        if (!tok.Success || !src.Success) return null;
        // WOPISrc står JS- og URL-kodet (fx https\x253a\x252f\x252f...)
        var u = Regex.Replace(src.Groups[1].Value, @"(?i)\\x([0-9a-f]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        for (var i = 0; i < 3 && Regex.IsMatch(u, "%[0-9a-fA-F]{2}"); i++) u = Uri.UnescapeDataString(u);
        if (!IsItsl(u)) return null;
        var q = "access_token=" + Uri.EscapeDataString(tok.Groups[1].Value);
        string? name = null;
        try   // CheckFileInfo giver det rigtige filnavn
        {
            var info = JsonNode.Parse(await _http.GetStringAsync($"{u}?{q}", ct));
            name = Str(Prop(info, "BaseFileName"));
        }
        catch { }
        return ($"{u}/contents?{q}", string.IsNullOrEmpty(name) ? null : name);
    }

    static string ExtensionFrom(string? contentDisposition, Uri? uri)
    {
        string? name = null;
        if (contentDisposition is not null)
        {
            var star = Regex.Match(contentDisposition, @"filename\*\s*=\s*[^']*''([^;]+)");
            var plain = Regex.Match(contentDisposition, @"filename\s*=\s*""?([^"";]+)""?");
            if (star.Success) name = Uri.UnescapeDataString(star.Groups[1].Value.Trim('"', ' '));
            else if (plain.Success) name = plain.Groups[1].Value;
        }
        if (name is null && uri is not null) name = Uri.UnescapeDataString(uri.Segments[^1]);
        return Names.Extension(name);
    }

    /// <summary>Henter filen. <paramref name="target"/> får (filnavn uden endelse, endelse) og returnerer stien.
    /// Returnerer null hvis svaret er en HTML-side og ikke en fil.</summary>
    public async Task<string?> DownloadAsync(string url, string title, Func<string, string, string> target,
                                             IProgress<(long Done, long? Total)>? progress = null, CancellationToken ct = default,
                                             string? fileName = null)
    {
        Log($"[download] GET {url}");
        using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        var cd = resp.Content.Headers.ContentDisposition?.ToString();
        Log($"         -> {(int)resp.StatusCode} {resp.StatusCode}, type={resp.Content.Headers.ContentType?.MediaType ?? "-"}, " +
            $"længde={resp.Content.Headers.ContentLength?.ToString() ?? "-"}, disposition={cd ?? "-"}, endte på {resp.RequestMessage?.RequestUri}");
        resp.EnsureSuccessStatusCode();
        // HTML er kun en fejl-/login-side, hvis det ikke tydeligt er sendt som en fil (fx en uploadet .html-fil)
        if ((resp.Content.Headers.ContentType?.MediaType ?? "").StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
            && !Regex.IsMatch(cd ?? "", "(?i)(attachment|filename)")
            && !(Names.Extension(fileName ?? title) is ".html" or ".htm"
                 && Regex.IsMatch(url, @"(?i)(downloadredirect|isDownloadRequest=1|/contents\?access_token=)")))
        {
            Log("         svaret er en HTML-side, ikke en fil");
            return null;
        }

        // Navnet tages fra titlen (korrekt æøå), endelsen fra serveren
        var ext = ExtensionFrom(cd, resp.RequestMessage?.RequestUri);
        if (ext == "" && fileName is not null) ext = Names.Extension(fileName);
        if (ext == "") ext = ExtensionFrom(null, new Uri(url));
        if (ext == "") ext = Names.Extension(title);
        var path = target(Names.BaseFor(title, ext), ext);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var tmp = path + ".itscopy.part";
        try
        {
            var total = resp.Content.Headers.ContentLength;
            long done = 0;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(tmp))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    progress?.Report((done, total));
                }
            }
            Log($"         modtog {done} bytes{(total is { } t ? $" af {t}" : "")}");
            // Lukker serveren forbindelsen for tidligt, er filen kun hentet halvt: gem den ikke som færdig
            if (total is { } expected && done != expected)
                throw new IOException(Lang.T("client.partial", done, expected));
            File.Move(tmp, path, true);
            return path;
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    #endregion
}
