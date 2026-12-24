namespace Vdm.Core.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly TestServer _server = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vdm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<DownloadManager> _managers = new();

    private DownloadManager NewManager(Action<AppSettings>? tweak = null, string? statePath = null)
    {
        var s = new AppSettings
        {
            SaveFolder = _dir,
            UseCategoryFolders = false,
            ConnectionsPerDownload = 8,
            MaxConcurrentDownloads = 3,
            MinSegmentKB = 128,
            MaxRetries = 5,
        };
        tweak?.Invoke(s);
        s.Normalize();
        var m = new DownloadManager(s, statePath ?? Path.Combine(_dir, "state.json"));
        m.Engine.RetryDelay = TimeSpan.FromMilliseconds(50);
        m.Engine.MaxRetryDelay = TimeSpan.FromMilliseconds(200);
        _managers.Add(m);
        return m;
    }

    private static async Task WaitUntil(Func<bool> cond, int timeoutMs = 15000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!cond())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Condition not met in time");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task SplitDownload_UsesSeveralConnections_AndFileIsIdentical()
    {
        var data = TestServer.RandomBytes(3 * 1024 * 1024 + 123);
        var url = _server.AddFile("big.bin", data);
        var m = NewManager();
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(item.SupportsRange);
        Assert.True(item.Segments.Count >= 8, $"expected at least 8 parts, got {item.Segments.Count}");
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
        Assert.True(_server.RangeHeaders.Count(r => r != null && r != "bytes=0-0") >= 8);
        Assert.False(Directory.EnumerateFiles(_dir, "*" + DownloadEngine.TempExtension).Any());
    }

    [Fact]
    public async Task ServerWithoutRange_FallsBackToSingleStream()
    {
        _server.SupportRange = false;
        var data = TestServer.RandomBytes(1024 * 1024 + 7, seed: 3);
        var url = _server.AddFile("norange.zip", data);
        var m = NewManager();
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.False(item.SupportsRange);
        Assert.Single(item.Segments);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
    }

    [Fact]
    public async Task UnknownLength_ChunkedReply_Downloads()
    {
        _server.SupportRange = false;
        _server.Chunked = true;
        var data = TestServer.RandomBytes(300 * 1024, seed: 9);
        var url = _server.AddFile("stream.dat", data);
        var m = NewManager();
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(data.Length, item.TotalSize);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
    }

    [Fact]
    public async Task PauseAndResume_ContinuesWhereItStopped()
    {
        var data = TestServer.RandomBytes(2 * 1024 * 1024, seed: 5);
        var url = _server.AddFile("pause.bin", data);
        _server.ThrottleBytesPerSecond = 256 * 1024; // per connection, so it takes a while
        var m = NewManager(s => s.ConnectionsPerDownload = 4);
        var item = m.Add(url);

        await WaitUntil(() => item.Downloaded > 300 * 1024);
        m.Pause(item);
        await WaitUntil(() => item.Status == DownloadStatus.Paused);
        long atPause = item.Downloaded;
        Assert.InRange(atPause, 300 * 1024, data.Length - 1);
        long servedAtPause = Interlocked.Read(ref _server.BytesServed);

        _server.ThrottleBytesPerSecond = 0;
        m.Resume(item);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
        long servedAfter = Interlocked.Read(ref _server.BytesServed) - servedAtPause;
        // Resume only fetched what was missing (plus a little in-flight slack), not the whole file again.
        Assert.True(servedAfter < data.Length - atPause + 512 * 1024, $"re-downloaded too much: {servedAfter}");
    }

    [Fact]
    public async Task ResumeSurvivesAppRestart()
    {
        var data = TestServer.RandomBytes(2 * 1024 * 1024, seed: 11);
        var url = _server.AddFile("restart.iso", data);
        _server.ThrottleBytesPerSecond = 256 * 1024;
        var state = Path.Combine(_dir, "restart-state.json");

        var first = NewManager(s => s.ConnectionsPerDownload = 4, state);
        var item = first.Add(url);
        await WaitUntil(() => item.Downloaded > 400 * 1024);
        first.Dispose(); // like closing the app mid-download
        _managers.Remove(first);
        long savedBytes = item.Downloaded;

        _server.ThrottleBytesPerSecond = 0;
        var second = NewManager(s => s.ConnectionsPerDownload = 4, state);
        second.Load();
        var restored = Assert.Single(second.Items);
        Assert.Equal(DownloadStatus.Paused, restored.Status);
        Assert.True(restored.Downloaded > 0 && restored.Downloaded <= savedBytes);

        second.Resume(restored);
        await second.WaitForIdleAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(DownloadStatus.Completed, restored.Status);
        Assert.Equal(data, File.ReadAllBytes(restored.FilePath!));
        // The resumed requests start part-way into the file.
        Assert.Contains(_server.RangeHeaders, r => r != null && r != "bytes=0-0" && !r.StartsWith("bytes=0-"));
    }

    private const string Monday = "Mon, 14 Dec 2026 10:00:00 GMT";
    private const string Tuesday = "Tue, 15 Dec 2026 10:00:00 GMT";

    // Same size every time; only the version headers (and, when "changed", the content) differ.
    [Theory]
    [InlineData("\"v1\"", null, "\"v2\"", null, true)]
    [InlineData(null, Monday, null, Tuesday, true)]
    [InlineData("W/\"a\"", Monday, "W/\"b\"", Tuesday, true)]
    [InlineData("\"v1\"", Monday, "\"v1\"", Tuesday, false)] // the strong ETag decides
    [InlineData("W/\"a\"", Monday, "W/\"b\"", Monday, false)]
    [InlineData(null, null, "\"v1\"", Monday, false)] // nothing saved to compare with
    public async Task Resume_AfterRestart_ChecksFileVersion(string? etag1, string? modified1, string? etag2, string? modified2, bool changed)
    {
        var oldData = TestServer.RandomBytes(2 * 1024 * 1024, seed: 31);
        var newData = changed ? TestServer.RandomBytes(oldData.Length, seed: 32) : oldData;
        var url = _server.AddFile("version.bin", oldData);
        (_server.ETag, _server.LastModified) = (etag1, modified1);
        _server.ThrottleBytesPerSecond = 512 * 1024;
        var state = Path.Combine(_dir, "version-state.json");

        var first = NewManager(s => s.ConnectionsPerDownload = 4, state);
        var item = first.Add(url);
        await WaitUntil(() => item.Downloaded > 400 * 1024);
        first.Dispose();
        _managers.Remove(first);

        _server.AddFile("version.bin", newData);
        (_server.ETag, _server.LastModified) = (etag2, modified2);
        _server.ThrottleBytesPerSecond = 0;
        // The server may still push a last chunk into a connection the first app just closed; don't count that.
        await WaitUntil(() => Volatile.Read(ref _server.ConcurrentNow) == 0);
        long servedBefore = Interlocked.Read(ref _server.BytesServed);
        var second = NewManager(s => s.ConnectionsPerDownload = 4, state);
        second.Load();
        var restored = Assert.Single(second.Items);
        long alreadyThere = restored.Downloaded;
        second.Resume(restored);
        await second.WaitForIdleAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(DownloadStatus.Completed, restored.Status);
        Assert.Equal(newData, File.ReadAllBytes(restored.FilePath!));
        long served = Interlocked.Read(ref _server.BytesServed) - servedBefore;
        if (changed) Assert.True(served >= newData.Length, $"kept old parts: only {served} bytes fetched");
        else Assert.True(served <= newData.Length - alreadyThere + 1024, $"re-downloaded too much: {served}");
        Assert.False(Directory.EnumerateFiles(_dir, "*" + DownloadEngine.TempExtension).Any());
    }

    [Theory]
    [InlineData("{\"Version\":1,\"Items\":[{\"Id\":\"abc")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"Items\":[null]}")]
    public void DamagedList_IsKeptAsBackup(string damaged)
    {
        Directory.CreateDirectory(_dir);
        var state = Path.Combine(_dir, "damaged.json");
        File.WriteAllText(state, damaged);
        var m = NewManager(statePath: state);
        m.Load();
        Assert.Empty(m.Items);
        m.Save();

        Assert.NotNull(m.DamagedListBackup);
        Assert.Equal(damaged, File.ReadAllText(m.DamagedListBackup!));
        Assert.Contains("\"Items\":[]", File.ReadAllText(state));
    }

    [Fact]
    public void DamagedList_InUse_IsNotOverwritten()
    {
        Directory.CreateDirectory(_dir);
        var state = Path.Combine(_dir, "locked.json");
        File.WriteAllText(state, "broken");
        var m = NewManager(statePath: state);
        using (new FileStream(state, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            m.Load();
            m.Save();
            Assert.Null(m.DamagedListBackup);
        }
        Assert.Equal("broken", File.ReadAllText(state));
        m.Save();
        Assert.Equal("broken", File.ReadAllText(m.DamagedListBackup!));
    }

    [Fact]
    public async Task RetriesServerErrors_ThenSucceeds()
    {
        var data = TestServer.RandomBytes(512 * 1024, seed: 13);
        var url = _server.AddFile("flaky.bin", data);
        _server.FailNext(3);
        var m = NewManager();
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath!));
    }

    [Fact]
    public async Task NotFound_FailsWithoutRetrying()
    {
        var m = NewManager();
        var item = m.Add(_server.BaseUrl + "missing.zip");
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(DownloadStatus.Failed, item.Status);
        Assert.Contains("404", item.Error);
        Assert.Equal(1, _server.Requests);
    }

    [Fact]
    public async Task FileName_ComesFromContentDisposition()
    {
        _server.ContentDisposition = "attachment; filename=\"fallback.txt\"; filename*=UTF-8''r%C3%A9sum%C3%A9%20final.pdf";
        var url = _server.AddFile("get?id=5", TestServer.RandomBytes(1000));
        var m = NewManager();
        var item = m.Add(_server.BaseUrl + "get");
        _server.AddFile("get", TestServer.RandomBytes(1000));
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal("résumé final.pdf", item.FileName);
    }

    [Fact]
    public async Task ExistingFile_GetsNumberedName()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "same.txt"), "old");
        var url = _server.AddFile("same.txt", TestServer.RandomBytes(2000));
        var m = NewManager();
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("same (1).txt", item.FileName);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_dir, "same.txt")));
    }

    [Fact]
    public async Task Queue_RespectsMaxConcurrentDownloads()
    {
        _server.ThrottleBytesPerSecond = 512 * 1024;
        var m = NewManager(s => { s.MaxConcurrentDownloads = 1; s.ConnectionsPerDownload = 1; });
        var items = Enumerable.Range(0, 3)
            .Select(i => m.Add(_server.AddFile($"q{i}.bin", TestServer.RandomBytes(200 * 1024, i))))
            .ToList();
        int maxRunning = 0;
        var watch = Task.Run(async () =>
        {
            while (items.Any(i => i.Status != DownloadStatus.Completed))
            {
                maxRunning = Math.Max(maxRunning, items.Count(i => i.Status.IsActive()));
                await Task.Delay(5);
            }
        });
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(30));
        await watch;
        Assert.All(items, i => Assert.Equal(DownloadStatus.Completed, i.Status));
        Assert.Equal(1, maxRunning);
        Assert.Equal(1, _server.MaxConcurrent);
    }

    [Fact]
    public async Task CategoryFolders_SortByFileType()
    {
        var url = _server.AddFile("movie.mp4", TestServer.RandomBytes(5000));
        var m = NewManager(s => s.UseCategoryFolders = true);
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Path.Combine(_dir, "Video", "movie.mp4"), item.FilePath);
    }

    [Fact]
    public async Task SpeedLimit_SlowsDownloads()
    {
        var data = TestServer.RandomBytes(400 * 1024, seed: 21);
        var url = _server.AddFile("limited.bin", data);
        var m = NewManager(s => s.SpeedLimitKBps = 200);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var item = m.Add(url);
        await m.WaitForIdleAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.True(sw.Elapsed.TotalSeconds >= 1.2, $"finished too fast: {sw.Elapsed.TotalSeconds:0.00}s");
    }

    [Fact]
    public async Task Remove_DeletesPartialFile()
    {
        _server.ThrottleBytesPerSecond = 128 * 1024;
        var url = _server.AddFile("cancel.bin", TestServer.RandomBytes(2 * 1024 * 1024));
        var m = NewManager();
        var item = m.Add(url);
        await WaitUntil(() => item.Downloaded > 64 * 1024);
        await m.RemoveAsync(item, deleteFile: true);
        Assert.Empty(m.Items);
        Assert.False(Directory.EnumerateFiles(_dir, "*" + DownloadEngine.TempExtension).Any());
    }

    public void Dispose()
    {
        foreach (var m in _managers) m.Dispose();
        _server.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }
}
