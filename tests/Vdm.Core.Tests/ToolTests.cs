namespace Vdm.Core.Tests;

public class ToolTests
{
    private static AppSettings LoadText(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "vdm-tools-" + Guid.NewGuid().ToString("N") + ".json");
        try { File.WriteAllText(path, json); return AppSettings.Load(path); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EveryToolIsOffAtFirst()
    {
        Assert.Empty(new AppSettings().EnabledTools);
        Assert.All(ToolCatalog.All, t => Assert.False(new AppSettings().IsToolOn(t.Id)));
    }

    [Fact]
    public void SettingsFromBeforeTheToolsKeepTheirValues()
    {
        var s = LoadText("""{ "SaveFolder": "D:\\Files", "SpeedLimitKBps": 250, "StartWithWindows": true }""");
        Assert.Equal("D:\\Files", s.SaveFolder);
        Assert.Equal(250, s.SpeedLimitKBps);
        Assert.True(s.StartWithWindows);
        Assert.Empty(s.EnabledTools);
    }

    [Theory]
    [InlineData("""{ "SpeedLimitKBps": 250, "EnabledTools": null }""", 0)]
    [InlineData("""{ "SpeedLimitKBps": 250, "EnabledTools": ["devpad", "devpad", "nonsense"] }""", 1)]
    public void DamagedToolListDoesntLoseTheOtherSettings(string json, int tools)
    {
        var s = LoadText(json);
        Assert.Equal(250, s.SpeedLimitKBps);
        Assert.Equal(tools, s.EnabledTools.Count);
    }

    [Fact]
    public void AToolThatIsntFinishedStaysOffEvenWhenTheFileSaysOn()
    {
        var s = new AppSettings { EnabledTools = ToolCatalog.All.Select(t => t.Id).ToList() };
        Assert.All(ToolCatalog.All, t => Assert.Equal(t.Ready, s.IsToolOn(t.Id)));
    }

    [Fact]
    public void InstalledCopiesAreStillFoundUnderTheOldName()
    {
        // Autostart entry, native host and pipe: changing one breaks or doubles installed copies.
        Assert.Equal("VDM", AppInfo.InternalName);
        Assert.Equal("com.varun.vdm", AppInfo.NativeHostName);
        Assert.StartsWith("VDM-", Ipc.PipeName);
        Assert.Equal("Saathi", AppInfo.Name);
    }
}
