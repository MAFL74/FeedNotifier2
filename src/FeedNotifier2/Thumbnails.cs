using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace FeedNotifier2;

internal sealed class ThumbnailCache : IDisposable
{
    private readonly string directory;
    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxAutomaticRedirections = 5
    });
    private readonly ArticlePreviews previews;
    private readonly SemaphoreSlim downloads = new(4);
    private readonly object gate = new();
    private HashSet<string> allowed = [];
    private readonly Dictionary<ThumbnailSource, DateTimeOffset> missing = [];
    private int generation;
    private const int MaxBytes = 5 * 1024 * 1024;

    public ThumbnailCache(string directory, CancellationToken stopping)
    {
        this.directory = directory;
        previews = new ArticlePreviews(client, stopping);
    }

    private static string FileName(string url) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    public void Retain(IEnumerable<string?> urls)
    {
        var names = urls.OfType<string>().Select(FileName).ToHashSet();
        lock (gate)
        {
            if (allowed.SetEquals(names) && generation > 0)
                return;
            if (generation == 0 || !allowed.IsSubsetOf(names))
                generation++;
            allowed = names;
            foreach (var source in missing.Where(entry => entry.Value <= DateTimeOffset.UtcNow ||
                         entry.Key.CacheKey is not { } key || !allowed.Contains(FileName(key))).Select(entry => entry.Key).ToArray())
                missing.Remove(source);
            try
            {
                if (Directory.Exists(directory))
                    foreach (var file in Directory.EnumerateFiles(directory))
                        if (Path.GetExtension(file) is ".png" or ".jpg" && !allowed.Contains(Path.GetFileNameWithoutExtension(file)))
                            File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public async Task<BitmapSource?> LoadAsync(ThumbnailSource source, CancellationToken cancelled)
    {
        if (source.CacheKey is not { } key)
            return null;
        var name = FileName(key);
        var path = Path.Combine(directory, name);
        int revision;
        lock (gate)
        {
            if (!allowed.Contains(name))
                return null;
            if (missing.TryGetValue(source, out var retry) && retry > DateTimeOffset.UtcNow)
                return null;
            revision = generation;
        }
        try
        {
            if (await ReadCachedAsync(path, cancelled).ConfigureAwait(false) is { } cached)
                return cached;

            await downloads.WaitAsync(cancelled).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancelled);
                timeout.CancelAfter(TimeSpan.FromSeconds(16));
                if (await ReadCachedAsync(path, timeout.Token).ConfigureAwait(false) is { } downloaded)
                    return downloaded;
                BitmapSource? bitmap = null;
                if (FeedReader.WebUri(source.ImageUrl) is { } supplied)
                    bitmap = await DownloadAsync(supplied, timeout.Token).ConfigureAwait(false);
                if (bitmap is null && !timeout.IsCancellationRequested)
                {
                    var alternatives = await previews.FindImagesAsync(source, timeout.Token).ConfigureAwait(false);
                    foreach (var image in alternatives)
                    {
                        bitmap = await DownloadAsync(image, timeout.Token).ConfigureAwait(false);
                        if (bitmap is not null || timeout.IsCancellationRequested)
                            break;
                    }
                }
                if (bitmap is null)
                {
                    lock (gate)
                    {
                        if (!cancelled.IsCancellationRequested && revision == generation && allowed.Contains(name))
                            missing[source] = DateTimeOffset.UtcNow.AddMinutes(5);
                    }
                    return null;
                }
                lock (gate)
                {
                    if (!allowed.Contains(name) || revision != generation)
                        return bitmap;
                    try
                    {
                        Directory.CreateDirectory(directory);
                        var encoder = new JpegBitmapEncoder { QualityLevel = 78 };
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = new FileStream(path + ".jpg", FileMode.Create, FileAccess.Write, FileShare.None);
                        encoder.Save(file);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                return bitmap;
            }
            finally { downloads.Release(); }
        }
        catch (Exception ex) when (IsImageError(ex))
        {
            return null;
        }
    }

    private static async Task<BitmapSource?> ReadCachedAsync(string path, CancellationToken cancellationToken)
    {
        foreach (var extension in new[] { ".jpg", ".png" })
        {
            try
            {
                var file = path + extension;
                if (File.Exists(file) &&
                    Decode(await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false)) is { } bitmap)
                    return bitmap;
            }
            catch (Exception ex) when (IsImageError(ex)) { }
        }
        return null;
    }

    private async Task<BitmapSource?> DownloadAsync(Uri image, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            using var response = await client.GetAsync(image, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxBytes, timeout.Token).ConfigureAwait(false);
            return Decode(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (IsImageError(ex))
        {
            return null;
        }
    }

    private static bool IsImageError(Exception ex) => ex is IOException or UnauthorizedAccessException or HttpRequestException
        or OperationCanceledException or NotSupportedException or ArgumentException or FileFormatException
        or InvalidOperationException or System.Runtime.InteropServices.COMException;

    internal static BitmapSource? Decode(byte[] bytes, int maxDimension = 320)
    {
        // Decode only common raster formats at thumbnail size. A feed cannot supply an SVG or HTML image.
        ReadOnlySpan<byte> data = bytes;
        var webp = data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8);
        if (!data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
            !data.StartsWith(new byte[] { 255, 216, 255 }) && !data.StartsWith("GIF8"u8) && !webp)
            return null;

        using var stream = new MemoryStream(bytes, writable: false);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        if (frame.PixelWidth is < 1 or > 16000 || frame.PixelHeight is < 1 or > 16000)
            return null;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (frame.PixelWidth >= frame.PixelHeight)
            image.DecodePixelWidth = Math.Min(frame.PixelWidth, maxDimension);
        else
            image.DecodePixelHeight = Math.Min(frame.PixelHeight, maxDimension);
        image.EndInit();
        image.Freeze();
        return image;
    }

    public void Dispose() => client.Dispose();
}

public sealed class ArticleThumbnail : Image
{
    public static readonly DependencyProperty PreviewProperty = DependencyProperty.Register(
        nameof(Preview), typeof(ThumbnailSource), typeof(ArticleThumbnail),
        new PropertyMetadata(null, (element, _) => ((ArticleThumbnail)element).Refresh()));

    private CancellationTokenSource? request;
    public ThumbnailSource? Preview
    {
        get => (ThumbnailSource?)GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    public ArticleThumbnail()
    {
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => Stop();
    }

    private void Stop()
    {
        request?.Cancel();
        request?.Dispose();
        request = null;
    }

    private async void Refresh()
    {
        Stop();
        Source = null;
        Visibility = Visibility.Collapsed;
        if (!IsLoaded || Preview is not { } preview || Application.Current is not App app)
            return;
        request = new CancellationTokenSource();
        var token = request.Token;
        var image = await Task.Run(() => app.Thumbnails.LoadAsync(preview, token));
        if (!token.IsCancellationRequested && image is not null)
        {
            Source = image;
            Visibility = Visibility.Visible;
        }
    }
}
