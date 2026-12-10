using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;

namespace AudioDrop;

internal static class ThumbnailLoader
{
    private static readonly HttpClient http = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    };
    private static readonly SemaphoreSlim slots = new(1);

    internal static Uri? GetThumbnailUri(string url)
    {
        var normalized = MainWindow.NormalizeVideoUrl(url);
        return normalized is null ? null : new Uri($"https://i.ytimg.com/vi/{normalized[^11..]}/mqdefault.jpg");
    }

    internal static async Task<BitmapSource?> LoadAsync(string url, CancellationToken token)
    {
        var uri = GetThumbnailUri(url);
        if (uri is null) return null;
        await slots.WaitAsync(token);
        try
        {
            var bytes = await http.GetByteArrayAsync(uri, token);
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 192;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or NotSupportedException or ArgumentException or OperationCanceledException or FileFormatException or InvalidOperationException)
        {
            // A missing preview must never prevent downloading the audio.
            return null;
        }
        finally { slots.Release(); }
    }
}
