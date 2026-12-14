using System.ComponentModel.DataAnnotations;

namespace CodeSwitchLabel.Services.Dtos;

public record CreateFreeBatchRequest
{
    [Required, StringLength(200, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;

    [Required, MinLength(1), MaxLength(10_000)]
    public List<string> ScriptIds { get; init; } = [];

    /// <summary>Chủ đề bắt buộc khi nhập file; để trống thì suy ra từ các câu.</summary>
    [StringLength(100)]
    public string? Domain { get; init; }
}

public record MergeFreeBatchesRequest
{
    [Required, MaxLength(100)]
    public List<long> BatchIds { get; init; } = [];

    [MaxLength(100)]
    public List<long>? WaveIds { get; init; } = [];

    [Required, StringLength(200, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;

    [StringLength(100)]
    public string? Domain { get; init; }
}

public record ScriptStatusHistoryDto(
    string Status,
    DateTimeOffset At,
    string? ChangedBy);

public record FreeBatchScriptDto(
    string ScriptId,
    string CsContent,
    string ViContent,
    string Domain,
    long CreatedBy,
    long? ImportBatchId,
    long? ContributionTaskId,
    long? WaveId,
    DateTimeOffset CreatedAt,
    bool IsAvailable,
    bool IsPending = false);

public record FreeBatchDto(
    long FreeBatchId,
    string Name,
    string Domain,
    long CreatedBy,
    DateTimeOffset CreatedAt,
    int ScriptCount,
    int AvailableCount,
    IReadOnlyList<FreeBatchScriptDto>? Scripts = null,
    int InTaskCount = 0,
    int RecordedCount = 0,
    int LockedCount = 0,
    IReadOnlyList<long>? SourceFreeBatchIds = null,
    IReadOnlyList<long>? SourceWaveIds = null);

public record ContributionPoolQuery : PageRequest
{
    [Required, StringLength(100)]
    public string? Domain { get; init; }
}

public record DomainPoolDto(
    string Domain,
    string DomainName,
    int TotalCount,
    int AvailableCount,
    int InTaskCount,
    int RecordedCount,
    int LockedCount,
    int MigratedFreeBatchCount = 0,
    int PendingCount = 0);

public record TaskPoolDto(
    long TaskId,
    string? Description,
    string Domain,
    string Status,
    DateTimeOffset CreatedAt,
    int TotalCount,
    int AvailableCount,
    int InTaskCount,
    int RecordedCount,
    int LockedCount);
