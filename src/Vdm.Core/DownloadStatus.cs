namespace Vdm.Core;

public enum DownloadStatus
{
    Queued,
    Connecting,
    Downloading,
    Paused,
    Completed,
    Failed,
    Cancelled
}

public static class DownloadStatusExtensions
{
    public static bool IsActive(this DownloadStatus s) =>
        s is DownloadStatus.Connecting or DownloadStatus.Downloading;

    public static bool IsFinished(this DownloadStatus s) => s == DownloadStatus.Completed;

    public static bool CanResume(this DownloadStatus s) =>
        s is DownloadStatus.Paused or DownloadStatus.Failed or DownloadStatus.Cancelled;
}
