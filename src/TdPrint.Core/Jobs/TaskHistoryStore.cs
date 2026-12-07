using System.Globalization;
using Microsoft.Data.Sqlite;
using TdPrint.Core.Protocol;

namespace TdPrint.Core.Jobs;

/// <summary>任务历史里的任务摘要，字段与前端 TaskHistoryJob 一致。</summary>
public sealed record TaskHistoryJob(
    string JobId,
    string? RequestId,
    string? BatchId,
    string Source,
    string CurrentStatus,
    string? CurrentMessage,
    string? PrinterName,
    string? PaperName,
    int? Copies,
    string CreatedAt,
    string UpdatedAt,
    string? FinishedAt);

public sealed record TaskHistoryEvent(long Id, string JobId, string Status, string? Message, string OccurredAt);

public sealed record NewTaskHistoryEvent(
    string JobId,
    string? RequestId,
    string? BatchId,
    string Source,
    JobStatus Status,
    string? Message,
    string? PrinterName,
    string? PaperName,
    int? Copies,
    string OccurredAt);

/// <summary>
/// 本地任务历史（SQLite），表结构与旧版 task_history.rs 相同，
/// 继续使用 <c>%APPDATA%\com.td.printbridge\task_history.sqlite3</c>，升级后旧记录还在。
/// </summary>
public sealed class TaskHistoryStore : IDisposable
{
    public const string FileName = "task_history.sqlite3";
    public const string SourceWebSocket = "web_socket";

    private readonly object _gate = new();
    private readonly SqliteConnection _connection;

    public TaskHistoryStore(string connectionString)
    {
        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        Execute("""
            CREATE TABLE IF NOT EXISTS task_history_jobs (
                job_id TEXT PRIMARY KEY,
                request_id TEXT NULL,
                batch_id TEXT NULL,
                source TEXT NOT NULL,
                current_status TEXT NOT NULL,
                current_message TEXT NULL,
                printer_name TEXT NULL,
                paper_name TEXT NULL,
                copies INTEGER NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                finished_at TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS task_history_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                job_id TEXT NOT NULL,
                status TEXT NOT NULL,
                message TEXT NULL,
                occurred_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_task_history_jobs_updated_at ON task_history_jobs (updated_at);
            CREATE INDEX IF NOT EXISTS idx_task_history_events_job_id ON task_history_events (job_id, occurred_at);
            """);
    }

    public static TaskHistoryStore OpenFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new TaskHistoryStore(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
    }

    public static TaskHistoryStore OpenInMemory() => new("Data Source=:memory:");

    public static string DefaultPath(string configPath) =>
        Path.Combine(Path.GetDirectoryName(configPath)!, FileName);

    /// <summary>写入一条状态事件并更新任务摘要（与旧版 record_event 的 SQL 一致）。</summary>
    public void RecordEvent(NewTaskHistoryEvent item)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();
            using (var insert = _connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO task_history_events (job_id, status, message, occurred_at) VALUES ($job, $status, $message, $at)";
                insert.Parameters.AddWithValue("$job", item.JobId);
                insert.Parameters.AddWithValue("$status", item.Status.Name());
                insert.Parameters.AddWithValue("$message", (object?)item.Message ?? DBNull.Value);
                insert.Parameters.AddWithValue("$at", item.OccurredAt);
                insert.ExecuteNonQuery();
            }
            using (var upsert = _connection.CreateCommand())
            {
                upsert.Transaction = transaction;
                upsert.CommandText = """
                    INSERT INTO task_history_jobs (
                        job_id, request_id, batch_id, source, current_status, current_message,
                        printer_name, paper_name, copies, created_at, updated_at, finished_at
                    ) VALUES ($job, $request, $batch, $source, $status, $message, $printer, $paper, $copies, $at, $at, $finished)
                    ON CONFLICT(job_id) DO UPDATE SET
                        request_id = COALESCE(excluded.request_id, task_history_jobs.request_id),
                        batch_id = COALESCE(excluded.batch_id, task_history_jobs.batch_id),
                        source = excluded.source,
                        current_status = excluded.current_status,
                        current_message = excluded.current_message,
                        printer_name = COALESCE(excluded.printer_name, task_history_jobs.printer_name),
                        paper_name = COALESCE(excluded.paper_name, task_history_jobs.paper_name),
                        copies = COALESCE(excluded.copies, task_history_jobs.copies),
                        updated_at = excluded.updated_at,
                        finished_at = COALESCE(excluded.finished_at, task_history_jobs.finished_at)
                    """;
                upsert.Parameters.AddWithValue("$job", item.JobId);
                upsert.Parameters.AddWithValue("$request", (object?)item.RequestId ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$batch", (object?)item.BatchId ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$source", item.Source);
                upsert.Parameters.AddWithValue("$status", item.Status.Name());
                upsert.Parameters.AddWithValue("$message", (object?)item.Message ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$printer", (object?)item.PrinterName ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$paper", (object?)item.PaperName ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$copies", (object?)item.Copies ?? DBNull.Value);
                upsert.Parameters.AddWithValue("$at", item.OccurredAt);
                upsert.Parameters.AddWithValue("$finished", item.Status.IsTerminal() ? item.OccurredAt : DBNull.Value);
                upsert.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    /// <summary>最近的任务，按更新时间倒序。</summary>
    public IReadOnlyList<TaskHistoryJob> RecentJobs(int limit)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT job_id, request_id, batch_id, source, current_status, current_message,
                       printer_name, paper_name, copies, created_at, updated_at, finished_at
                FROM task_history_jobs
                ORDER BY updated_at DESC, job_id DESC
                LIMIT $limit
                """;
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = command.ExecuteReader();
            var jobs = new List<TaskHistoryJob>();
            while (reader.Read())
            {
                jobs.Add(new TaskHistoryJob(
                    reader.GetString(0),
                    NullableString(reader, 1),
                    NullableString(reader, 2),
                    reader.GetString(3),
                    reader.GetString(4),
                    NullableString(reader, 5),
                    NullableString(reader, 6),
                    NullableString(reader, 7),
                    reader.IsDBNull(8) ? null : Convert.ToInt32(reader.GetInt64(8), CultureInfo.InvariantCulture),
                    reader.GetString(9),
                    reader.GetString(10),
                    NullableString(reader, 11)));
            }
            return jobs;
        }
    }

    public IReadOnlyList<TaskHistoryEvent> EventsForJob(string jobId)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT id, job_id, status, message, occurred_at
                FROM task_history_events
                WHERE job_id = $job
                ORDER BY occurred_at ASC, id ASC
                """;
            command.Parameters.AddWithValue("$job", jobId);
            using var reader = command.ExecuteReader();
            var events = new List<TaskHistoryEvent>();
            while (reader.Read())
            {
                events.Add(new TaskHistoryEvent(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), NullableString(reader, 3), reader.GetString(4)));
            }
            return events;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Execute("DELETE FROM task_history_events; DELETE FROM task_history_jobs;");
        }
    }

    public void Dispose() => _connection.Dispose();

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string? NullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
