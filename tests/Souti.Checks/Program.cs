using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using AudioDrop;

internal static class Program
{
    private static int count;
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("OK : " + name);
        count++;
    }

    public static async Task<int> Main()
    {
        try
        {
            var normalize = typeof(MainWindow).GetMethod("NormalizeVideoUrl", BindingFlags.Static | BindingFlags.NonPublic)!;
            string? Normalize(string text) => (string?)normalize.Invoke(null, [text]);
            const string expected = "https://www.youtube.com/watch?v=abcdefghijk";
            foreach (var url in new[] {
                "https://youtu.be/abcdefghijk?t=90&si=test",
                "https://m.youtube.com/watch?v=abcdefghijk&t=1m30s&list=abc",
                "https://music.youtube.com/watch?v=abcdefghijk",
                "https://www.youtube.com/shorts/abcdefghijk",
                "https://youtube.com/live/abcdefghijk",
                "https://youtube.com/embed/abcdefghijk" })
                Check(Normalize(url) == expected, "Lien normalisé : " + url);
            foreach (var url in new[] { "https://youtube.com/playlist?list=abc", "https://youtube.com.evil.test/watch?v=abcdefghijk", "file:///abcdefghijk", "https://youtu.be/too-short", "texte libre" })
                Check(Normalize(url) is null, "Lien refusé : " + url);

            var migrate = typeof(MainWindow).GetMethod("MigrateOutputFolder", BindingFlags.Static | BindingFlags.NonPublic)!;
            string Migrate(string path) => (string)migrate.Invoke(null, [path])!;
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            var newDefault = Path.Combine(music, "Souti");
            Check(Migrate(Path.Combine(music, "AudioDrop")) == newDefault, "Ancien dossier par défaut migré vers Souti");
            Check(Migrate(Path.Combine(music, "audiodrop") + Path.DirectorySeparatorChar) == newDefault, "Migration avec casse différente et séparateur final");
            var custom = Path.Combine(music, "Mes téléchargements", "AudioDrop");
            Check(Migrate(custom) == custom, "Dossier personnalisé conservé");
            Check(Migrate(newDefault) == newDefault, "Migration du dossier idempotente");

            var thumbnailType = typeof(MainWindow).Assembly.GetType("AudioDrop.ThumbnailLoader")!;
            var thumbnailUri = thumbnailType.GetMethod("GetThumbnailUri", BindingFlags.Static | BindingFlags.NonPublic)!;
            Uri? Preview(string url) => (Uri?)thumbnailUri.Invoke(null, [url]);
            Check(Preview("https://youtu.be/abcdefghijk?t=90")?.AbsoluteUri == "https://i.ytimg.com/vi/abcdefghijk/mqdefault.jpg", "Miniature du bon identifiant vidéo sans timestamp");
            Check(Preview("https://evil.test/watch?v=abcdefghijk") is null, "Aucune requête de miniature pour un lien invalide");

            var legacy = JsonSerializer.Deserialize<AppSettings>("{\"OutputFolder\":\"Music\",\"QualityIndex\":1}")!;
            Check(legacy.AutoUpdate, "Mise à jour activée par défaut pour les anciens réglages");
            var disabled = new AppSettings("Music", 1, false, DateTimeOffset.UtcNow);
            Check(!JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(disabled))!.AutoUpdate, "Préférence de désactivation conservée");

            var scratch = Path.Combine(Path.GetTempPath(), "Souti-checks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            var hashFile = Path.Combine(scratch, "payload.bin");
            await File.WriteAllTextAsync(hashFile, "contenu de vérification");
            var digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(hashFile)));
            var verify = typeof(ToolUpdater).GetMethod("VerifyHashAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            Task Verify(string hash) => (Task)verify.Invoke(null, [hashFile, hash, CancellationToken.None])!;
            await Verify(digest);
            Check(true, "Empreinte SHA-256 valide acceptée");
            try { await Verify(new string('0', 64)); throw new Exception("Empreinte invalide acceptée"); }
            catch (IOException) { Check(true, "Empreinte SHA-256 incorrecte refusée"); }

            var read = typeof(ToolUpdater).GetMethod("ReadGeneration", BindingFlags.Static | BindingFlags.NonPublic)!;
            ToolGeneration? Read() => (ToolGeneration?)read.Invoke(null, [scratch]);
            Check(Read() is null, "Aucun cache : recours aux outils inclus");
            await File.WriteAllTextAsync(Path.Combine(scratch, "active.json"), "json cassé");
            Check(Read() is null, "Pointeur corrompu ignoré");
            await File.WriteAllTextAsync(Path.Combine(scratch, "active.json"), JsonSerializer.Serialize(new ToolGeneration("../outside", "a", "b", "c")));
            Check(Read() is null, "Sortie du répertoire de cache refusée");
            var generationId = Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(Path.Combine(scratch, "active.json"), JsonSerializer.Serialize(new ToolGeneration(generationId, "a", "b", "c")));
            Check(Read() is null, "Génération incomplète ignorée");
            Directory.CreateDirectory(Path.Combine(scratch, generationId));
            foreach (var name in ToolUpdater.Executables) await File.WriteAllTextAsync(Path.Combine(scratch, generationId, name), "fixture");
            Check(Read()?.Directory == generationId, "Génération complète activée");
            Console.WriteLine($"{count} vérifications réussies.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
