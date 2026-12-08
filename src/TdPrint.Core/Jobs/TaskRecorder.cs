using System.Globalization;
using Microsoft.Extensions.Logging;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Jobs;

/// <summary>任务状态记录，字段与旧版 activity.rs 一致，也是 WebSocket 状态推送的来源。</summary>
public sealed record TaskLogEntry(
    string Timestamp,
    string? RequestId,
    string? BatchId,
    string? JobId,
    string? Origin,
    JobStatus Status,
    string Message);

/// <summary>打印机、纸张、份数，写入任务历史摘要。</summary>
public sealed record TaskPrintMetadata(string? PrinterName, string? PaperName, int? Copies);

/// <summary>
/// 任务状态的唯一出口：写内存日志（最近 500 条，测试用来观察状态顺序）、写任务历史，
/// 并通知 WebSocket 连接（每个连接只推送自己提交的任务）。
/// </summary>
public sealed class TaskRecorder(TaskHistoryStore? history, ILogger logger)
{
    public const int LogCapacity = 500;

    private readonly object _gate = new();
    private readonly LinkedList<TaskLogEntry> _entries = new();

    public event Action<TaskLogEntry>? StatusChanged;

    public TaskHistoryStore? History => history;

    public void Record(QueuedJob job, JobStatus status, string message, TaskPrintMetadata? metadata = null)
    {
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        var entry = new TaskLogEntry(timestamp, job.RequestId, job.BatchId, job.Job.JobId, null, status, message);
        lock (_gate)
        {
            _entries.AddLast(entry);
            while (_entries.Count > LogCapacity)
            {
                _entries.RemoveFirst();
            }
        }
        if (status == JobStatus.Failed)
        {
            logger.LogWarning("Job {JobId} failed: {Message}", job.Job.JobId, message);
        }
        else
        {
            logger.LogInformation("Job {JobId} {Status}: {Message}", job.Job.JobId, status.Name(), message);
        }

        try
        {
            history?.RecordEvent(new NewTaskHistoryEvent(
                job.Job.JobId,
                job.RequestId,
                job.BatchId,
                TaskHistoryStore.SourceWebSocket,
                status,
                message.Length == 0 ? null : message,
                metadata?.PrinterName,
                metadata?.PaperName,
                metadata?.Copies,
                timestamp));
        }
        catch (Exception error)
        {
            logger.LogError(error, "Failed to record task history event");
        }

        StatusChanged?.Invoke(entry);
    }

    /// <summary>从旧到新。</summary>
    public IReadOnlyList<TaskLogEntry> Recent()
    {
        lock (_gate)
        {
            return _entries.ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
        history?.Clear();
    }
}
