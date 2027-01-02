using CodeSwitchLabel.Repositories.Enums;

namespace CodeSwitchLabel.Services.Reviews;

/// <summary>
/// Vì sao một bản ghi chưa duyệt được. Màn hình danh sách của Reviewer hiện lý do này ngay,
/// thay vì để người ta bấm vào rồi mới nhận lỗi.
/// </summary>
public enum ReviewBlocker
{
    /// <summary>Duyệt được ngay.</summary>
    None,

    /// <summary>Bản ghi do chính người đang xem thu.</summary>
    OwnRecording,

    /// <summary>Người đang xem đã duyệt bản này rồi; mỗi người chỉ được một lượt.</summary>
    AlreadyReviewedByMe,

    /// <summary>Bản ghi không còn ở trạng thái chờ duyệt.</summary>
    NotPendingReview,

    /// <summary>Đã đủ số lượt duyệt cần có, đang chờ database chốt.</summary>
    RoundsFull,

    /// <summary>Bản còn lại của cặp bị trượt QC; không duyệt riêng bản đạt.</summary>
    PairQcFailed
}

/// <summary>
/// Luật duyệt theo lược đồ nhóm chốt: mỗi bản ghi nhận tối đa <c>review.rounds_required</c>
/// lượt duyệt mù độc lập (mặc định 3, đổi được qua <c>system_config</c>) và chốt theo đa số
/// NGAY KHI một bên đã quá bán — những lượt còn lại không lật được kết quả nữa.
///
/// CHỖ CHỐT THẬT SỰ NẰM DƯỚI DATABASE — trigger trg_review_majority. Lớp này chỉ là bản sao
/// để tầng trên biết còn thiếu mấy lượt và để kiểm thử luật, KHÔNG được dùng để ghi trạng thái.
///
/// Trigger đọc cùng một tham số <c>review.rounds_required</c> nên hai bên không thể lệch nhau.
/// </summary>
public static class ReviewRules
{
    /// <summary>Số lượt duyệt mặc định khi chưa có cấu hình.</summary>
    public const int DefaultRoundsRequired = 3;

    public static int NextRound(int existingReviews) => existingReviews + 1;

    public static bool IsComplete(int reviewCount, int roundsRequired) => reviewCount >= roundsRequired;

    /// <summary>
    /// Kết quả theo đa số, viết giống hệt trigger: đủ số lượt thì bên nào quá nửa thì thắng.
    /// Trả null khi chưa đủ lượt — lúc đó bản ghi vẫn nằm chờ.
    /// </summary>
    public static int MajorityOf(int roundsRequired) => (roundsRequired / 2) + 1;

    /// <summary>
    /// Trạng thái của CẶP: một bản bị từ chối thì cặp từ chối; lỗi QC ở một bản làm cặp
    /// không đạt QC; đủ cả hai bản đạt mới là đạt; các trường hợp còn lại đang chờ.
    /// </summary>
    public static RecordingStatus PairOutcome(RecordingStatus? cs, RecordingStatus? vi)
    {
        if (cs == RecordingStatus.Rejected || vi == RecordingStatus.Rejected)
            return RecordingStatus.Rejected;
        if (cs == RecordingStatus.QcFailed || vi == RecordingStatus.QcFailed)
            return RecordingStatus.QcFailed;
        if (cs == RecordingStatus.Approved && vi == RecordingStatus.Approved)
            return RecordingStatus.Approved;
        return RecordingStatus.PendingReview;
    }

    public static RecordingStatus? Outcome(IReadOnlyList<ReviewDecision> decisions, int roundsRequired)
    {
        if (roundsRequired < 1) throw new ArgumentOutOfRangeException(nameof(roundsRequired));

        var quaBan = MajorityOf(roundsRequired);
        var approved = decisions.Count(d => d == ReviewDecision.Approved);
        var rejected = decisions.Count - approved;

        // Quá bán là chốt, không chờ cho đủ lượt: hai phiếu từ chối trên ba vòng thì lượt
        // thứ ba không đổi được gì, mà bản ghi cứ nằm "chờ duyệt" thì người đọc không biết
        // đường thu lại.
        if (approved >= quaBan) return RecordingStatus.Approved;
        if (rejected >= quaBan) return RecordingStatus.Rejected;

        // Đủ lượt mà chưa bên nào quá bán chỉ xảy ra với số vòng CHẴN (2-2 khi cần 4):
        // không đủ phiếu đạt thì trượt, đúng như luật cũ.
        return decisions.Count >= roundsRequired ? RecordingStatus.Rejected : null;
    }

