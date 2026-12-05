using DAoCLivingServer.Launcher;

/// <summary>
/// The window sizes the launcher's layout tests use (#1119): its minimum and its normal size as MainForm sets them, and the
/// minimum capped by a small screen (a 1080p screen at 125%: a work area of about 1032 physical, 826 logical pixels high;
/// UiScale.Apply caps the window to it).
/// </summary>
internal static class LauncherSizes
{
    public static Size Minimum => MainForm.MinimumWindowSize;
    public static Size Default => MainForm.DefaultWindowSize;
    public static readonly Size Capped1080At125 = new(960, 826);

    /// <summary>The minimum, the normal window and the screen-capped minimum, as (width, height) test cases.</summary>
    public static IEnumerable<object[]> Small()
    {
        yield return [Minimum.Width, Minimum.Height];
        yield return [Default.Width, Default.Height];
        yield return [Capped1080At125.Width, Capped1080At125.Height];
    }
}
