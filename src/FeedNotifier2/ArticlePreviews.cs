using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace FeedNotifier2;

public sealed record ThumbnailSource(string? ImageUrl, string? ArticleUrl, string? PublisherUrl, string? PublisherName, string Title)
{
    internal string? CacheKey => ImageUrl ?? ArticleUrl;
}

internal sealed class ArticlePreviews(HttpClient client, CancellationToken stopping)
{
    private static readonly Regex MetaTag = new(@"<meta\b[^<>]*>",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static readonly XNamespace News = "http://www.google.com/schemas/sitemap-news/0.9";
    private static readonly XNamespace Image = "http://www.google.com/schemas/sitemap-image/1.1";
    private readonly Dictionary<Uri, (DateTimeOffset Expires, Task<PublishedArticle[]> Task)> publishers = [];

    private sealed record PublishedArticle(string Title, Uri Page, Uri? Image);

    internal async Task<Uri[]> FindImagesAsync(ThumbnailSource source, CancellationToken cancellationToken)
    {
        if (FeedReader.WebUri(source.ArticleUrl) is not { } page)
            return [];

        PublishedArticle? match = null;
        var isGoogleNews = page.IdnHost.Equals("news.google.com", StringComparison.OrdinalIgnoreCase);
        if (isGoogleNews && SiteIconCache.Origin(source.PublisherUrl) is { } publisher)
        {
            var title = source.Title;
            var suffix = " - " + source.PublisherName;
            if (!string.IsNullOrEmpty(source.PublisherName) && title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                title = title[..^suffix.Length];
            var normalized = Normalize(title);
            if (normalized.Length > 0)
            {
                var articles = await PublisherArticles(publisher).WaitAsync(cancellationToken).ConfigureAwait(false);
                var matches = articles.Where(article => article.Title == normalized).DistinctBy(article => article.Page)
                    .Take(2).ToArray();
                if (matches.Length == 1)
                    match = matches[0];
            }
        }

        var images = new List<Uri>();
        if (match?.Image is { } sitemapImage)
            images.Add(sitemapImage);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await client.GetAsync(match?.Page ?? page, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return images.ToArray();

            var target = response.RequestMessage?.RequestUri ?? page;
            if (isGoogleNews && (target.IdnHost.Equals("google.com", StringComparison.OrdinalIgnoreCase) ||
                target.IdnHost.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase)))
                return images.ToArray();

            var html = await WebMarkup.ReadTextAsync(response.Content, 262144, timeout.Token, headOnly: true)
                .ConfigureAwait(false);
            foreach (Match tag in MetaTag.Matches(html))
            {
                var attributes = WebMarkup.Attributes(tag.Value);
                var key = attributes.GetValueOrDefault("property") ?? attributes.GetValueOrDefault("name");
                if (key?.ToLowerInvariant() is "og:image" or "og:image:url" or "og:image:secure_url" or
                    "twitter:image" or "twitter:image:src")
                {
                    if (FeedReader.WebUri(attributes.GetValueOrDefault("content"), target) is { } image)
                        images.Add(image);
                }
            }
        }
        catch (Exception ex) when (IsPageError(ex)) { }
        return images.Distinct().Take(3).ToArray();
    }

    private Task<PublishedArticle[]> PublisherArticles(Uri site)
    {
        lock (publishers)
        {
            var now = DateTimeOffset.UtcNow;
            if (publishers.TryGetValue(site, out var entry) && (!entry.Task.IsCompleted || entry.Expires > now))
                return entry.Task;
            var result = FetchPublisherAsync(site);
            publishers[site] = (now.AddMinutes(10), result);
            return result;
        }
    }

    private async Task<PublishedArticle[]> FetchPublisherAsync(Uri site)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        var sitemapUrls = await FindSitemapsAsync(site, timeout.Token).ConfigureAwait(false);

        var articles = new List<PublishedArticle>();
        foreach (var sitemap in sitemapUrls)
        {
            var root = await ReadSitemapAsync(sitemap, timeout.Token).ConfigureAwait(false);
            var visited = new HashSet<Uri> { sitemap };
            if (root?.Name.LocalName == "sitemapindex")
            {
                var children = root.Elements().Where(element => element.Name.LocalName == "sitemap")
                    .OrderByDescending(element => SitemapLocation(element, site)?.PathAndQuery.Contains("news", StringComparison.OrdinalIgnoreCase) == true)
                    .ThenByDescending(element => element.Elements().FirstOrDefault(child => child.Name.LocalName == "lastmod")?.Value)
                    .Select(element => SitemapLocation(element, site)).OfType<Uri>()
                    .Where(visited.Add).Take(3);
                foreach (var child in children)
                    AddSitemapArticles(await ReadSitemapAsync(child, timeout.Token).ConfigureAwait(false), site, articles);
            }
            else
                AddSitemapArticles(root, site, articles);

            if (articles.Count > 0 || timeout.IsCancellationRequested)
                break;
        }
        return articles.ToArray();
    }

