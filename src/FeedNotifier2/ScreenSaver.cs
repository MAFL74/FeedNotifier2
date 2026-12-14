using System.Runtime.InteropServices;

namespace FeedNotifier2;

internal static class ScreenSaver
{
    private const uint GetScreenSaverRunning = 0x0072;

    internal static bool IsRunning =>
        SystemParametersInfo(GetScreenSaverRunning, 0, out var running, 0) && running;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter,
        [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);
}
