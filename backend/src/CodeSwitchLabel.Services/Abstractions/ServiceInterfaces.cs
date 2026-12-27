using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Abstractions;

public interface IAuthService
{
    Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<LoginResponse> GoogleLoginAsync(GoogleLoginRequest request, CancellationToken ct = default);
    Task<LoginResponse> RegisterSpeakerAsync(RegisterSpeakerRequest request, CancellationToken ct = default);

    /// <summary>Lưu đồng ý phiên bản điều khoản, kèm bản giấy đã ký nếu có.</summary>
    Task AcceptConsentAsync(
        long userId, string version, string? signatureDataUrl,
        Stream? document, string? documentName, string? contentType,
        CancellationToken ct = default);

    Task<CurrentUserDto> GetCurrentUserAsync(long userId, CancellationToken ct = default);
}

public interface IScriptService
{
    Task<PagedResult<ScriptListItemDto>> SearchAsync(ScriptSearchRequest request, CancellationToken ct = default);

    Task<ScriptDetailDto> GetAsync(string scriptId, CancellationToken ct = default);

    /// <summary>Admin thêm tay một cặp câu — vào thẳng trạng thái đã duyệt kèm lượt duyệt tự động.</summary>
    Task<ScriptDetailDto> CreateAsync(CreateScriptRequest request, long createdById, CancellationToken ct = default);

    /// <summary>Speaker hoặc Reviewer đóng góp một cặp câu — nằm chờ duyệt nội dung.</summary>
    Task<ScriptDetailDto> ContributeAsync(CreateScriptRequest request, long contributorId, CancellationToken ct = default);

    /// <summary>Đóng góp hoặc báo lỗi thống nhất theo Type, dùng cho POST /api/speaker/scripts/submit.</summary>
    Task<UnifiedContributionResult> CreateUnifiedAsync(ContributeOrReportRequest request, long userId, CancellationToken ct = default);

    /// <summary>
    /// Admin sửa nội dung một cặp câu đang chờ duyệt hoặc đã sẵn sàng, không ghi lượt duyệt
    /// và không đổi trạng thái. Câu đã có bản ghi âm thì không sửa được.
    /// </summary>
    Task<ScriptDetailDto> UpdatePendingAsync(
        string scriptId, UpdateScriptContentRequest request, CancellationToken ct = default);

    /// <summary>Nhập hàng loạt từ file input_text.json. Câu hợp lệ vào thẳng đã duyệt kèm lượt duyệt tự động; câu hỏng không làm hỏng cả file.</summary>
    Task<ImportResultDto> ImportAsync(
        Stream jsonFile, string fileName, long importedById, long? waveId = null, CancellationToken ct = default,
        string? batchName = null, string? domain = null,
        Func<int, int, CancellationToken, Task>? progress = null, long? importJobId = null, int? bufferQty = null, Guid? claimId = null);
    Task<ImportResultDto> ImportAsync(
        Stream jsonFile, string fileName, long importedById, CancellationToken ct);

    /// <summary>
    /// Nhập file .txt: mỗi cặp đúng hai dòng (câu trộn, câu thuần Việt).
    /// Có LLM thì gán nhãn và nghĩa từ; chưa cấu hình LLM thì gán nhãn bằng luật: từ chung
    /// của hai câu làm mốc, đoạn giữa hai mốc là nghĩa (có thể nhiều từ); hết từ thì để trống.
    /// Câu hợp lệ vào thẳng đã duyệt như luồng import JSON.
    /// </summary>
    Task<ImportResultDto> ImportRawAsync(
        Stream textFile, string fileName, long importedById, string domain, long? waveId = null,
        CancellationToken ct = default, string? batchName = null,
        Func<int, int, CancellationToken, Task>? progress = null, long? importJobId = null, int? bufferQty = null, Guid? claimId = null);
    Task<ImportResultDto> ImportRawAsync(
        Stream textFile, string fileName, long importedById, string domain, CancellationToken ct);

