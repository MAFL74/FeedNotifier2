using System;
using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace FeedNotifier2;

public sealed class Texts : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources = new("FeedNotifier2.Strings", typeof(Texts).Assembly);

    public static Texts Current { get; } = new();
    internal CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public string this[string key] => Resources.GetString(key, Culture)
        ?? throw new InvalidOperationException($"Missing UI string: {key}");

    private Texts() { }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetLanguage(string language)
    {
        var culture = CultureInfo.GetCultureInfo(language == "nb" ? "nb-NO" : "en-US");
        if (Culture.Equals(culture))
            return;
        Culture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    internal static string T(string key) => Current[key];

    internal static string T(string key, params object[] arguments) =>
        string.Format(Current.Culture, Current[key], arguments);
}

internal sealed record LocalizedMessage(string Key, object? Argument = null)
{
    public override string ToString() => Argument is null ? Texts.T(Key) : Texts.T(Key, Argument);
}
