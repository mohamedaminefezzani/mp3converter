using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AudioDrop;

public sealed record ToolGeneration(string Directory, string YtDlp, string Deno, string Ffmpeg);

public sealed class ToolUpdater
{
    private static readonly HttpClient http = CreateClient();
    internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Souti", "tools");
    private static readonly string pointer = Path.Combine(Root, "active.json");
    public static readonly string[] Executables = ["yt-dlp.exe", "ffmpeg.exe", "ffprobe.exe", "deno.exe"];

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Souti/1.1 (+https://github.com/mohamedaminefezzani/mp3converter)");
        return client;
    }

    internal static ToolGeneration? ReadGeneration(string? root = null)
    {
        root ??= Root;
        var activePointer = Path.Combine(root, "active.json");
        try
        {
            if (!File.Exists(activePointer)) return null;
            var generation = JsonSerializer.Deserialize<ToolGeneration>(File.ReadAllText(activePointer));
            if (generation is null || !Regex.IsMatch(generation.Directory, "^[a-f0-9]{32}$")) return null;
            return Executables.All(n => File.Exists(Path.Combine(root, generation.Directory, n))) ? generation : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static string? ActiveDirectory => ReadGeneration() is { } g ? Path.Combine(Root, g.Directory) : null;

    public async Task<string> UpdateAsync(IProgress<string> progress, CancellationToken token)
    {
        progress.Report("Recherche des versions des outils...");
        var yt = await ReleaseAsync("yt-dlp/yt-dlp", token);
        var deno = await ReleaseAsync("denoland/deno", token);
        var ff = await ReleaseAsync("GyanD/codexffmpeg", token);
        var ffAsset = ff.Assets.Single(a => Regex.IsMatch(a.Key, @"^ffmpeg-.+-essentials_build\.zip$"));
        var ffHash = ExtractHash(ff.Digests[ffAsset.Key]);
        var current = ReadGeneration();
        if (current is not null && current.YtDlp == yt.Tag && current.Deno == deno.Tag && current.Ffmpeg == ffHash)
            return "Outils à jour.";

        // Build a complete immutable generation. A failed download never replaces working tools.
        var id = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(Root, id);
        Directory.CreateDirectory(stage);
        var old = current is null ? null : Path.Combine(Root, current.Directory);
        if (old is not null)
        {
            foreach (var name in Executables) File.Copy(Path.Combine(old, name), Path.Combine(stage, name));
            if (Directory.Exists(Path.Combine(old, "licenses")))
                foreach (var file in Directory.GetFiles(Path.Combine(old, "licenses"), "*", SearchOption.AllDirectories))
                {
                    var destination = Path.Combine(stage, "licenses", Path.GetRelativePath(Path.Combine(old, "licenses"), file));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(file, destination);
                }
        }
        var licenses = Path.Combine(stage, "licenses");
        Directory.CreateDirectory(licenses);
        if (current?.YtDlp != yt.Tag)
        {
            progress.Report("Mise à jour de yt-dlp...");
            var sums = await TextAsync(yt.Assets["SHA2-256SUMS"], token);
            var match = Regex.Match(sums, @"(?m)^([a-fA-F0-9]{64})\s+\*?yt-dlp\.exe\s*$");
            if (!match.Success) throw new IOException("Empreinte de yt-dlp introuvable.");
            await DownloadAsync(yt.Assets["yt-dlp.exe"], Path.Combine(stage, "yt-dlp.exe"), match.Groups[1].Value, token);
            await File.WriteAllTextAsync(Path.Combine(licenses, "yt-dlp-LICENSE.txt"), await TextAsync($"https://raw.githubusercontent.com/yt-dlp/yt-dlp/{yt.Tag}/LICENSE", token), token);
        }
        if (current?.Deno != deno.Tag)
        {
            progress.Report("Mise à jour de Deno...");
            const string asset = "deno-x86_64-pc-windows-msvc.zip";
            var hash = ExtractHash(await TextAsync(deno.Assets[asset + ".sha256sum"], token));
            var archive = Path.Combine(stage, "deno.zip");
            await DownloadAsync(deno.Assets[asset], archive, hash, token);
            using var zip = ZipFile.OpenRead(archive);
            var entry = zip.GetEntry("deno.exe") ?? throw new IOException("Archive Deno incomplète.");
            entry.ExtractToFile(Path.Combine(stage, "deno.exe"), true);
            await File.WriteAllTextAsync(Path.Combine(licenses, "deno-LICENSE.md"), await TextAsync($"https://raw.githubusercontent.com/denoland/deno/{deno.Tag}/LICENSE.md", token), token);
        }
        if (current?.Ffmpeg != ffHash)
        {
            progress.Report("Mise à jour de FFmpeg (le premier téléchargement peut prendre un moment)...");
            var archive = Path.Combine(stage, "ffmpeg.zip");
            await DownloadAsync(ffAsset.Value, archive, ffHash, token);
            using var zip = ZipFile.OpenRead(archive);
            foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
            {
                var entry = zip.Entries.SingleOrDefault(e => e.FullName.EndsWith("/bin/" + name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new IOException("Archive FFmpeg incomplète.");
                entry.ExtractToFile(Path.Combine(stage, name), true);
            }
            foreach (var entry in zip.Entries.Where(e => e.Name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase)))
                entry.ExtractToFile(Path.Combine(licenses, "ffmpeg-" + entry.Name), true);
        }
        token.ThrowIfCancellationRequested();
        foreach (var name in Executables)
            if (!File.Exists(Path.Combine(stage, name)) || new FileInfo(Path.Combine(stage, name)).Length == 0)
                throw new IOException("Installation des outils incomplète.");
        var next = new ToolGeneration(id, yt.Tag, deno.Tag, ffHash);
        var temporary = Path.Combine(Root, id + ".json");
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(next), token);
        File.Move(temporary, pointer, true);
        // Archives are no longer needed after successful activation.
        foreach (var name in new[] { "deno.zip", "ffmpeg.zip" })
        {
            try { if (File.Exists(Path.Combine(stage, name))) File.Delete(Path.Combine(stage, name)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return "Outils mis à jour.";
    }

    private sealed record Release(string Tag, Dictionary<string, string> Assets, Dictionary<string, string> Digests);
    private static async Task<Release> ReleaseAsync(string repo, CancellationToken token)
    {
        using var json = JsonDocument.Parse(await TextAsync($"https://api.github.com/repos/{repo}/releases/latest", token));
        return new Release(json.RootElement.GetProperty("tag_name").GetString()!,
            json.RootElement.GetProperty("assets").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!, a => a.GetProperty("browser_download_url").GetString()!),
            json.RootElement.GetProperty("assets").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!, a => a.TryGetProperty("digest", out var digest) ? digest.GetString() ?? "" : ""));
    }

    private static async Task<string> TextAsync(string url, CancellationToken token)
    {
        RequireHttps(url);
        return await http.GetStringAsync(url, token);
    }

    internal static string ExtractHash(string text)
    {
        var value = Regex.Match(text, @"\b[a-fA-F0-9]{64}\b").Value;
        return value.Length == 64 ? value.ToUpperInvariant() : throw new IOException("Empreinte SHA-256 invalide.");
    }

    internal static async Task VerifyHashAsync(string path, string hash, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        if (!actual.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new IOException("Le fichier téléchargé ne correspond pas à son empreinte SHA-256.");
    }

    private static async Task DownloadAsync(string url, string target, string hash, CancellationToken token)
    {
        RequireHttps(url);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using (var file = File.Create(target))
            await response.Content.CopyToAsync(file, token);
        await VerifyHashAsync(target, hash, token);
    }

    private static void RequireHttps(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            throw new IOException("Adresse de mise à jour non sécurisée.");
    }
}
