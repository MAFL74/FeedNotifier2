using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FeedNotifier2;

internal static class WebMarkup
{
    private static readonly Regex Attribute = new(
        """\s+([a-z][\w:-]*)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'<>]+))""",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    internal static Dictionary<string, string> Attributes(string tag)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Attribute.Matches(tag))
        {
            var value = match.Groups.Cast<Group>().Skip(2).First(group => group.Success).Value;
            result.TryAdd(match.Groups[1].Value, WebUtility.HtmlDecode(value));
        }
        return result;
    }

    internal static async Task<string> ReadTextAsync(HttpContent content, int maximumCharacters,
        CancellationToken cancellationToken, bool headOnly = false)
    {
        using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var text = new StringBuilder();
        var buffer = new char[8192];
        while (text.Length < maximumCharacters)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, maximumCharacters - text.Length)),
                cancellationToken).ConfigureAwait(false);
            if (count == 0)
                break;
            var start = Math.Max(0, text.Length - 7);
            text.Append(buffer, 0, count);
            if (headOnly && text.ToString(start, text.Length - start).Contains("</head", StringComparison.OrdinalIgnoreCase))
                break;
        }
        return text.ToString();
    }
}
