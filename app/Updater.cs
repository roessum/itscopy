using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json.Nodes;

namespace ItsCopy;

record UpdateInfo(Version Version, string Tag, string DownloadUrl, string AssetName, string PageUrl);

// Tjekker GitHub Releases for en nyere version og udskifter exe-filen.
// Virker kun når repoet er offentligt (API'et svarer 404 på private repos uden login).
static class Updater
{
    const string Repo = "roessum/itscopy";

    public static Version Current =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    static HttpClient NewHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("itscopy", Current.ToString()));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    /// <summary>Nyere release, eller null hvis man har den nyeste. Kaster ved netværksfejl når <paramref name="throwOnError"/>.</summary>
    public static async Task<UpdateInfo?> CheckAsync(bool throwOnError = false)
    {
        try
        {
            using var http = NewHttp();
            var rel = JsonNode.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
            var tag = rel?["tag_name"]?.GetValue<string>() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || latest <= Current) return null;

            // Samme slags exe som den der kører (standalone eller den lille), ellers standalone
            var mine = Path.GetFileName(Environment.ProcessPath ?? "itscopy.exe");
            var assets = rel?["assets"]?.AsArray().Select(a => (Name: a?["name"]?.GetValue<string>() ?? "", Url: a?["browser_download_url"]?.GetValue<string>() ?? "")).ToList() ?? [];
            var asset = assets.FirstOrDefault(a => a.Name.Equals(mine, StringComparison.OrdinalIgnoreCase));
            if (asset.Url == "") asset = assets.FirstOrDefault(a => a.Name.Contains("standalone", StringComparison.OrdinalIgnoreCase));
            if (asset.Url == "") asset = assets.FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            if (asset.Url == "") return null;
            return new UpdateInfo(latest, tag, asset.Url, asset.Name, rel?["html_url"]?.GetValue<string>() ?? $"https://github.com/{Repo}/releases");
        }
        catch (Exception ex) when (!throwOnError)
        {
            _ = ex;
            return null;
        }
    }

    /// <summary>Henter den nye exe, bytter den ud med den kørende og starter den nye.</summary>
    public static async Task ApplyAsync(UpdateInfo info, IProgress<double>? progress = null)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Kan ikke finde programfilen.");
        var tmp = exe + ".new";
        try { File.WriteAllBytes(tmp, []); }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Har ikke lov til at skrive i {Path.GetDirectoryName(exe)}. Flyt itscopy til fx Skrivebord eller Dokumenter.");
        }
        using (var http = NewHttp())
        using (var resp = await http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(tmp);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report(100.0 * done / total.Value);
            }
        }

        // En kørende exe kan ikke overskrives, men godt omdøbes. Den nye lægges samme sted som den gamle.
        var old = exe + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            File.Move(tmp, exe);
        }
        catch (UnauthorizedAccessException)
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            throw new InvalidOperationException($"Har ikke lov til at skrive i {Path.GetDirectoryName(exe)}. Flyt itscopy til fx Skrivebord eller Dokumenter.");
        }
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
    }

    /// <summary>Rydder op efter en tidligere opdatering.</summary>
    public static void Cleanup()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            foreach (var f in new[] { exe + ".old", exe + ".new" })
                if (File.Exists(f)) File.Delete(f);
        }
        catch { }
    }
}