    /// <summary>Chấp nhận hàng loạt câu đang chờ duyệt của một batch nhập.</summary>
    /// <remarks>
    /// Người gọi (Admin) là người duyệt của từng lượt `Accepted`. Dùng luồng duyệt hiện có
    /// (`ReviewAsync`) nên vẫn giữ đủ quy tắc: chủ đề, phân công hàng đợi, lịch sử duyệt và
    /// trạng thái câu. Lỗi của từng câu được ghi lại, không rollback các câu đã duyệt.
    /// Ném `NotFoundException` (`batch_not_found`) nếu batch không tồn tại.
    /// </remarks>
    Task<BatchValidateResultDto> ValidateBatchAsync(
        long batchId, long reviewerId, CancellationToken ct = default);

    Task<PagedResult<ImportBatchDto>> ListBatchesAsync(PageRequest request, CancellationToken ct = default);

    Task<ImportBatchDetailDto> GetBatchAsync(long batchId, CancellationToken ct = default);

    Task<PagedResult<ImportBatchScriptDto>> GetBatchScriptsAsync(
        long batchId, PageRequest request, CancellationToken ct = default);

    Task<PagedResult<ImportBatchScriptDto>> GetWaveScriptsAsync(
        long waveId, PageRequest request, CancellationToken ct = default);

    Task<ImportBatchDto> MergeBatchesAsync(MergeImportBatchesRequest request, long mergedById, CancellationToken ct = default);

    /// <summary>Duyệt nội dung: chấp nhận, sửa cả cặp, hoặc từ chối kèm lý do.</summary>
    Task<ScriptDetailDto> ReviewAsync(
        string scriptId, long userId, ReviewScriptRequest request, CancellationToken ct = default);

    /// <summary>
    /// Xoá CỨNG một câu đang chờ duyệt hoặc đã sẵn sàng. Chặn nếu đã có bản ghi âm —
    /// câu đã thu phải dùng đường xoá mềm/discard-pair để không làm mồ côi audio.
    /// </summary>
    Task DeletePendingAsync(string scriptId, CancellationToken ct = default);

    /// <summary>
    /// Ngừng dùng một câu (xoá mềm): PendingValidation/Validated → Deactivated.
    /// Chặn nếu câu đã có bản ghi âm.
    /// </summary>
    Task<ScriptDetailDto> DeactivateAsync(string scriptId, CancellationToken ct = default);

    /// <summary>Khôi phục câu đã bị loại/ngừng dùng (Rejected/Deactivated) về chờ duyệt.</summary>
    Task<ScriptDetailDto> ReactivateAsync(string scriptId, CancellationToken ct = default);
}

public interface IScriptImportJobService
{
    Task<ScriptImportJobDto> EnqueueAsync(
        Stream file, string fileName, long submittedBy, string? batchName, string? domain,
        long? waveId, int? bufferQty, CancellationToken ct = default, bool createsWave = false);
    Task<IReadOnlyList<ScriptImportJobDto>> ListAsync(long submittedBy, CancellationToken ct = default);
    Task<ScriptImportJobDetailDto> GetAsync(long jobId, long submittedBy, CancellationToken ct = default);
    Task RecoverInterruptedAsync(CancellationToken ct = default);
    Task RetryPayloadCleanupAsync(CancellationToken ct = default);
    Task<bool> ProcessNextAsync(CancellationToken ct = default);
    Task UpdateProgressAsync(long jobId, int processed, int total, CancellationToken ct = default);
}

public interface IScriptAssignmentService
{
    /// <summary>Toàn bộ gói câu đã ghim cho Speaker trong task, kèm trạng thái từng câu.</summary>
    Task<SpeakerTaskScriptListDto> GetPackageAsync(
        long speakerId, long taskId, CancellationToken ct = default);

    Task SetPronunciationFlagAsync(
        long speakerId, long taskId, string scriptId, bool flagged, CancellationToken ct = default);

    /// <summary>
    /// Cặp câu tiếp theo để thu âm, kèm danh sách biến thể còn thiếu. `exclude` là các câu
    /// Speaker vừa bỏ qua trong phiên — chỉ để tránh trả lại ngay, không lưu DB.
    /// </summary>
    Task<NextScriptDto?> GetNextAsync(
        long speakerId, long? taskId, IReadOnlyCollection<string>? exclude = null,
        CancellationToken ct = default);

