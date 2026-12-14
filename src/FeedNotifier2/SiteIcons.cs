using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FeedNotifier2;

internal sealed class SiteIconCache(string directory, CancellationToken stopping) : IDisposable
{
    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        UseCookies = false,
        MaxAutomaticRedirections = 5,
        AutomaticDecompression = DecompressionMethods.All
    });
    private readonly Dictionary<Uri, (DateTimeOffset Started, Task<BitmapSource?> Result)> requests = [];
    private static readonly TimeSpan Freshness = TimeSpan.FromDays(7);
    private const int MaxIconBytes = 512 * 1024;

    private static readonly Regex LinkTag = new(@"<link\b[^<>]*>",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    // Scope the cache to the website origin even when articles use different paths.
    internal static Uri? Origin(string? address) => FeedReader.WebUri(address) is { } website
        ? new Uri(website.GetLeftPart(UriPartial.Authority) + "/") : null;

    internal Task<BitmapSource?> LoadAsync(Uri origin)
    {
        lock (requests)
        {
            var now = DateTimeOffset.UtcNow;
            if (requests.TryGetValue(origin, out var entry))
            {
                var freshFor = entry.Result.IsCompletedSuccessfully && entry.Result.Result is not null
                    ? Freshness : TimeSpan.FromMinutes(15);
                if (!entry.Result.IsCompleted || now - entry.Started < freshFor)
                    return entry.Result;
            }
            var result = Task.Run(() => LoadCoreAsync(origin));
            requests[origin] = (now, result);
            return result;
        }
    }

    private async Task<BitmapSource?> LoadCoreAsync(Uri origin)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(origin.AbsoluteUri)));
        var path = Path.Combine(directory, hash + ".png");
        BitmapSource? cached = null;
        try
        {
            if (File.Exists(path))
            {
                cached = ThumbnailCache.Decode(await File.ReadAllBytesAsync(path, stopping).ConfigureAwait(false), 64);
                if (cached is not null && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < Freshness)
                    return cached;
            }
        }
        catch (Exception ex) when (IsIconError(ex)) { }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var links = await ReadIconLinksAsync(origin, deadline.Token).ConfigureAwait(false);
        foreach (var candidate in links.Take(3).Append(new Uri(origin, "favicon.ico")).Distinct())
        {
            if (deadline.IsCancellationRequested)
                break;
            var bitmap = await DownloadAsync(candidate, deadline.Token).ConfigureAwait(false);
            if (bitmap is null)
                continue;

            try
            {
                Directory.CreateDirectory(directory);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
                encoder.Save(file);
            }
            catch (Exception ex) when (IsIconError(ex)) { }
            return bitmap;
        }
        return cached;
    }

    private async Task<Uri[]> ReadIconLinksAsync(Uri origin, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var response = await client.GetAsync(origin, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var html = await WebMarkup.ReadTextAsync(response.Content, 262144, timeout.Token, headOnly: true)
                .ConfigureAwait(false);

            var primary = new List<Uri>();
            var touch = new List<Uri>();
            var page = response.RequestMessage?.RequestUri ?? origin;
            foreach (Match tag in LinkTag.Matches(html))
            {
                var properties = WebMarkup.Attributes(tag.Value);
                if (!properties.TryGetValue("rel", out var rel) || !properties.TryGetValue("href", out var href) ||
                    FeedReader.WebUri(href, page) is not { } icon ||
                    icon.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                    (properties.TryGetValue("type", out var mediaType) &&
                     mediaType.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase)))
                    continue;

                var roles = rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (roles.Contains("icon", StringComparer.OrdinalIgnoreCase))
                    primary.Add(icon);
                else if (roles.Contains("apple-touch-icon", StringComparer.OrdinalIgnoreCase))
                    touch.Add(icon);
            }
            return primary.Concat(touch).ToArray();
        }
        catch (Exception ex) when (IsIconError(ex))
        {
            return [];
        }
    }

    private async Task<BitmapSource?> DownloadAsync(Uri url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxIconBytes, timeout.Token).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (!bytes.AsSpan().StartsWith(new byte[] { 0, 0, 1, 0 }))
                return ThumbnailCache.Decode(bytes, 64);

            using var stream = new MemoryStream(bytes, writable: false);
            var frame = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames.OrderBy(image => Math.Abs(image.PixelWidth - 32)).FirstOrDefault();
            frame?.Freeze();
            return frame;
        }
        catch (Exception ex) when (IsIconError(ex))
        {
            return null;
        }
    }

    private static bool IsIconError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or FormatException or NotSupportedException or ArgumentException
            or System.Runtime.InteropServices.COMException;

    public void Dispose() => client.Dispose();
}

public sealed class WebsiteIcon : Image
{
    public static readonly DependencyProperty WebsiteProperty = DependencyProperty.Register(
        nameof(Website), typeof(string), typeof(WebsiteIcon),
        new PropertyMetadata(null, (image, _) => ((WebsiteIcon)image).Refresh()));

    private Uri? currentOrigin;
    private int revision;

    public string? Website
    {
        get => (string?)GetValue(WebsiteProperty);
        set => SetValue(WebsiteProperty, value);
    }

    public WebsiteIcon()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        SetResourceReference(SourceProperty, "ThemeIcon");
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) =>
        {
            revision++;
            currentOrigin = null;
            SetResourceReference(SourceProperty, "ThemeIcon");
        };
    }

    private async void Refresh()
    {
        if (!IsLoaded || Application.Current is not App app)
            return;
        var origin = SiteIconCache.Origin(Website);
        if (origin == currentOrigin)
            return;
        currentOrigin = origin;
        var request = ++revision;
        SetResourceReference(SourceProperty, "ThemeIcon");
        if (origin is not null && await app.SiteIcons.LoadAsync(origin) is { } icon && revision == request)
            Source = icon;
    }
}
