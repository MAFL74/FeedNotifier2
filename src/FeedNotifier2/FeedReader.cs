using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace FeedNotifier2;

internal record FeedItem(string Key, string Title, string? Link, string Author, string Summary, DateTimeOffset? Published,
    string? ImageUrl = null, string? PublisherUrl = null, string? PublisherName = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayTitle => Title.Length == 0 ? Texts.T("Untitled") : Title;
    [System.Text.Json.Serialization.JsonIgnore]
    public ThumbnailSource? Preview => ImageUrl is null && Link is null
        ? null : new ThumbnailSource(ImageUrl, Link, PublisherUrl, PublisherName, Title);
}
internal record FeedSnapshot(string Title, IReadOnlyList<FeedItem> Items, string? ETag, DateTimeOffset? LastModified,
    string? Website);
internal sealed class FeedFormatException(string key) : FormatException
{
    public string Key { get; } = key;
}

internal sealed class FeedReader : IDisposable
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Atom03 = "http://purl.org/atom/ns#";
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Media = "http://search.yahoo.com/mrss/";
    private static readonly Regex HtmlImage = new(
        """<img\b[^<>]*?\s+src\s*=\s*(?:"([^"]+)"|'([^']+)'|([^\s"'<>]+))""",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    });

    public static Uri? WebUri(string? value, Uri? basis = null)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var uri = basis is null
            ? (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var absolute) ? absolute : null)
            : (Uri.TryCreate(basis, value.Trim(), out var relative) ? relative : null);
        return uri is { Scheme: "https" or "http" } && uri.UserInfo.Length == 0 ? uri : null;
    }

    public async Task<FeedSnapshot?> ReadAsync(
        Uri url, string? etag, DateTimeOffset? lastModified, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"FeedNotifier2/{BuildInfo.Version}");
        request.Headers.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml, text/xml, */*;q=0.2");
        if (etag is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        request.Headers.IfModifiedSince = lastModified;

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified)
            return null;
        response.EnsureSuccessStatusCode();

        // Bound the downloaded body as well as the decoded XML.
        await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersInDocument = 8 * 1024 * 1024
        });
        var xml = await XDocument.LoadAsync(reader, LoadOptions.None, timeout.Token).ConfigureAwait(false);
        return Parse(xml, response.RequestMessage?.RequestUri ?? url,
            response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
    }

    internal static FeedSnapshot Parse(XDocument xml, Uri url, string? etag = null, DateTimeOffset? lastModified = null)
    {
        var root = xml.Root ?? throw new FeedFormatException("NoXml");
        var isAtom = root.Name == Atom + "feed" || root.Name == Atom03 + "feed";
        var isRdf = root.Name == Rdf + "RDF";
        var channel = isAtom ? root : Child(root, "channel");
        if (channel is null || (!isAtom && !isRdf && root.Name.LocalName != "rss"))
            throw new FeedFormatException("UnsupportedFeed");

        var title = Plain(Value(channel, "title"), 160);
        var website = isAtom
            ? Children(channel, "link").Where(element => (string?)element.Attribute("rel") is null or "alternate")
                .Select(element => ResolveLink(element, (string?)element.Attribute("href"), url))
                .FirstOrDefault(link => link is not null)
            : ResolveLink(Child(channel, "link"), Value(channel, "link"), url);
        var entries = Children(isAtom || !isRdf ? channel : root, isAtom ? "entry" : "item");
        var items = entries.Select(entry => ParseItem(entry, channel, url, isAtom))
            .DistinctBy(item => item.Key)
            .ToList();
        return new FeedSnapshot(title, items, etag, lastModified, website?.AbsoluteUri);
    }

    private static FeedItem ParseItem(XElement entry, XElement channel, Uri url, bool isAtom)
    {
        var rawTitle = Value(entry, "title");
        var rawDate = Value(entry, "pubDate", "published", "issued", "date", "updated", "modified");
        var rawSummary = Value(entry, "description", "summary", "encoded", "content");
        var published = DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date : (DateTimeOffset?)null;
        var author = Child(entry, "author") ?? (isAtom ? Child(channel, "author") : null);
        var authorName = author is null ? Value(entry, "creator") : Value(author, "name") ?? author.Value;
        var link = isAtom
            ? Children(entry, "link")
                .Where(element => (string?)element.Attribute("rel") is null or "alternate")
                .Select(element => ResolveLink(element, (string?)element.Attribute("href"), url))
                .FirstOrDefault(candidate => candidate is not null)
            : ResolveLink(Child(entry, "link"), Value(entry, "link"), url);

        var guid = Child(entry, "guid");
        if (!isAtom && link is null && guid is not null &&
            !string.Equals((string?)guid.Attribute("isPermaLink"), "false", StringComparison.OrdinalIgnoreCase))
            link = ResolveLink(guid, guid.Value, url);

        var id = (Value(entry, "id", "guid") ?? (string?)entry.Attribute(Rdf + "about"))?.Trim();
        var key = !string.IsNullOrEmpty(id) ? "id:" + id
            : link is not null ? "url:" + link
            : "body:" + string.Join("\n", rawTitle, rawDate, rawSummary);
        key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));

        var title = Plain(rawTitle, 300);
        var source = Child(entry, "source");
        var publisher = !isAtom ? ResolveLink(source, (string?)source?.Attribute("url"), url) : null;
        var publisherName = publisher is null ? null : Plain(source?.Value, 120);
        return new FeedItem(key, title, link?.AbsoluteUri,
            Plain(authorName, 120), Plain(rawSummary, 1000), published, FindImage(entry, url)?.AbsoluteUri,
            publisher?.AbsoluteUri, string.IsNullOrEmpty(publisherName) ? null : publisherName);
    }

    private static Uri? FindImage(XElement entry, Uri url)
    {
        var media = entry.Elements().Concat(entry.Elements(Media + "group").SelectMany(group => group.Elements()));
        var thumbnail = media.FirstOrDefault(element => element.Name == Media + "thumbnail");
        if (ResolveLink(thumbnail, (string?)thumbnail?.Attribute("url"), url) is { } small)
            return small;

        foreach (var element in media)
        {
            var type = (string?)element.Attribute("type");
            if (!(type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true ||
                  (string?)element.Attribute("medium") == "image"))
                continue;
            if (element.Name == Media + "content" || element.Name.LocalName == "enclosure" ||
                (element.Name.LocalName == "link" && (string?)element.Attribute("rel") == "enclosure"))
            {
                if (ResolveLink(element, (string?)element.Attribute("url") ?? (string?)element.Attribute("href"), url) is { } enclosure)
                    return enclosure;
            }
        }

        foreach (var field in entry.Elements().Where(element => element.Name.LocalName is "description" or "summary" or "encoded" or "content"))
        {
            var image = field.Descendants().FirstOrDefault(element => element.Name.LocalName == "img");
            if (ResolveLink(image, (string?)image?.Attribute("src"), url) is { } embedded)
                return embedded;
            var html = field.Value;
            var match = HtmlImage.Match(html.Length <= 131072 ? html : html[..131072]);
            if (!match.Success)
                continue;
            var source = match.Groups.Cast<Group>().Skip(1).First(group => group.Success).Value;
            if (ResolveLink(field, WebUtility.HtmlDecode(source), url) is { } htmlImage)
                return htmlImage;
        }
        return null;
    }

    private static Uri? ResolveLink(XElement? element, string? value, Uri url)
    {
        if (element is null)
            return null;
        foreach (var ancestor in element.AncestorsAndSelf().Reverse())
            url = WebUri((string?)ancestor.Attribute(XNamespace.Xml + "base"), url) ?? url;
        return WebUri(value, url);
    }

    private static IEnumerable<XElement> Children(XElement element, string name) =>
        element.Elements().Where(child => child.Name.LocalName == name);

    private static XElement? Child(XElement element, string name) => Children(element, name).FirstOrDefault();

    private static string? Value(XElement element, params string[] names) =>
        names.Select(name => Child(element, name)?.Value).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static string Plain(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var cleaned = WebUtility.HtmlDecode(Regex.Replace(text, "<[^<>]*>", " ", RegexOptions.NonBacktracking));
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return cleaned.Length <= maxLength ? cleaned : cleaned[..(maxLength - 1)].TrimEnd() + "…";
    }

    public void Dispose() => client.Dispose();
}
