namespace TdPrint.Core.Commands;

/// <summary>状态检测结果，字段与前端 DoctorReport 一致。status 为 PASS / WARN / FAIL。</summary>
public sealed record DoctorCheck(string Code, string Status, string Message, string? Suggestion = null);

public sealed record DoctorSummary(int Pass, int Warn, int Fail);

public sealed record DoctorReport(IReadOnlyList<DoctorCheck> Checks, DoctorSummary Summary)
{
    public static DoctorReport From(IReadOnlyList<DoctorCheck> checks) => new(
        checks,
        new DoctorSummary(
            checks.Count(check => check.Status == "PASS"),
            checks.Count(check => check.Status == "WARN"),
            checks.Count(check => check.Status == "FAIL")));
}
