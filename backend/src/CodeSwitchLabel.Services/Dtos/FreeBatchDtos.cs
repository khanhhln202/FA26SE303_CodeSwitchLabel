using System.ComponentModel.DataAnnotations;

namespace CodeSwitchLabel.Services.Dtos;

public record CreateFreeBatchRequest
{
    [Required, StringLength(200, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;

    [Required, MinLength(1), MaxLength(10_000)]
    public List<string> ScriptIds { get; init; } = [];
}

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
    bool IsAvailable);

public record FreeBatchDto(
    long FreeBatchId,
    string Name,
    string Domain,
    long CreatedBy,
    DateTimeOffset CreatedAt,
    int ScriptCount,
    int AvailableCount,
    IReadOnlyList<FreeBatchScriptDto>? Scripts = null);
