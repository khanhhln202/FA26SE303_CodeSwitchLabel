using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Abstractions;

/// <summary>
/// Corpus hội thoại lấy từ YouTube: nhận link, chạy nền tải + phiên âm, Reviewer chốt câu,
/// Admin tải ZIP. Không đi qua bảng recording vì dữ liệu là đoạn hội thoại dài, không phải cặp câu.
/// </summary>
public interface ISourceVideoService
{
    Task<SegmentLabelAuditDto> AuditSegmentAsync(long videoId, long segmentId, CancellationToken ct, bool preview = false);

    Task<SourceVideoDto> UploadAsync(Stream input, string extension, long userId, CancellationToken ct = default);

    Task<SourceVideoDto> SubmitAsync(
        SubmitSourceVideoRequest request, long userId, CancellationToken ct = default);

    Task<SourceVideoDto> GetAsync(
        long sourceVideoId, long userId, bool isAdmin, CancellationToken ct = default);

    Task<SourceVideoDto> AssignReviewerAsync(
        long sourceVideoId, AssignSourceVideoReviewerRequest request, CancellationToken ct = default);

    Task<PagedResult<SourceVideoListItem>> ListAsync(
        PageRequest page, SourceVideoStatus? status, CancellationToken ct = default);

    /// <summary>
    /// Reviewer nhận video kế tiếp trong task được chọn, hoặc trong mọi task đang giao cho mình
    /// khi taskId để trống. Không truyền stage sẽ ưu tiên bước nhãn để hoàn tất video đang dở.
    /// </summary>
    Task<SourceVideoDto?> ClaimNextAsync(
        long reviewerId, long? taskId, CancellationToken ct = default,
        SourceVideoReviewStage? stage = null, long? sourceVideoId = null);

    Task<SourceVideoDto> SaveSegmentsAsync(
        long sourceVideoId, long reviewerId, SaveSourceSegmentsRequest request,
        CancellationToken ct = default);

    Task<SourceVideoDto> SetSegmentProgressAsync(
        long sourceVideoId, long segmentId, long reviewerId,
        SetSourceSegmentProgressRequest request, CancellationToken ct = default);

    Task<SourceVideoDto> ApproveTranscriptAsync(
        long sourceVideoId, long reviewerId, CancellationToken ct = default);

    Task<SourceVideoDto> SaveLabelsAsync(
        long sourceVideoId, long reviewerId, SaveSourceSegmentLabelsRequest request,
        CancellationToken ct = default);

    Task<SourceVideoDto> SaveCombinedReviewAsync(
        long sourceVideoId, long reviewerId, SaveCombinedSourceVideoReviewRequest request,
        CancellationToken ct = default);

    Task<SourceVideoDto> SuggestLabelsAsync(
        long sourceVideoId, long reviewerId, CancellationToken ct = default);

    /// <summary>Cắt clip WAV cho từng câu sau khi nhãn được duyệt.</summary>
    Task<SourceVideoDto> ApproveAsync(
        long sourceVideoId, long reviewerId, CancellationToken ct = default);

    Task<SourceVideoDto> ApproveSegmentsAsync(long sourceVideoId, long reviewerId, CancellationToken ct = default);

    Task<SourceVideoDto> ApproveCombinedAsync(
        long sourceVideoId, long reviewerId, ApproveCombinedSourceVideoReviewRequest request,
        CancellationToken ct = default);

    /// <summary>Đưa job Failed về hàng đợi. Job đang chạy không bị đụng.</summary>
    Task RetryAsync(long sourceVideoId, CancellationToken ct = default);

    Task<DatasetFileDto> ExportAsync(CancellationToken ct = default);

    Task<DatasetFileDto> ExportVideoAsync(long sourceVideoId, CancellationToken ct = default);

    /// <summary>Một lượt của tiến trình nền. Trả false khi không còn video nào cần xử lý.</summary>
    Task<bool> ProcessNextAsync(CancellationToken ct = default, Action<long, Guid>? onClaim = null);
}
