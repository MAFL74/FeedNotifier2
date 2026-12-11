using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using static FeedNotifier2.Texts;

namespace FeedNotifier2;

internal sealed class AppState
{
    public List<Subscription> Feeds { get; set; } = [];
    public List<Notification> History { get; set; } = [];
    public PopupOptions Popups { get; set; } = new();
    public string Language { get; set; } = "en";
    public AppearanceMode Theme { get; set; }
    public string? AccentColor { get; set; }
    public bool Paused { get; set; }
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
    public int Minutes { get; set; } = 5;
    public bool Enabled { get; set; } = true;
    public string Include { get; set; } = "";
    public string Exclude { get; set; } = "";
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

internal sealed record Notification(Guid FeedId, string Source, FeedItem Item, DateTimeOffset ReceivedAt);

internal sealed class PopupOptions
{
    public int Seconds { get; set; } = 10;
    public int Corner { get; set; }
    public int Width { get; set; } = 380;
    public bool Sound { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
}

internal sealed class StateStore
{
    private readonly string path;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public StateStore(string directory) => path = Path.Combine(directory, "state.json");

    public AppState Load() => File.Exists(path)
        ? JsonSerializer.Deserialize<AppState>(File.ReadAllText(path), JsonOptions)
            ?? throw new JsonException("Tom innstillingsfil.")
        : new AppState();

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