    /// <summary>
    /// Đánh dấu câu là bỏ qua trong gói của Speaker rồi trả câu kế tiếp. Câu vẫn nằm
    /// trong gói và thu lại được bất cứ lúc nào.
    /// </summary>
    Task<NextScriptDto?> SkipAsync(
        long speakerId, string scriptId, long? taskId, CancellationToken ct = default);
}

public interface ISystemConfigService
{
    Task<int> GetIntAsync(string key, int fallback, CancellationToken ct = default);
    Task<bool> GetBoolAsync(string key, bool fallback, CancellationToken ct = default);
    Task<decimal> GetDecimalAsync(string key, decimal fallback, CancellationToken ct = default);
    Task<IReadOnlyList<SystemConfigDto>> GetAllAsync(CancellationToken ct = default);
    Task<SystemConfigDto> GetAsync(string key, CancellationToken ct = default);
    Task UpdateAsync(string key, string value, long updatedById, CancellationToken ct = default);
}

public interface IReasonService
{
    Task<IReadOnlyList<ReasonDto>> GetRejectionReasonsAsync(bool activeOnly, CancellationToken ct = default);
    Task<IReadOnlyList<ReasonDto>> GetScriptErrorReasonsAsync(bool activeOnly, CancellationToken ct = default);
}

/// <summary>Số liệu cho màn hình quản trị, đọc thẳng từ các view của lược đồ.</summary>
public interface IStatisticsService
{
    Task<DashboardDto> GetDashboardAsync(CancellationToken ct = default);
    Task<IReadOnlyList<SpeakerQualityDto>> GetSpeakerQualityAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ReviewerQualityDto>> GetReviewerQualityAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RejectionStatDto>> GetRejectionStatsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WaveProgressDto>> GetWaveProgressAsync(CancellationToken ct = default);
}

