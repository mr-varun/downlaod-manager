namespace Vdm.Core;

/// <summary>Global token-bucket speed limiter shared by every connection. 0 = unlimited.</summary>
public sealed class SpeedLimiter
{
    private readonly object _lock = new();
    private long _bytesPerSecond;
    private double _tokens;
    private long _lastTicks = Environment.TickCount64;

    public long BytesPerSecond
    {
        get => Interlocked.Read(ref _bytesPerSecond);
        set { Interlocked.Exchange(ref _bytesPerSecond, Math.Max(0, value)); }
    }

    public async ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        while (true)
        {
            long limit = BytesPerSecond;
            if (limit <= 0) return;
            int delayMs;
            lock (_lock)
            {
                long now = Environment.TickCount64;
                _tokens = Math.Min(limit, _tokens + (now - _lastTicks) * limit / 1000.0);
                _lastTicks = now;
                if (_tokens >= bytes || _tokens >= limit)
                {
                    _tokens -= bytes;
                    return;
                }
                delayMs = (int)Math.Clamp((bytes - _tokens) * 1000.0 / limit, 5, 1000);
            }
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }
    }
}
