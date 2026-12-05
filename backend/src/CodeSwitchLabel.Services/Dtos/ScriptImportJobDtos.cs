namespace CodeSwitchLabel.Services.Dtos;

public record ScriptImportJobDto(
    long JobId,
    string FileName,
    string Status,
    int Total,
    int Processed,
    int Imported,
    int Skipped,
    string? Error,
    long? BatchId,
    string? BatchName,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public record ScriptImportJobDetailDto(
    ScriptImportJobDto Job,
    ImportResultDto? Result);