public interface IFreeBatchService
{
    Task<IReadOnlyList<FreeBatchDto>> ListAsync(CancellationToken ct = default);
    Task<PagedResult<FreeBatchDto>> SearchAsync(PageRequest request, string? status, CancellationToken ct = default);
    Task<FreeBatchDto> GetAsync(long batchId, CancellationToken ct = default);
    Task<PagedResult<FreeBatchScriptDto>> GetScriptsAsync(long batchId, PageRequest request, CancellationToken ct = default);
    Task<PagedResult<FreeBatchScriptDto>> GetContributionPoolAsync(
        ContributionPoolQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<DomainPoolDto>> GetDomainPoolsAsync(CancellationToken ct = default);
    Task<PagedResult<FreeBatchScriptDto>> GetDomainPoolScriptsAsync(
        string domain, PageRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<TaskPoolDto>> GetTaskPoolsAsync(long? callerId, bool isAdmin, CancellationToken ct = default);
    Task<PagedResult<FreeBatchScriptDto>> GetTaskPoolScriptsAsync(
        long taskId, PageRequest request, long? callerId = null, bool isAdmin = true, CancellationToken ct = default);
    Task<FreeBatchDto> CreateAsync(CreateFreeBatchRequest request, long createdBy, CancellationToken ct = default);
    Task<FreeBatchDto> MergeAsync(MergeFreeBatchesRequest request, long createdBy, CancellationToken ct = default);
}

/// <summary>Chiến dịch thu thập — task có thể độc lập (wave_id NULL) rồi gắn sau.</summary>
public interface IWaveService
{
    Task EnsureOwnedAsync(long[] waveIds, long callerId, CancellationToken ct);
    Task<AvailableScriptsDto> GetAvailableScriptsAsync(string domain, CancellationToken ct = default);
    Task<AvailableScriptCountDto> GetAvailableScriptCountAsync(string domain, CancellationToken ct = default);
    Task<PagedResult<WaveListItemDto>> SearchAsync(
        WaveSearchRequest request, CancellationToken ct = default);

    Task<WaveDto> GetAsync(
        long waveId, long? callerId = null, bool isAdmin = false, CancellationToken ct = default);

    Task<WaveDashboardDto> GetDashboardAsync(
        long waveId, long? callerId = null, bool isAdmin = false, CancellationToken ct = default);

    /// <summary>
    /// Tạo đợt. Không còn tham số <c>isAdmin</c>: endpoint đã là Admin-only, nên nhánh
    /// "người tạo không phải Admin thì tự gán cho chính mình" không còn tồn tại.
    /// Giao cho ai thì đặt ở <see cref="CreateWaveRequest.AssignedToUserId"/>.
    /// </summary>
    Task<WaveDto> CreateAsync(
        CreateWaveRequest request, long createdById, CancellationToken ct = default);

    Task<WaveDto> CreateFromDomainPoolAsync(CreateWaveFromDomainPoolRequest request, long createdById, CancellationToken ct = default);

    Task<WaveDto> MergeAsync(MergeWavesRequest request, long createdById, CancellationToken ct = default, bool isAdmin = true);

    Task<WaveScriptFillResultDto> FillAvailableScriptsAsync(long waveId, CancellationToken ct = default, int? count = null);

    Task<WaveScriptFillResultDto> FillAvailableScriptsFromFreeBatchesAsync(
        long waveId, FillWaveScriptsRequest request, CancellationToken ct = default);

    Task<WaveDto> UpdateAsync(
        long waveId, UpdateWaveRequest request, long? callerId, bool isAdmin, CancellationToken ct = default);

    Task<WaveDto> AssignAsync(
        long waveId, long? assignedToUserId, CancellationToken ct = default);

    /// <summary>
    /// Xoá chiến dịch. Task đang gắn KHÔNG bị xoá: FK ON DELETE SET NULL nên chúng
    /// tự thành task độc lập và vẫn xoá được ở trang quản lý nhiệm vụ.
    /// </summary>
    Task DeleteAsync(
        long waveId, long? callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>Xoá vĩnh viễn một task khỏi chiến dịch; bản ghi thu âm và lượt duyệt được giữ lại.</summary>
    Task DeleteTaskAsync(
        long waveId, long taskId, long? callerId, bool isAdmin, CancellationToken ct = default);

    /// <summary>
    /// Lấy task thu âm duy nhất của chiến dịch; chưa có thì tạo với chỉ tiêu bằng cả chiến dịch.
    /// Idempotent và có thể tự lấp cặp câu đã duyệt nội dung.
    /// </summary>
    Task<TaskDetailDto> GetOrCreateRecordingTaskAsync(
        long waveId, CreateRecordingTaskRequest request, bool autoFill, long callerId, bool isAdmin,
        CancellationToken ct = default);
}

public record SystemConfigDto(
    string Key, string Value, string ValueType, string? Description, DateTimeOffset UpdatedAt);

/// <param name="ApprovedDurationSec">Tổng thời lượng các bản đã duyệt đạt, tính bằng giây.</param>
public record DashboardDto(
    long TotalWaves,
    long OpenWaves,
    long ActiveWaves,
    long TotalScripts,
    long ValidatedScripts,
    long PendingScripts,
    long TotalRecordings,
    long ApprovedRecordings,
    long RejectedRecordings,
    decimal ApprovedDurationSec,
    double ApprovedDurationHours,
    long Speakers,
    long Reviewers,
    long ReleasedDatasets);

public record SpeakerQualityDto(
    long UserId, string FullName, long Recordings, long Approved, long Rejected, decimal? ApprovalRatePct);

public record ReviewerQualityDto(
    long UserId, string FullName, long ReviewsDone, long Approvals, long Rejections,
    long ReportsProcessed);

public record RejectionStatDto(string ReasonCode, string Category, long TimesUsed);

/// <summary>Tiến độ một chiến dịch, đọc thẳng từ view v_wave_progress.</summary>
public record WaveProgressDto(
    long WaveId,
    string WaveName,
    string Domain,
    int WaveTargetQty,
    WaveStatus WaveStatus,
    long? AssignedTo,
    long AllocatedTaskQty,
    long RemainingTaskQty,
    long TaskCount,
    long CompletedTaskCount);
