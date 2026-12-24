using System.Net.Http.Headers;

namespace Vdm.Core.Tests;

public class HelperTests
{
    [Theory]
    [InlineData("https://example.com/files/setup%20v2.exe?x=1", "setup v2.exe")]
    [InlineData("https://example.com/", "download")]
    [InlineData("https://example.com/a/b/report.pdf", "report.pdf")]
    public void FileName_FromUrl(string url, string expected) =>
        Assert.Equal(expected, FileNameHelper.Resolve(null, new Uri(url), null));

    [Fact]
    public void FileName_AddsExtensionFromContentType() =>
        Assert.Equal("download.pdf", FileNameHelper.Resolve(null, new Uri("https://x.org/"), "application/pdf"));

    [Fact]
    public void FileName_PlainDispositionName()
    {
        var cd = ContentDispositionHeaderValue.Parse("attachment; filename=\"my file.zip\"");
        Assert.Equal("my file.zip", FileNameHelper.Resolve(cd, new Uri("https://x.org/dl"), null));
    }

    [Theory]
    [InlineData("a:b*c?.txt", "a_b_c_.txt")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("name. ", "name")]
    public void Sanitize_MakesWindowsSafeNames(string input, string expected) =>
        Assert.Equal(expected, FileNameHelper.Sanitize(input));

    [Fact]
    public void Categories_ByExtension()
    {
        Assert.Equal(Categories.Compressed, Categories.For("a.ZIP"));
        Assert.Equal(Categories.Video, Categories.For("b.mkv"));
        Assert.Equal(Categories.Programs, Categories.For("c.exe"));
        Assert.Equal(Categories.Other, Categories.For("d.xyz"));
    }

    [Fact]
    public void ExtensionList_MatchesUrlsAndNames()
    {
        var list = new[] { "zip", ".exe" };
        Assert.True(FileNameHelper.MatchesExtensionList("https://x.org/a/b.zip?token=1", list));
        Assert.True(FileNameHelper.MatchesExtensionList("setup.EXE", list));
        Assert.False(FileNameHelper.MatchesExtensionList("https://x.org/page.html", list));
    }

    [Fact]
    public void Format_Values()
    {
        Assert.Equal("1.50 MB", Format.Bytes(1572864));
        Assert.Equal("Unknown", Format.Bytes(-1));
        Assert.Equal("2m 5s", Format.Duration(TimeSpan.FromSeconds(125)));
    }

    [Fact]
    public async Task NativeMessaging_RoundTrip()
    {
        var ms = new MemoryStream();
        await NativeMessaging.WriteAsync(ms, "{\"action\":\"ping\",\"text\":\"héllo\"}");
        ms.Position = 0;
        Assert.Equal("{\"action\":\"ping\",\"text\":\"héllo\"}", await NativeMessaging.ReadAsync(ms));
        Assert.Null(await NativeMessaging.ReadAsync(ms)); // end of input
    }

    [Fact]
    public async Task Ipc_RequestReachesHandler()
    {
        var pipe = "vdm-test-" + Guid.NewGuid().ToString("N")[..8];
        using var cts = new CancellationTokenSource();
        IpcRequest? got = null;
        var serve = Ipc.ServeAsync(r => { got = r; return Task.FromResult(new IpcResponse { Ok = true }); }, cts.Token, pipe);
        var resp = await Ipc.SendAsync(new IpcRequest { Action = "add", Url = "https://x.org/a.zip", Referrer = "https://x.org/" },
            TimeSpan.FromSeconds(5), pipe);
        Assert.NotNull(resp);
        Assert.True(resp!.Ok);
        Assert.Equal("https://x.org/a.zip", got!.Url);
        cts.Cancel();
        await serve;
    }

    [Fact]
    public async Task Ipc_NoServer_ReturnsNull()
    {
        var resp = await Ipc.SendAsync(new IpcRequest { Action = "ping" }, TimeSpan.FromMilliseconds(300), "vdm-nobody-" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Null(resp);
    }

    [Fact]
    public void Settings_SaveAndLoad()
    {
        var path = Path.Combine(Path.GetTempPath(), "vdm-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new AppSettings { ConnectionsPerDownload = 99, SpeedLimitKBps = 500, CaptureExtensions = new() { ".ZIP", "mp4", "" } };
            s.Save(path);
            var loaded = AppSettings.Load(path);
            Assert.Equal(32, loaded.ConnectionsPerDownload);
            Assert.Equal(500, loaded.SpeedLimitKBps);
            Assert.Equal(new[] { "zip", "mp4" }, loaded.CaptureExtensions);
        }
        finally { File.Delete(path); }
    }
}
