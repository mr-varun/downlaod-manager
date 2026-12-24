using System.Security.Cryptography;
using System.Text;

namespace Vdm.Core.Tests;

/// <summary>HLS streams (joined by VDM itself) and video pages (through yt-dlp, replaced by a stand-in here).</summary>
public sealed class VideoTests : IDisposable
{
    private readonly TestServer _server = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdm-video-" + Guid.NewGuid().ToString("N"));
    private readonly List<DownloadManager> _managers = new();
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private DownloadManager NewManager(Action<AppSettings>? tweak = null)
    {
        Directory.CreateDirectory(_dir);
        var s = new AppSettings { SaveFolder = _dir, UseCategoryFolders = false, ConnectionsPerDownload = 4, MaxRetries = 3 };
        tweak?.Invoke(s);
        s.Normalize();
        var m = new DownloadManager(s, Path.Combine(_dir, "state.json"));
        m.Engine.RetryDelay = TimeSpan.FromMilliseconds(30);
        m.Engine.MaxRetryDelay = TimeSpan.FromMilliseconds(100);
        _managers.Add(m);
        return m;
    }

    private string Text(string path, string text) => _server.AddFile(path, Encoding.UTF8.GetBytes(text));

    /// <summary>Puts a stream of pieces on the server and returns its address and the expected file.</summary>
    private (string Url, byte[] Expected) Stream(string dir, int pieces, int size)
    {
        var sb = new StringBuilder("#EXTM3U\n#EXT-X-TARGETDURATION:4\n");
        var all = new List<byte>();
        for (int i = 0; i < pieces; i++)
        {
            var data = TestServer.RandomBytes(size + i * 7, seed: 100 + i);
            _server.AddFile($"{dir}/p{i}.ts", data);
            all.AddRange(data);
            sb.Append($"#EXTINF:4.0,\np{i}.ts\n");
        }
        return (Text($"{dir}/index.m3u8", sb + "#EXT-X-ENDLIST\n"), all.ToArray());
    }

    // ------------------------------------------------------------------ playlists

    [Fact]
    public void Master_ReadsQualities_AndFindsSoundListedLater()
    {
        var p = HlsPlaylist.Parse("""
            #EXTM3U
            #EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360,CODECS="avc1.4d401e,mp4a.40.2"
            low/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=5000000,RESOLUTION=1920x1080,AUDIO="snd"
            /hd/index.m3u8?t=1
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="snd",NAME="en",DEFAULT=YES,URI="snd/en.m3u8"
            """, new Uri("https://v.example/a/master.m3u8"));
        Assert.True(p.IsMaster);
        Assert.Equal(1080, p.Best()!.Height);
        Assert.Equal("https://v.example/hd/index.m3u8?t=1", p.Best()!.Url.AbsoluteUri);
        Assert.Equal("https://v.example/a/snd/en.m3u8", p.Best()!.AudioUrl!.AbsoluteUri);
        Assert.Equal(360, p.Pick(720)!.Height);
        Assert.Null(p.Pick(720)!.AudioUrl);
    }

