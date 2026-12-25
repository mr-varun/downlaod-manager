using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vdm.Core;

/// <summary>
/// A request to the running app, from the browser extension (through the native host), the command line
/// or a second copy of the app.
/// </summary>
public sealed class IpcRequest
{
    [JsonPropertyName("action")] public string Action { get; set; } = "add";
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("urls")] public List<string>? Urls { get; set; }
    [JsonPropertyName("referrer")] public string? Referrer { get; set; }
    [JsonPropertyName("filename")] public string? FileName { get; set; }
    [JsonPropertyName("userAgent")] public string? UserAgent { get; set; }
    [JsonPropertyName("fileSize")] public long? FileSize { get; set; }
    [JsonPropertyName("mime")] public string? Mime { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    /// <summary>For videos the extension found: "hls", "site" (a page for yt-dlp) or "file".</summary>
    [JsonPropertyName("media")] public string? Media { get; set; }
    /// <summary>The page's title, used as the video's file name.</summary>
    [JsonPropertyName("title")] public string? Title { get; set; }
    /// <summary>The browser's cookies for the link, so downloads that need a sign-in work. Never saved to disk.</summary>
    [JsonPropertyName("cookies")] public List<BrowserCookie>? Cookies { get; set; }
}

/// <summary>One browser cookie as chrome.cookies gives it.</summary>
public sealed class BrowserCookie
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("domain")] public string Domain { get; set; } = "";
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("secure")] public bool Secure { get; set; }
    [JsonPropertyName("hostOnly")] public bool HostOnly { get; set; }
}

public sealed class IpcResponse
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("app")] public string App { get; set; } = "VDM";
    [JsonPropertyName("version")] public string Version { get; set; } = AppInfo.Version;
    [JsonPropertyName("captureExtensions")] public List<string>? CaptureExtensions { get; set; }
    [JsonPropertyName("catchLargerThanMB")] public int? CatchLargerThanMB { get; set; }
}

public static class AppInfo
{
    /// <summary>The name people see. File names, folders, registry entries and the pipe keep "VDM" (see <see cref="InternalName"/>).</summary>
    public const string Name = "Saathi";
    public const string FullName = "Saathi - Personal Hub";

    /// <summary>The app's name before 1.3.0, still used where installed copies look things up. Never change it.</summary>
    public const string InternalName = "VDM";
    public const string Version = "1.3.0";
    public const string NativeHostName = "com.varun.vdm";

    /// <summary>
    /// For development: with VDM_TEST_DIR set, the app keeps its data in that folder, runs next to the
    /// installed copy (own mutex and pipe) and leaves the registry alone. Null for normal use.
    /// </summary>
    public static string? TestDir { get; } =
        Environment.GetEnvironmentVariable("VDM_TEST_DIR") is { Length: > 0 } d && Path.IsPathRooted(d) ? d : null;
    public static string InstanceSuffix => TestDir == null ? "" : "-test";
}

/// <summary>Named-pipe channel between the native host / command line and the running app. Current user only.</summary>
public static class Ipc
{
    public static string PipeName => "VDM-" + Environment.UserName + AppInfo.InstanceSuffix;

    public static async Task<IpcResponse?> SendAsync(IpcRequest request, TimeSpan connectTimeout, string? pipeName = null,
        CancellationToken ct = default)
    {
        using var client = new NamedPipeClientStream(".", pipeName ?? PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync((int)connectTimeout.TotalMilliseconds, ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { return null; }
        catch (IOException) { return null; }
        using var reader = new StreamReader(client, Encoding.UTF8, false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonContext.Default.IpcRequest)).ConfigureAwait(false);
        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        return line == null ? null : JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcResponse);
    }

    /// <summary>Accepts connections until cancelled; each line in is a request, each line out its response.</summary>
    public static async Task ServeAsync(Func<IpcRequest, Task<IpcResponse>> handler, CancellationToken ct, string? pipeName = null)
    {
        while (!ct.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(pipeName ?? PipeName, PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { server.Dispose(); break; }
            catch (IOException) { server.Dispose(); continue; }
            _ = Task.Run(() => HandleClientAsync(server, handler, ct), ct);
        }
    }

    private static async Task HandleClientAsync(NamedPipeServerStream server, Func<IpcRequest, Task<IpcResponse>> handler,
        CancellationToken ct)
    {
        await using (server)
        {
            try
            {
                using var reader = new StreamReader(server, Encoding.UTF8, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null) return;
                IpcResponse resp;
                try
                {
                    var req = JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcRequest) ?? new IpcRequest();
                    resp = await handler(req).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    resp = new IpcResponse { Ok = false, Error = ex.Message };
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, IpcJsonContext.Default.IpcResponse)).ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (OperationCanceledException) { }
        }
    }
}

/// <summary>Chrome/Edge native messaging framing: a 4-byte little-endian length, then UTF-8 JSON.</summary>
public static class NativeMessaging
{
    public const int MaxIncoming = 1024 * 1024;

    public static async Task<string?> ReadAsync(Stream input, CancellationToken ct = default)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(input, header, ct).ConfigureAwait(false)) return null;
        int len = BitConverter.ToInt32(header, 0);
        if (!BitConverter.IsLittleEndian) len = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(len);
        if (len < 0 || len > MaxIncoming) throw new InvalidDataException("Native message too large");
        var body = new byte[len];
        if (!await ReadExactAsync(input, body, ct).ConfigureAwait(false)) return null;
        return Encoding.UTF8.GetString(body);
    }

    public static async Task WriteAsync(Stream output, string json, CancellationToken ct = default)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await output.WriteAsync(header, ct).ConfigureAwait(false);
        await output.WriteAsync(body, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}
