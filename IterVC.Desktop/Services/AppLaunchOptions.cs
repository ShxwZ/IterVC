namespace IterVC.Desktop.Services;

internal readonly record struct AppLaunchOptions(bool IsWindowsStartup)
{
    internal const string WindowsStartupArgument = "--windows-startup";
    internal const string SteamVrArgument = "--steamvr";

    /// <summary>
    /// True when SteamVR started IterVC as a startup overlay app. The window must stay hidden so it does
    /// not pop up on the desktop while the user wears the headset.
    /// </summary>
    internal bool IsSteamVrLaunch { get; init; }

    internal static AppLaunchOptions Parse(IEnumerable<string>? args)
    {
        var arguments = args?.ToArray() ?? [];
        return new AppLaunchOptions(HasArgument(arguments, WindowsStartupArgument))
        {
            IsSteamVrLaunch = HasArgument(arguments, SteamVrArgument)
        };
    }

    internal bool ShouldStartHidden(bool hiddenStartupPreference) => IsWindowsStartup && hiddenStartupPreference;

    /// <summary>Whether the main window should be shown once initialization completes.</summary>
    internal bool ShouldShowWindowAfterStartup(bool hiddenStartupPreference) =>
        !IsSteamVrLaunch && !ShouldStartHidden(hiddenStartupPreference);

    /// <summary>
    /// Whether a secondary instance should ask the running one to show its window. Automatic launches
    /// (Windows startup or SteamVR) must not bring the window to the front.
    /// </summary>
    internal bool ShouldActivatePrimaryInstance => !IsWindowsStartup && !IsSteamVrLaunch;

    private static bool HasArgument(IEnumerable<string> arguments, string expected) =>
        arguments.Any(argument => string.Equals(argument, expected, StringComparison.OrdinalIgnoreCase));
}
