using System.Reflection;

namespace FeedNotifier2;

internal static class BuildInfo
{
    private static readonly Assembly AppAssembly = typeof(BuildInfo).Assembly;

    internal static string Version { get; } = AppAssembly.GetName().Version!.ToString(3);
    internal static string Id { get; } = AppAssembly.ManifestModule.ModuleVersionId.ToString("N")[..8];
}
