using TdPrint.Core.Jobs;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Tests;

public class TaskHistoryTests
{
    private static NewTaskHistoryEvent Event(string jobId, JobStatus status, string at, string? printer = null) =>
        new(jobId, "r1", null, TaskHistoryStore.SourceWebSocket, status, status.Name(), printer, null, null, at);

    [Fact]
    public void LaterEventsUpdateTheSummaryButKeepKnownFields()
    {
        using var store = TaskHistoryStore.OpenInMemory();
        store.RecordEvent(Event("J1", JobStatus.Printing, "2026-12-07T10:00:00Z", printer: "LABEL"));
        store.RecordEvent(Event("J1", JobStatus.Submitted, "2026-12-07T10:00:01Z"));

        var job = Assert.Single(store.RecentJobs(10));
        Assert.Equal("submitted", job.CurrentStatus);
        Assert.Equal("LABEL", job.PrinterName);
        Assert.Equal("2026-12-07T10:00:00Z", job.CreatedAt);
        Assert.Equal("2026-12-07T10:00:01Z", job.FinishedAt);
        Assert.Equal(["printing", "submitted"], store.EventsForJob("J1").Select(item => item.Status));
    }

    [Fact]
    public void RecentJobsAreNewestFirstAndLimited()
    {
        using var store = TaskHistoryStore.OpenInMemory();
        store.RecordEvent(Event("A", JobStatus.Queued, "2026-12-07T10:00:00Z"));
        store.RecordEvent(Event("B", JobStatus.Queued, "2026-12-07T10:00:02Z"));
        store.RecordEvent(Event("C", JobStatus.Queued, "2026-12-07T10:00:01Z"));

        Assert.Equal(["B", "C"], store.RecentJobs(2).Select(job => job.JobId));
        Assert.Null(store.RecentJobs(1)[0].FinishedAt);
    }

    [Fact]
    public void FileStoreSurvivesReopen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tdprint-history-{Guid.NewGuid():N}", TaskHistoryStore.FileName);
        using (var store = TaskHistoryStore.OpenFile(path))
        {
            store.RecordEvent(Event("J1", JobStatus.Failed, "2026-12-07T10:00:00Z"));
        }
        using (var reopened = TaskHistoryStore.OpenFile(path))
        {
            Assert.Equal("failed", Assert.Single(reopened.RecentJobs(10)).CurrentStatus);
        }
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
    }
}
