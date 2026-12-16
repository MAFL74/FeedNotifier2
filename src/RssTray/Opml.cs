using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace RssTray;

internal static class Opml
{
    internal static List<Subscription> Read(string path, IEnumerable<Subscription> existing)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 8_000_000
        });
        var root = XDocument.Load(reader).Root;
        var body = root?.Elements().FirstOrDefault(element => element.Name.LocalName == "body");
        if (root?.Name.LocalName != "opml" || body is null)
            throw new XmlException(Texts.T("InvalidOpml"));

        var known = existing.Select(feed => FeedReader.WebUri(feed.Url)).OfType<Uri>().ToHashSet();
        var imported = new List<Subscription>();
        foreach (var outline in body.Descendants().Where(element => element.Name.LocalName == "outline"))
        {
            if (FeedReader.WebUri((string?)outline.Attribute("xmlUrl")) is not { } url || !known.Add(url))
                continue;
            var name = (string?)outline.Attribute("title") ?? (string?)outline.Attribute("text") ?? "";
            imported.Add(new Subscription { Url = url.AbsoluteUri, Name = name.Trim() });
        }
        return imported;
    }

    internal static void Write(string path, IEnumerable<Subscription> feeds)
    {
        var document = new XDocument(new XElement("opml", new XAttribute("version", "2.0"),
            new XElement("head", new XElement("title", "RSS Tray")),
            new XElement("body", feeds.Select(feed => new XElement("outline",
                new XAttribute("type", "rss"), new XAttribute("text", feed.DisplayName),
                new XAttribute("title", feed.DisplayName), new XAttribute("xmlUrl", feed.Url))))));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            document.Save(temporary);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