    /// <summary>
    /// Đúng những điều kiện mà GET next đang lọc, nhưng viết thành một hàm thuần để dùng lại được
    /// cho danh sách và cho lúc Reviewer mở thẳng một bản ghi.
    ///
    /// Thứ tự kiểm có chủ ý: bản của chính mình là lý do gốc; đã duyệt rồi thì nói vậy kể cả khi
    /// bản ghi đã chốt xong, vì màn hình cần đánh dấu "mình làm rồi".
    /// </summary>
    public static ReviewBlocker BlockerFor(
        bool isOwnRecording,
        bool reviewedByMe,
        RecordingStatus status,
        int reviewCount,
        int roundsRequired,
        bool siblingQcFailed = false,
        bool inQueue = true)
    {
        if (isOwnRecording) return ReviewBlocker.OwnRecording;
        if (reviewedByMe) return ReviewBlocker.AlreadyReviewedByMe;
        if (!inQueue || status != RecordingStatus.PendingReview) return ReviewBlocker.NotPendingReview;
        if (siblingQcFailed) return ReviewBlocker.PairQcFailed;
        if (IsComplete(reviewCount, roundsRequired)) return ReviewBlocker.RoundsFull;

        return ReviewBlocker.None;
    }

    /// <summary>
    /// Thế hoà 1–1 nào có lượt duyệt gần nhất MỚI hơn mốc trả về thì coi như máy duyệt đang lo,
    /// nên giấu khỏi danh sách của người duyệt. Trả <c>null</c> nghĩa là KHÔNG giấu bản nào.
    ///
    /// <para>
    /// Vì sao cần giấu: từ khi bật máy duyệt tự động, vòng ba của một thế hoà thuộc về máy.
    /// Mời người vào vòng đó là mời họ làm một việc mà một phút sau máy cũng làm.
    /// </para>
    ///
    /// <para>
    /// VÌ SAO LÀ MỐC THỜI GIAN chứ không phải "máy đã bỏ cuộc chưa": bộ đếm
    /// <c>AiReviewRetryBudget</c> nằm trong bộ nhớ của tiến trình nền, không có trong database
    /// và mất khi API khởi động lại, nên câu truy vấn danh sách không hỏi nó được. Mốc thời
    /// gian thì nằm sẵn trong <c>review.reviewed_at</c>, và nó bắt được MỌI kiểu hỏng chứ
    /// không riêng hết lượt thử: có người tắt công tắc, nhà cung cấp nhận dạng chết, tiến
    /// trình nền treo, container dừng. Thế hoà nào nằm đó quá lâu thì hiện lại cho người,
    /// bất kể vì lý do gì.
    /// </para>
    ///
    /// <para>
    /// Thời gian ân hạn suy ra từ chính nhịp quét: máy có <c>maxAttempts</c> lần thử, mỗi lượt
    /// quét một lần, cộng thêm một nhịp dự phòng. Ai đổi nhịp quét thì ân hạn tự đổi theo —
    /// không có con số rời nào để quên đồng bộ.
    /// </para>
    /// </summary>
    /// <param name="aiReviewEnabled"><c>ai_review.enabled</c> — tắt thì máy không phán được gì.</param>
    /// <param name="autoEnabled"><c>ai_review.auto_enabled</c> — tắt thì không ai nhặt thế hoà.</param>
    /// <param name="scanInterval"><c>ai_review.auto_interval_seconds</c>.</param>
    /// <param name="maxAttempts">Số lần máy thử một bản ghi trước khi bỏ qua.</param>
    public static DateTimeOffset? HideTiesNewerThan(
        bool aiReviewEnabled,
        bool autoEnabled,
        TimeSpan scanInterval,
        int maxAttempts,
        DateTimeOffset now)
    {
        // Thiếu một trong hai công tắc là không có ai nhặt thế hoà. Giấu lúc đó là tạo ra
        // bản ghi không ai chạm được — đúng thứ van này sinh ra để chặn.
        if (!aiReviewEnabled || !autoEnabled) return null;

        return now - scanInterval * (maxAttempts + 1);
    }
}
