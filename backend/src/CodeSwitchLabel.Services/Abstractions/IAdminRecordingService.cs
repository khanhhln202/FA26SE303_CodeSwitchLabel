using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Abstractions;

/// <summary>Danh sách bản ghi âm cho Admin: mỗi dòng là MỘT CẶP, trạng thái do BE tính.</summary>
public interface IAdminRecordingService
{
    Task<RecordingSummary> SummaryAsync(CancellationToken ct);
    Task<RecordingFilters> FiltersAsync(CancellationToken ct);
    Task<PagedResult<AdminRecordingPairDto>> GetPairsAsync(
        PageRequest query, CancellationToken ct = default);
}

public record RecordingSummary(int Approved, int Rejected, int Pending, decimal Duration);
public record RecordingFilters(string[] Speakers, string[] Topics);
public record PairSearch : PageRequest
{
    public string? Speaker { get; init; }
    public string? Topic { get; init; }
    public string? PairStatus { get; init; }
    public bool HideQcFailed { get; init; }
    public string? Keywords { get; init; }
    public DateTimeOffset? ReviewedFrom { get; init; }
    public DateTimeOffset? ReviewedTo { get; init; }
}
