using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using static RssTray.Texts;

namespace RssTray;

internal sealed class AppState
{
    public List<Subscription> Feeds { get; set; } = [];
    public List<Notification> History { get; set; } = [];
    public PopupOptions Popups { get; set; } = new();
    public string Language { get; set; } = "en";
    public AppearanceMode Theme { get; set; }
    public string? AccentColor { get; set; }
    public bool Paused { get; set; }
    public int HistoryLimit { get; set; } = 200;
    public string GlobalInclude { get; set; } = "";
    public string GlobalExclude { get; set; } = "";
}

[JsonConverter(typeof(JsonStringEnumConverter<AppearanceMode>))]
internal enum AppearanceMode
{
    FollowSystem,
    Light,
    Dark
}

internal sealed class Subscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    public string DiscoveredName { get; set; } = "";
    public string? Website { get; set; }
    public bool PublisherMetadataLoaded { get; set; }
    public int Minutes { get; set; } = 5;
    public bool Enabled { get; set; } = true;
    public string Include { get; set; } = "";
    public string Exclude { get; set; } = "";
    public bool UseGlobalFilters { get; set; } = true;
    public bool MuteNotifications { get; set; }
    public bool Initialized { get; set; }
    public List<string> Seen { get; set; } = [];
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
    [JsonIgnore] public LocalizedMessage? Error { get; set; }
    [JsonIgnore] public DateTimeOffset NextCheck { get; set; }
    [JsonIgnore] public bool Checking { get; set; }
    [JsonIgnore] public string DisplayName => Name.Length > 0 ? Name
        : DiscoveredName.Length > 0 ? DiscoveredName : FeedReader.WebUri(Url)?.Host ?? Url;
    [JsonIgnore] public string Interval => Minutes == 1 ? T("EveryMinute") : T("EveryMinutes", Minutes);
    [JsonIgnore] public string Status => T(!Enabled ? "Off" : Checking ? "Checking"
        : Error is not null ? "Error" : CheckedAt is null ? "Waiting" : "Active");
}

internal sealed record Notification(Guid FeedId, string Source, FeedItem Item, DateTimeOffset ReceivedAt,
    bool Unread = false, bool PendingRecap = false, bool Dismissed = false, string? Website = null)
{
    [JsonIgnore] public string DisplaySource => Item.PublisherName ?? Source;
    [JsonIgnore] public (Guid Feed, string Key) Identity => (FeedId, Item.Key);
}

[JsonConverter(typeof(JsonStringEnumConverter<PopupMode>))]
internal enum PopupMode
{
    Standard,
    Minimal,
    Limited,
    Extended
}

internal sealed class PopupOptions
{
    public int Seconds { get; set; } = 10;
    public int Corner { get; set; }
    public int VerticalOffset { get; set; }
    public int Width { get; set; } = 380;
    public int Height { get; set; } = 220;
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public int TextWidth { get; set; }
    public int TextHeight { get; set; }
    public PopupMode Mode { get; set; }
    public bool MagnifyOnHover { get; set; }
    public int HoverMagnificationPercent { get; set; } = 20;
    public const int MaxHoverMagnification = 100;
    public bool Sound { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public int OpacityPercent { get; set; } = 100;
    public bool ShowImages { get; set; } = true;
    public bool ShowScrollBar { get; set; } = true;
    public int ResumeSeconds { get; set; } = 5;
    public const string DefaultFontFamily = "Segoe UI";
    public const int MinFontSize = 10;
    public const int MaxHeadlineSize = 36;
    public const int MaxBodySize = 28;
    public string FontFamily { get; set; } = DefaultFontFamily;
    public int HeadlineSize { get; set; } = 16;
    public int BodySize { get; set; } = 13;
    [JsonIgnore] public FontFamily ArticleFont => new(string.IsNullOrWhiteSpace(FontFamily) ? DefaultFontFamily : FontFamily);
    [JsonIgnore] public double ArticleHeadlineSize => Math.Clamp(HeadlineSize, MinFontSize, MaxHeadlineSize);
    [JsonIgnore] public double ArticleBodySize => Math.Clamp(BodySize, MinFontSize, MaxBodySize);
}

internal sealed class StateStore
{
    private readonly string path;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public StateStore(string directory) => path = Path.Combine(directory, "state.json");

    public AppState Load() => File.Exists(path)
        ? Read(path) : new AppState();

    public AppState LoadOrMigrate(params string[] previousDirectories)
    {
        if (File.Exists(path))
            return Read(path);

        foreach (var directory in previousDirectories)
        {
            var previousPath = Path.Combine(directory, "state.json");
            if (!File.Exists(previousPath))
                continue;
            var state = Read(previousPath);
            Save(state);
            return state;
        }
        return new AppState();
    }

    private static AppState Read(string source) =>
        JsonSerializer.Deserialize<AppState>(File.ReadAllText(source), JsonOptions)
        ?? throw new JsonException("Tom innstillingsfil.");

    public void Save(AppState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, state, JsonOptions);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