    [Fact]
    public async Task Stream_JoinsPiecesInOrder_FromTheChosenQuality()
    {
        var (_, hd) = Stream("hd", 12, 60_000);
        var (_, low) = Stream("low", 5, 20_000);
        var master = Text("master.m3u8", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1,RESOLUTION=640x360\nlow/index.m3u8\n" +
                                         "#EXT-X-STREAM-INF:BANDWIDTH=9,RESOLUTION=1920x1080\nhd/index.m3u8\n");
        var m = NewManager();
        var best = m.Add(master, new AddOptions { FileName = "Part 1.5" });
        var small = m.Add(master, new AddOptions { FileName = "small", MediaHeight = 360 });
        _server.FailNext(2);
        await m.WaitForIdleAsync(Limit);
        Assert.Null(best.Error);
        Assert.Equal(DownloadStatus.Completed, best.Status);
        Assert.Equal("Part 1.5.ts", best.FileName);
        Assert.Equal(hd, File.ReadAllBytes(best.FilePath!));
        Assert.Equal(low, File.ReadAllBytes(small.FilePath!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stream_UnlocksAes128(bool ivInPlaylist)
    {
        var key = TestServer.RandomBytes(16, 5);
        var iv = TestServer.RandomBytes(16, 6);
        _server.AddFile("enc/k.key", key);
        var expected = new List<byte>();
        var sb = new StringBuilder("#EXTM3U\n#EXT-X-MEDIA-SEQUENCE:7\n#EXT-X-KEY:METHOD=AES-128,URI=\"k.key\"" +
                                   (ivInPlaylist ? ",IV=0x" + Convert.ToHexString(iv) : "") + "\n");
        using var aes = Aes.Create();
        aes.Key = key;
        for (int i = 0; i < 4; i++)
        {
            var plain = TestServer.RandomBytes(33_333, 200 + i);
            expected.AddRange(plain);
            // Without an IV in the playlist, the piece number (7, 8, 9...) is the IV.
            var pieceIv = new byte[16];
            pieceIv[15] = (byte)(7 + i);
            _server.AddFile($"enc/{i}.ts", aes.EncryptCbc(plain, ivInPlaylist ? iv : pieceIv));
            sb.Append($"#EXTINF:2,\n{i}.ts\n");
        }
        var m = NewManager();
        var item = m.Add(Text("enc/v.m3u8", sb + "#EXT-X-ENDLIST\n"));
        await m.WaitForIdleAsync(Limit);
        Assert.Null(item.Error);
        Assert.Equal(expected.ToArray(), File.ReadAllBytes(item.FilePath!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stream_WithInitPiece_AndByteRanges(bool serverHonoursRanges)
    {
        var file = TestServer.RandomBytes(100_000, 9);
        _server.SupportRange = serverHonoursRanges;
        _server.AddFile("one.mp4", file);
        var url = Text("one.m3u8", "#EXTM3U\n#EXT-X-MAP:URI=\"one.mp4\",BYTERANGE=\"1000@0\"\n" +
            "#EXTINF:2,\n#EXT-X-BYTERANGE:40000@1000\none.mp4\n#EXTINF:2,\n#EXT-X-BYTERANGE:59000\none.mp4\n#EXT-X-ENDLIST\n");
        var m = NewManager();
        var item = m.Add(url);
        await m.WaitForIdleAsync(Limit);
        Assert.Null(item.Error);
        Assert.Equal("one.mp4", item.FileName);
        Assert.Equal(file, File.ReadAllBytes(item.FilePath!));
    }

    [Fact]
    public async Task Stream_PausesAndContinues_WithoutFetchingAllAgain()
    {
        var (url, expected) = Stream("slow", 30, 64 * 1024);
        _server.ThrottleBytesPerSecond = 600_000;
        var m = NewManager(s => s.ConnectionsPerDownload = 2);
        var item = m.Add(url);
        var until = DateTime.UtcNow + Limit;
        while (item.MediaPartsDone < 8 && DateTime.UtcNow < until) await Task.Delay(10);
        m.Pause(item);
        await m.WaitForIdleAsync(Limit);
        Assert.Equal(DownloadStatus.Paused, item.Status);
        int done = item.MediaPartsDone;
        Assert.InRange(done, 8, 29);
        m.Save();

        // A new copy of the app, reading the saved list.
        var m2 = NewManager(s => s.ConnectionsPerDownload = 2);
        m2.Load();
        var again = Assert.Single(m2.Items);
        Assert.Equal(done, again.MediaPartsDone);
        _server.ThrottleBytesPerSecond = 0;
        int before = _server.Requests;
        m2.Resume(again);
        await m2.WaitForIdleAsync(Limit);
        Assert.Null(again.Error);
        Assert.Equal(expected, File.ReadAllBytes(again.FilePath!));
        Assert.Equal(1 + 30 - done, _server.Requests - before); // the playlist and only the missing pieces
        Assert.Empty(Directory.GetFiles(_dir, "*.vdmpart"));
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXTINF:2,\np.ts\n", "live")]
    [InlineData("#EXTM3U\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"skd://x\"\n#EXTINF:2,\np.ts\n#EXT-X-ENDLIST\n", "DRM")]
    [InlineData("<html>sign in</html>", "HLS")]
    public async Task Stream_ThatCannotBeDownloaded_SaysWhy(string playlist, string reason)
    {
        var m = NewManager();
        var item = m.Add(Text("bad.m3u8", playlist));
        await m.WaitForIdleAsync(Limit);
        Assert.Equal(DownloadStatus.Failed, item.Status);
        Assert.Contains(reason, item.Error);
        Assert.DoesNotContain(Directory.GetFiles(_dir), f => f.EndsWith(".ts") || f.EndsWith(".vdmpart"));
    }

    // ------------------------------------------------------------------ video pages

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abc", "site")]
    [InlineData("https://youtu.be/abc", "site")]
    [InlineData("https://m.youtube.com/shorts/abc", "site")]
    [InlineData("https://www.youtube.com/", null)]
    [InlineData("https://notyoutube.com/watch?v=abc", null)]
    [InlineData("https://i.imgur.com/pic.jpg", null)]
    [InlineData("https://vimeo.com/12345", "site")]
    [InlineData("https://cdn.example/v/master.m3u8?t=1", "hls")]
    [InlineData("https://example.com/movie.mp4", null)]
    public void Links_GoToTheRightDownloader(string url, string? kind) => Assert.Equal(kind, DownloadManager.KindFor(url));

    private const string PageJson = """
        {"title":"My: clip","duration":100,"extractor_key":"Youtube","live_status":"not_live","formats":[
         {"format_id":"sb0","ext":"mhtml","vcodec":"none","acodec":"none","width":48,"height":27},
         {"format_id":"140","ext":"m4a","vcodec":"none","acodec":"mp4a.40.2","filesize":1000},
         {"format_id":"18","ext":"mp4","vcodec":"avc1","acodec":"mp4a","width":640,"height":360,"filesize":5000},
         {"format_id":"137","ext":"mp4","vcodec":"avc1","acodec":"none","width":1080,"height":1920,"filesize":90000},
         {"format_id":"248","ext":"webm","vcodec":"vp9","acodec":"none","width":1080,"height":1920,"filesize":999000},
         {"format_id":"141","ext":"webm","vcodec":"none","acodec":"opus","filesize":7000},
         {"format_id":"313","ext":"webm","vcodec":"vp9","acodec":"none","width":3840,"height":2160,"tbr":80}]}
        """;

    [Fact]
    public void VideoPage_ListsQualities()
    {
        var info = VideoSites.ParseInfo(PageJson, hasFfmpeg: true);
        Assert.Equal("My: clip", info.Title);
        Assert.Equal(new[] { 2160, 1080, 360, 0, 0 }, info.Choices.Select(c => c.Height));
        Assert.Equal(new long[] { 1_001_000, 91_000, 5000, 100 * 245_000 / 8, 1000 }, info.Choices.Select(c => c.SizeEstimate));
        Assert.Equal(new[] { "video", "video", "video", "mp3", "audio" }, info.Choices.Select(c => c.Choice));

        // Without ffmpeg only files that already hold picture and sound are offered.
        Assert.Equal(new[] { 360, 0 }, VideoSites.ParseInfo(PageJson, hasFfmpeg: false).Choices.Select(c => c.Height));
        Assert.True(VideoSites.ParseInfo("""{"title":"x","formats":[{"has_drm":true,"vcodec":"avc1","height":720}]}""", true).IsProtected);
    }

    private sealed class FakeYtDlp : IToolRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = new();
        public string? CookieText, CookiePath;
        public bool HangFirst;
        public string? Error;
        public bool AsksForSignIn;

        public async Task<int> RunAsync(string exe, IReadOnlyList<string> args, Action<string> onOutput, Action<string> onError, CancellationToken ct)
        {
            lock (Calls) Calls.Add(args);
            string After(string name) => args[args.ToList().IndexOf(name) + 1];
            if (args.Contains("--cookies")) { CookiePath = After("--cookies"); CookieText = File.ReadAllText(CookiePath); }
            if (AsksForSignIn && CookieText == null) { onError("ERROR: [youtube] abc: Sign in to confirm your age"); return 1; }
            if (args.Contains("--dump-single-json")) { onOutput(PageJson); return 0; }
            if (Error != null) { onError(Error); return 1; }
            var dir = After("--paths");
            File.WriteAllText(Path.Combine(dir, "video.f1.mp4.part"), "part");
            onOutput("VDMP downloading|400|1000|NA|137");
            if (HangFirst && Calls.Count == 1) await Task.Delay(Timeout.Infinite, ct);
            onOutput("VDMP finished|1000|1000|NA|137");
            onOutput("VDMP downloading|50|NA|200.5|140");
            onOutput("VDMP finished|200|200|NA|140");
            var file = Path.Combine(dir, "video.mp4");
            File.WriteAllBytes(file, new byte[1234]);
            onOutput("VDMF " + file);
            return 0;
        }
    }

    private DownloadManager SiteManager(FakeYtDlp fake)
    {
        var tools = new MediaTools(Path.Combine(_dir, "tools"));
        Directory.CreateDirectory(tools.FfmpegFolder);
        foreach (var f in new[] { tools.YtDlpPath, tools.FfmpegPath, tools.DenoPath }) File.WriteAllText(f, "");
        var m = NewManager();
        m.Engine.Sites = new VideoSites(tools, fake);
        return m;
    }

    [Fact]
    public async Task VideoPage_Downloads_AndTheSameTitleTwiceKeepsBoth()
    {
        var fake = new FakeYtDlp();
        var m = SiteManager(fake);
        var cookies = new List<BrowserCookie> { new() { Name = "SID", Value = "secret123", Domain = ".youtube.com", Path = "/", Secure = true } };
        var a = m.Add("https://www.youtube.com/watch?v=a", new AddOptions { FileName = "Clip 100% v1.5.mp4", MediaChoice = "video", MediaHeight = 1080, Cookies = cookies });
        var b = m.Add("https://www.youtube.com/watch?v=a", new AddOptions { FileName = "Clip 100% v1.5.mp4", MediaChoice = "video", MediaHeight = 720 });
        await m.WaitForIdleAsync(Limit);
        Assert.Null(a.Error);
        Assert.Null(b.Error);
        Assert.Equal(new[] { "Clip 100% v1.5 (1).mp4", "Clip 100% v1.5.mp4" }, new[] { a.FileName, b.FileName }.OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(1234, a.TotalSize);
        Assert.Equal(1234, new FileInfo(a.FilePath!).Length);
        Assert.Contains(fake.Calls, c => c.Contains("res:1080,fps,vcodec:h264,ext:mp4:m4a"));
        Assert.Equal("https://www.youtube.com/watch?v=a", fake.Calls[0][^1]);
        Assert.Equal("--", fake.Calls[0][^2]);
        Assert.Empty(Directory.GetDirectories(_dir, ".vdm-*"));

        // The sign-in reaches yt-dlp, and nothing of it stays on the disk.
        Assert.Contains(".youtube.com\tTRUE\t/\tTRUE\t", fake.CookieText);
        Assert.False(File.Exists(fake.CookiePath));
        m.Save();
        Assert.DoesNotContain("secret123", File.ReadAllText(Path.Combine(_dir, "state.json")));
    }

    [Fact]
    public async Task VideoPage_PauseKeepsParts_AndRemoveDeletesThem()
    {
        var m = SiteManager(new FakeYtDlp { HangFirst = true });
        var item = m.Add("https://youtu.be/a", new AddOptions { FileName = "x", MediaChoice = "video" });
        var until = DateTime.UtcNow + Limit;
        while (item.Downloaded < 400 && DateTime.UtcNow < until) await Task.Delay(10);
        m.Pause(item);
        await m.WaitForIdleAsync(Limit);
        Assert.Equal(DownloadStatus.Paused, item.Status);
        Assert.Equal(400, item.Downloaded);
        var dir = Assert.Single(Directory.GetDirectories(_dir, ".vdm-*"));
        Assert.True(File.Exists(Path.Combine(dir, "video.f1.mp4.part")));
        await m.RemoveAsync(item, deleteFile: false);
        Assert.False(Directory.Exists(dir));
    }

    [Theory]
    [InlineData("ERROR: [youtube] abc: Private video. Sign in if you've been granted access", "This is a private video")]
    [InlineData("ERROR: [youtube] abc: Video unavailable", "Video unavailable")]
    [InlineData("ERROR: [x] 1: This video is DRM protected", "copy-protected")]
    public async Task VideoPage_Errors_AreReadable(string line, string shown)
    {
        var m = SiteManager(new FakeYtDlp { Error = line });
        var item = m.Add("https://youtu.be/a");
        await m.WaitForIdleAsync(Limit);
        Assert.Equal(DownloadStatus.Failed, item.Status);
        Assert.Contains(shown, item.Error);
        Assert.DoesNotContain("abc:", item.Error);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task YouTube_GetsTheSignIn_OnlyWhenItAsksForIt(bool asks, int calls)
    {
        var fake = new FakeYtDlp { AsksForSignIn = asks };
        var m = SiteManager(fake);
        var cookies = new List<BrowserCookie> { new() { Name = "SID", Value = "v", Domain = ".youtube.com" } };
        var info = await m.Engine.Sites.InspectAsync("https://www.youtube.com/watch?v=a", "https://ref/", "Browser", cookies, default);
        Assert.Equal(asks, info.UsedCookies);
        Assert.Equal(calls, fake.Calls.Count);
        Assert.DoesNotContain("--cookies", fake.Calls[0]);
        Assert.DoesNotContain("--user-agent", fake.Calls[0]);
        if (asks)
        {
            fake.CookieText = null;
            var ex = await Assert.ThrowsAsync<FatalDownloadException>(() => m.Engine.Sites.InspectAsync("https://youtu.be/a", null, null, null, default));
            Assert.Contains("sign-in", ex.Message);
        }
    }

    [Fact]
    public async Task SameName_FinishedTogether_KeepsEveryFile()
    {
        Directory.CreateDirectory(_dir);
        var go = new ManualResetEventSlim();
        var moves = Enumerable.Range(0, 24).Select(i => Task.Factory.StartNew(() =>
        {
            var from = Path.Combine(_dir, $"t{i}.vdmpart");
            File.WriteAllText(from, i.ToString());
            go.Wait();
            return FileNameHelper.MoveToUnique(from, _dir, "clip.mp4");
        }, TaskCreationOptions.LongRunning)).ToList();
        go.Set();
        var paths = await Task.WhenAll(moves);
        Assert.Equal(24, paths.Distinct().Count());
        Assert.Equal(Enumerable.Range(0, 24), paths.Select(p => int.Parse(File.ReadAllText(p))).Order());
    }

    [Fact]
    public void VideoPage_WithSeveralVideos_OffersTheFirst() =>
        Assert.Equal("My: clip", VideoSites.ParseInfo("{\"_type\":\"playlist\",\"title\":\"page\",\"entries\":[" + PageJson + "]}", true).Title);

    [Fact]
    public void Checksums_AreFoundInEachFormat()
    {
        var h = new string('a', 64);
        var other = new string('b', 64);
        Assert.Equal(h, MediaTools.ChecksumFor($"{other}  yt-dlp\n{h}  yt-dlp.exe\n", "yt-dlp.exe"));
        Assert.Null(MediaTools.ChecksumFor($"{other}  yt-dlp\n{h}  yt-dlp_x86.exe\n", "yt-dlp.exe"));
        Assert.Equal(h, MediaTools.ChecksumFor($"\r\nAlgorithm : SHA256\r\nHash      : {h}\r\nPath      : C:\\a\\deno.zip\r\n", "deno.zip"));
    }

    public void Dispose()
    {
        foreach (var m in _managers) m.Dispose();
        _server.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }
}
