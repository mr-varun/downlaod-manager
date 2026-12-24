namespace Vdm.Core;

/// <summary>
/// One byte range of a download. <see cref="End"/> is inclusive; -1 means "until the end of the stream"
/// (used for single-stream downloads of unknown size).
/// </summary>
public sealed class Segment
{
    public long Start { get; set; }
    public long End { get; set; }
    public long Downloaded { get; set; }

    public long Position => Start + Downloaded;

    public long Length => End < 0 ? -1 : End - Start + 1;

    public long Remaining => End < 0 ? long.MaxValue : Math.Max(0, End - Position + 1);

    public bool IsDone => End >= 0 && Position > End;

    public Segment Clone() => new() { Start = Start, End = End, Downloaded = Downloaded };
}
