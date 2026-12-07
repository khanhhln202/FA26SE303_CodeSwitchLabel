using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Abstractions;

public interface ISourceVideoQualityService
{
    SourceVideoQualityChecklistDto GetChecklist();

    Task<SourceVideoQualitySummaryDto> GetSummaryAsync(CancellationToken ct = default);

    Task<SourceVideoLabelEvaluationDto> EvaluateAsync(
        SourceVideoLabelEvaluationRequest request, CancellationToken ct = default);
}
