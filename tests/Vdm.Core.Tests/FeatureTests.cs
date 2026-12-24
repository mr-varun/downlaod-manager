namespace Vdm.Core.Tests;

/// <summary>Sign-in downloads with browser cookies, the faster start, and the file organiser.</summary>
public sealed class FeatureTests : IDisposable
{
    private readonly TestServer _server = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdm-feature-" + Guid.NewGuid().ToString("N"));
    private readonly List<DownloadManager> _managers = new();

    private DownloadManager NewManager(Action<AppSettings>? tweak = null)
    {
        var s = new AppSettings { SaveFolder = _dir, UseCategoryFolders = false, ConnectionsPerDownload = 8, MinSegmentKB = 128, MaxRetries = 3 };
        tweak?.Invoke(s);
        s.Normalize();
        var m = new DownloadManager(s, Path.Combine(_dir, "state.json"));
        m.Engine.RetryDelay = TimeSpan.FromMilliseconds(50);
        m.Engine.MaxRetryDelay = TimeSpan.FromMilliseconds(200);
        _managers.Add(m);
        return m;
    }

    private static List<BrowserCookie> SignIn(string host = "127.0.0.1") =>
        new() { new BrowserCookie { Name = "sid", Value = "secret123", Domain = host, Path = "/", HostOnly = true } };

    [Fact]
    public async Task SignInDownload_FailsWithout_AndWorksWithBrowserCookies()
    {
        _server.RequireCookie = "sid=secret123";
        var data = TestServer.RandomBytes(2 * 1024 * 1024, seed: 41);
        var url = _server.AddFile("private.zip", data);
        var m = NewManager();

        var without = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(DownloadStatus.Failed, without.Status);
        Assert.Contains("403", without.Error);

        var with = m.Add(url, new AddOptions { FileName = "private2.zip", Cookies = SignIn() });
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(DownloadStatus.Completed, with.Status);
        Assert.True(with.Segments.Count >= 8);
        Assert.Equal(data, File.ReadAllBytes(with.FilePath!));
    }

    [Fact]
    public async Task Cookies_AreNeverSentToAnotherSite_AndNeverSaved()
    {
        var data = TestServer.RandomBytes(300 * 1024, seed: 42);
        _server.AddFile("real.bin", data);
        _server.AddRedirect("go", _server.OtherHostUrl + "real.bin"); // 127.0.0.1 sends the download on to localhost
        var m = NewManager();
        var item = m.Add(_server.BaseUrl + "go", new AddOptions { Cookies = SignIn() });
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
        Assert.Contains(_server.CookiesSeen, c => c.Host == "127.0.0.1" && c.Cookie == "sid=secret123");
        Assert.DoesNotContain(_server.CookiesSeen, c => c.Host == "localhost" && c.Cookie != null);
        m.Save();
        Assert.DoesNotContain("secret123", File.ReadAllText(Path.Combine(_dir, "state.json")));
    }

    [Fact]
    public void BuildCookies_KeepsDomainRules()
    {
        var jar = DownloadEngine.BuildCookies(new List<BrowserCookie>
        {
            new() { Name = "a", Value = "1", Domain = ".example.com", Path = "/" },
            new() { Name = "b", Value = "2", Domain = "files.example.com", Path = "/", HostOnly = true },
            new() { Name = "c", Value = "3", Domain = "example.com", Path = "/private" },
            new() { Name = "", Value = "x", Domain = "example.com" },
        })!;
        Assert.Equal(new[] { "a=1", "b=2" }, jar.GetCookieHeader(new Uri("http://files.example.com/x.zip")).Split("; ").Order());
        Assert.Equal("a=1", jar.GetCookieHeader(new Uri("http://cdn.example.com/x.zip")));
        Assert.Contains("c=3", jar.GetCookieHeader(new Uri("http://example.com/private/x.zip")));
        Assert.Equal("", jar.GetCookieHeader(new Uri("http://other.org/x.zip")));
        Assert.Null(DownloadEngine.BuildCookies(new List<BrowserCookie>()));
    }

    [Fact]
    public async Task FastStart_FirstRequestAlreadyDownloads()
    {
        var data = TestServer.RandomBytes(2 * 1024 * 1024 + 99, seed: 43);
        var url = _server.AddFile("fast.bin", data);
        var m = NewManager(s => s.ConnectionsPerDownload = 4);
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
        Assert.Equal("bytes=0-", _server.RangeHeaders.First());
        Assert.DoesNotContain(_server.RangeHeaders, r => r == "bytes=0-0"); // no extra "just asking" request
    }

    [Fact]
    public async Task ServerWithoutRanges_IsDownloadedWithOneRequest()
    {
        _server.SupportRange = false;
        var data = TestServer.RandomBytes(1024 * 1024, seed: 44);
        var url = _server.AddFile("once.bin", data);
        var m = NewManager();
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
        Assert.Equal(1, _server.Requests);
    }

