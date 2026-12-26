namespace Vdm.Core;

/// <summary>One of Saathi's extra tools, next to the downloads.</summary>
/// <param name="Id">Saved in the settings: never change it.</param>
/// <param name="Ready">False while the tool isn't built yet: it's shown as "coming soon" and can't be turned on.</param>
public sealed record ToolInfo(string Id, string Name, string Summary, IReadOnlyList<string> Features, bool Ready)
{
    /// <summary>The iPhone page has a part for it.</summary>
    public bool OnPhone { get; init; }
}

/// <summary>The list of tools. Every tool is off until the user turns it on.</summary>
public static class ToolCatalog
{
    public const string DevPad = "devpad";
    public const string MouseKeyboard = "input";
    public const string Voice = "voice";
    public const string Projects = "projects";

    public static IReadOnlyList<ToolInfo> All { get; } = new ToolInfo[]
    {
        new(DevPad, "Dev Pad", "App icons on your iPhone. Tap one and the app opens on this PC.", new[]
        {
            "Your own pages of apps, folders, websites, shortcuts, texts and commands",
            "One key can open several things, one after another",
            "An app that is already open comes to the front; hold its key for more",
            "A PC page with volume, battery and your downloads",
            "One fixed link, on any Wi-Fi that this PC and the iPhone share",
            "Opens only what you added here",
        }, Ready: true) { OnPhone = true },
        new(MouseKeyboard, "Mouse + keyboard", "Your iPhone as a touchpad and keyboard for this PC.", new[]
        {
            "Slide to move, tap to click, two fingers to scroll or right-click",
            "Full keyboard with Ctrl, Alt, Win and F-keys",
            "Media and volume keys",
            "A box to type or dictate long text",
        }, Ready: true) { OnPhone = true },
        new(Projects, "Projects", "Your git projects, and what is not safe on GitHub yet.", new[]
        {
            "Finds every git project in the drives and folders you choose",
            "Shows what is not committed, not pushed, or missing on GitHub",
            "Changed files and history of each project",
            "Commit and push with a button: you see the files and commits first",
        }, Ready: true),
        new(Voice, "Voice assistant", "Say what you want and Saathi does it.", new[]
        {
            "Open apps, pause downloads, change the volume, lock the PC",
            "Works offline on this PC",
            "Answers by voice",
        }, Ready: false),
    };
}
