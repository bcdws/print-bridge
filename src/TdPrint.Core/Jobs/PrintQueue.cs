using TdPrint.Core.Protocol;

namespace TdPrint.Core.Jobs;

/// <summary>已进入本地队列的任务。HtmlLocalOrigin 是已验证、允许 HTML 渲染访问的本机 Origin。</summary>
public sealed record QueuedJob(string RequestId, string? BatchId, PrintJobInput Job, string? HtmlLocalOrigin);

public enum QueueError
{
    DuplicateJobId,
    DuplicateBatchId,
    InvalidMessage,
}

/// <summary>
/// 内存 FIFO 队列，与旧版 QueueState 一致：job_id / batch_id 在本次运行内只能用一次（含已完成的），
/// 批次要么整批进入，要么整批拒绝。
/// </summary>
public sealed class PrintQueue
{
    private readonly object _gate = new();
    private readonly LinkedList<QueuedJob> _pending = new();
    private readonly HashSet<string> _seenJobIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenBatchIds = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _available = new(0);

    public QueueError? AcceptJob(string requestId, PrintJobInput job, string? htmlLocalOrigin)
    {
        if (!HasValidHtmlSource(job))
        {
            return QueueError.InvalidMessage;
        }
        lock (_gate)
        {
            if (!_seenJobIds.Add(job.JobId))
            {
                return QueueError.DuplicateJobId;
            }
            _pending.AddLast(new QueuedJob(requestId, null, job, HtmlLocalOriginFor(job, htmlLocalOrigin)));
        }
        _available.Release();
        return null;
    }

    public QueueError? AcceptBatch(string requestId, string batchId, IReadOnlyList<PrintJobInput> jobs, string? htmlLocalOrigin)
    {
        if (!jobs.All(HasValidHtmlSource))
        {
            return QueueError.InvalidMessage;
        }
        lock (_gate)
        {
            if (_seenBatchIds.Contains(batchId))
            {
                return QueueError.DuplicateBatchId;
            }
            var batchJobIds = new HashSet<string>(StringComparer.Ordinal);
            if (jobs.Any(job => _seenJobIds.Contains(job.JobId) || !batchJobIds.Add(job.JobId)))
            {
                return QueueError.DuplicateJobId;
            }
            _seenBatchIds.Add(batchId);
            foreach (var job in jobs)
            {
                _seenJobIds.Add(job.JobId);
                _pending.AddLast(new QueuedJob(requestId, batchId, job, HtmlLocalOriginFor(job, htmlLocalOrigin)));
            }
        }
        if (jobs.Count > 0)
        {
            _available.Release(jobs.Count);
        }
        return null;
    }

    /// <summary>尚未被打印线程取走的任务快照。</summary>
    public IReadOnlyList<QueuedJob> Pending()
    {
        lock (_gate)
        {
            return _pending.ToList();
        }
    }

    public async Task<QueuedJob> DequeueAsync(CancellationToken cancellationToken)
    {
        await _available.WaitAsync(cancellationToken);
        lock (_gate)
        {
            var job = _pending.First!.Value;
            _pending.RemoveFirst();
            return job;
        }
    }

    public static string ErrorCode(QueueError error) => error switch
    {
        QueueError.DuplicateJobId => ErrorCodes.JobDuplicated,
        QueueError.DuplicateBatchId => ErrorCodes.BatchDuplicated,
        _ => ErrorCodes.InvalidMessage,
    };

    public static string ErrorMessage(QueueError error) => error switch
    {
        QueueError.DuplicateJobId => "duplicate job id",
        QueueError.DuplicateBatchId => "duplicate batch id",
        _ => "invalid message",
    };

    private static bool HasValidHtmlSource(PrintJobInput job) =>
        job.Format != SupportedFormat.Html || ProtocolUrls.ParseHtmlFileUrl(job.FileUrl) is not null;

    /// <summary>只把本机 Origin 交给与它完全同源的 HTML 任务。</summary>
    private static string? HtmlLocalOriginFor(PrintJobInput job, string? htmlLocalOrigin) =>
        htmlLocalOrigin is not null
        && job.Format == SupportedFormat.Html
        && ProtocolUrls.ParseHtmlFileUrl(job.FileUrl) is { } url
        && ProtocolUrls.Origin(url) == htmlLocalOrigin
            ? htmlLocalOrigin
            : null;
}