    [Fact]
    public async Task ServerAnsweringWholeFileForRangeFromZero_StillSplits()
    {
        _server.WholeFileForRangeFromZero = true;
        var data = TestServer.RandomBytes(2 * 1024 * 1024, seed: 45);
        var url = _server.AddFile("cdn.bin", data);
        var m = NewManager(s => s.ConnectionsPerDownload = 4);
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(item.SupportsRange);
        Assert.True(item.Segments.Count >= 4);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
    }

    // ------------------------------------------------------------------ organiser

    private string Make(string name, int size = 10)
    {
        var p = Path.Combine(_dir, "org", name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, TestServer.RandomBytes(size, name.Length));
        return p;
    }

    [Fact]
    public void Organiser_SortsLooseFiles_AndLeavesTheRestAlone()
    {
        Make("movie.mp4"); Make("song.MP3"); Make("report.pdf"); Make("setup.exe"); Make("photo.jpg"); Make("archive.zip");
        Make("notes"); Make("half.iso.crdownload"); Make("big.bin.vdmpart"); Make("link.lnk"); Make(Path.Combine("sub", "keep.mp4"));
        var hidden = Make("hidden.txt");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var folder = Path.Combine(_dir, "org");

        var plan = FileOrganizer.Plan(folder);
        Assert.Equal(7, plan.Moves.Count);
        Assert.Equal(3, plan.Skipped.Count);
        var result = FileOrganizer.Apply(plan, Path.Combine(_dir, "undo.json"));

        Assert.Empty(result.Failed);
        Assert.True(File.Exists(Path.Combine(folder, "Video", "movie.mp4")));
        Assert.True(File.Exists(Path.Combine(folder, "Music", "song.MP3")));
        Assert.True(File.Exists(Path.Combine(folder, "Documents", "report.pdf")));
        Assert.True(File.Exists(Path.Combine(folder, "Programs", "setup.exe")));
        Assert.True(File.Exists(Path.Combine(folder, "Images", "photo.jpg")));
        Assert.True(File.Exists(Path.Combine(folder, "Compressed", "archive.zip")));
        Assert.True(File.Exists(Path.Combine(folder, "Other", "notes")));
        foreach (var stays in new[] { "half.iso.crdownload", "big.bin.vdmpart", "link.lnk", "hidden.txt", Path.Combine("sub", "keep.mp4") })
            Assert.True(File.Exists(Path.Combine(folder, stays)), stays + " was moved");
    }

    [Fact]
    public void Organiser_NeverOverwrites_AndUndoPutsEverythingBack()
    {
        var folder = Path.Combine(_dir, "org");
        Make("clip.mp4", 100);
        Make(Path.Combine("Video", "clip.mp4"), 200); // already a file with that name in Video
        Make("doc.pdf");
        var undo = Path.Combine(_dir, "undo.json");

        var result = FileOrganizer.Apply(FileOrganizer.Plan(folder), undo);
        Assert.Equal(100, new FileInfo(Path.Combine(folder, "Video", "clip (1).mp4")).Length);
        Assert.Equal(200, new FileInfo(Path.Combine(folder, "Video", "clip.mp4")).Length);
        Assert.NotNull(FileOrganizer.LastRun(undo));

        var back = FileOrganizer.Undo(undo);
        Assert.Equal(result.Moved.Count, back.Moved.Count);
        Assert.Equal(100, new FileInfo(Path.Combine(folder, "clip.mp4")).Length);
        Assert.True(File.Exists(Path.Combine(folder, "doc.pdf")));
        Assert.False(Directory.Exists(Path.Combine(folder, "Documents"))); // made by organise, now empty again
        Assert.True(File.Exists(Path.Combine(folder, "Video", "clip.mp4"))); // was there before: untouched
        Assert.Null(FileOrganizer.LastRun(undo));
    }

    [Fact]
    public void Organiser_FileInUse_IsReportedNotLost()
    {
        var folder = Path.Combine(_dir, "org");
        var busy = Make("busy.zip");
        Make("free.zip");
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = FileOrganizer.Apply(FileOrganizer.Plan(folder), Path.Combine(_dir, "undo.json"));
            Assert.Single(result.Moved);
            Assert.Contains(result.Failed, f => f.File == "busy.zip");
        }
        Assert.True(File.Exists(busy));
    }

    [Fact]
    public void Manager_FollowsFilesTheOrganiserMoved()
    {
        var m = NewManager();
        var item = m.Add("http://127.0.0.1:1/x.zip", new AddOptions { StartNow = false });
        item.FilePath = Path.Combine(_dir, "x.zip");
        m.FilesMoved(new[] { new OrganizeMove { From = item.FilePath, To = Path.Combine(_dir, "Compressed", "x.zip") } });
        Assert.Equal(Path.Combine(_dir, "Compressed", "x.zip"), item.FilePath);
    }

    public void Dispose()
    {
        foreach (var m in _managers) m.Dispose();
        _server.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }
}
