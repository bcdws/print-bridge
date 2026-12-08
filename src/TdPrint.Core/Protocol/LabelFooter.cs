using System.Text.Json.Serialization;

namespace TdPrint.Core.Protocol;

/// <summary>
/// 面单附加信息（任务字段 <c>footer</c>）：TdPrint 把面单贴顶缩放，在面单下方写这些文字，合成一页后打印。
/// 内容由调用方决定，如 ERP 面单预打印的「SKU * 数量  库位」。
/// </summary>
public sealed class LabelFooter
{
    public const int MaxTitleLength = 100;
    public const int MaxColumns = 4;
    public const int MaxRows = 50;
    public const int MaxCellLength = 64;
    public const double DefaultFontSizePt = 8;
    public const double MinFontSizePt = 6;
    public const double MaxFontSizePt = 24;

    /// <summary>单行标题，可选。</summary>
    public string? Title { get; set; }

    /// <summary>表头，可选；有表头时每行格数必须与它一致。</summary>
    public List<string>? Columns { get; set; }

    /// <summary>表格行，可选。</summary>
    public List<List<string>>? Rows { get; set; }

    /// <summary>字号（pt），可选，默认 <see cref="DefaultFontSizePt"/>；仓库嫌字小时由调用方调大。</summary>
    public double? FontSizePt { get; set; }

    [JsonIgnore]
    public double EffectiveFontSizePt => FontSizePt ?? DefaultFontSizePt;

    /// <summary>字段限制，见 docs/protocol.md。返回 null 表示通过。</summary>
    public string? Validate()
    {
        if (FontSizePt is { } size && !(size >= MinFontSizePt && size <= MaxFontSizePt))
        {
            return $"footer.font_size_pt must be between {MinFontSizePt} and {MaxFontSizePt}";
        }
        if (Title is { Length: > MaxTitleLength })
        {
            return $"footer.title must be at most {MaxTitleLength} characters";
        }
        if (Columns is not null && (Columns.Count is 0 or > MaxColumns || Columns.Any(cell => cell is null || cell.Length > MaxCellLength)))
        {
            return $"footer.columns must have 1 to {MaxColumns} cells of at most {MaxCellLength} characters";
        }
        if (Rows is { Count: > MaxRows })
        {
            return $"footer.rows must have at most {MaxRows} rows";
        }
        foreach (var row in Rows ?? [])
        {
            if (row is null || row.Count is 0 or > MaxColumns || (Columns is not null && row.Count != Columns.Count))
            {
                return Columns is null
                    ? $"footer.rows: each row must have 1 to {MaxColumns} cells"
                    : "footer.rows: each row must have as many cells as footer.columns";
            }
            if (row.Any(cell => cell is null || cell.Length > MaxCellLength))
            {
                return $"footer.rows: each cell must be a string of at most {MaxCellLength} characters";
            }
        }
        return string.IsNullOrWhiteSpace(Title) && (Rows is null || Rows.Count == 0)
            ? "footer requires title or rows"
            : null;
    }
}