    private async Task<Uri[]> FindSitemapsAsync(Uri site, CancellationToken cancellationToken)
    {
        try
        {
            using var robots = await client.GetAsync(new Uri(site, "robots.txt"), HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            robots.EnsureSuccessStatusCode();
            var text = await WebMarkup.ReadTextAsync(robots.Content, 65536, cancellationToken).ConfigureAwait(false);
            var declared = text.Split('\n').Select(line => line.Trim())
                .Where(line => line.StartsWith("Sitemap:", StringComparison.OrdinalIgnoreCase))
                .Select(line => FeedReader.WebUri(line["Sitemap:".Length..], site)).OfType<Uri>()
                .Where(uri => SamePublisher(uri, site)).Distinct()
                .OrderByDescending(uri => uri.PathAndQuery.Contains("news", StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (declared.Length > 0)
                return declared;
        }
        catch (Exception ex) when (IsPageError(ex)) { }
        return [new Uri(site, "sitemap.xml")];
    }

    private async Task<XElement?> ReadSitemapAsync(Uri address, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return null;
        try
        {
            using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using var input = new MemoryStream(bytes, writable: false);
            using var compressed = bytes.AsSpan().StartsWith(new byte[] { 0x1f, 0x8b })
                ? new GZipStream(input, CompressionMode.Decompress) : null;
            using var xml = XmlReader.Create((Stream?)compressed ?? input, new XmlReaderSettings
            {
                Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 4 * 1024 * 1024
            });
            return (await XDocument.LoadAsync(xml, LoadOptions.None, cancellationToken).ConfigureAwait(false)).Root;
        }
        catch (Exception ex) when (IsPageError(ex) || ex is XmlException)
        {
            return null;
        }
    }

    private static void AddSitemapArticles(XElement? root, Uri site, List<PublishedArticle> found)
    {
        if (root?.Name.LocalName != "urlset")
            return;
        foreach (var entry in root.Elements().Where(element => element.Name.LocalName == "url"))
        {
            var title = (string?)entry.Element(News + "news")?.Element(News + "title");
            if (!string.IsNullOrWhiteSpace(title) && SitemapLocation(entry, site) is { } url)
                found.Add(new PublishedArticle(Normalize(title), url,
                    FeedReader.WebUri((string?)entry.Element(Image + "image")?.Element(Image + "loc"), url)));
        }
    }

    private static Uri? SitemapLocation(XElement entry, Uri site) =>
        FeedReader.WebUri(entry.Elements().FirstOrDefault(child => child.Name.LocalName == "loc")?.Value, site) is { } uri &&
        SamePublisher(uri, site) ? uri : null;

    private static bool SamePublisher(Uri a, Uri b) =>
        string.Equals(WithoutWww(a.IdnHost), WithoutWww(b.IdnHost), StringComparison.OrdinalIgnoreCase) &&
        (a.Port == b.Port || (a.IsDefaultPort && b.IsDefaultPort));

    private static string WithoutWww(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    private static string Normalize(string title) => string.Concat(title.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static bool IsPageError(Exception ex) =>
        ex is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException;
}
