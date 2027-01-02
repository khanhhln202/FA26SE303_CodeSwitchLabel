using System.ComponentModel.DataAnnotations;

namespace CodeSwitchLabel.Services.Dtos;

public record RecordingDays(int Record = 7, int Review = 7, int Redo = 4, int RedoReview = 3, int Reserve = 7);
public record ContributionDays(int Write = 7, int Review = 4);
public record ContributionSchedule(DateTimeOffset WriteUntil, DateTimeOffset ReviewUntil, long? Version = null);
public record AdvanceRequest([Required] string ExpectedStage, long Version, [Required] string RequestId);
public record ReserveRequest([Required] List<string> ScriptIds, [Required] string RequestId);
public record ChildRequest([Required] string Kind, [Required] List<AssignmentQuotaRequest> Assignments,
    DateTimeOffset Deadline, [Required] string RequestId, List<long>? TaskScriptIds = null, long? FromUserId = null);
public record SplitChildrenRequest([Required, MinLength(1), MaxLength(100)] List<ReworkSplit> Splits,
    [Required] string RequestId, long Version);
public record ReworkSplit([Required] string Kind, [Required] AssignmentQuotaRequest Assignment,
    DateTimeOffset Deadline, List<long>? TaskScriptIds = null, long? FromUserId = null);
public record CloseShortRequest([Required] string ExpectedStage, long Version,
    [Required] string RequestId, [Required, StringLength(500)] string Reason);
public record CoordinationItem(long? TaskScriptId, string ScriptId, long TaskId, long? UserId,
    string Status, string? Reason, DateTimeOffset? Deadline, string? Preview = null,
    IReadOnlyList<RetakeFeedback>? RetakeReasons = null);
public record CoordinationTotals(int TargetQty, int Submitted, int Reviewed, int Approved, int Rejected,
    int PendingReview, int MissingQty, int UnassignedQty, int ReserveRemaining);
public record CoordinationResult(long TaskId, string? Stage, long Version, DateTimeOffset ChangedAt,
    CoordinationTotals Progress, long[] ChildTaskIds, int AssignedQty = 0, TaskListItemDto? Child = null, string? CloseReason = null,
    long[]? ReviewTaskIds = null);
public record CoordinationPage(long TaskId, string? Stage, long Version, bool Overdue,
    RecordingSchedule? RecordingSchedule, ContributionSchedule? ContributionSchedule, CoordinationTotals Progress,
    IReadOnlyList<TaskListItemDto> Children, IReadOnlyList<TaskAssigneeDto> Speakers,
    IReadOnlyList<TaskAssigneeDto> Reviewers, int TotalItems, IReadOnlyList<CoordinationItem> Items,
    ReportProgress? ReportReview = null, string? CloseReason = null,
    long[]? ReviewTaskIds = null);
public record ReportProgress(long? ReportReviewTaskId, int Total, int Done, int Waiting, IReadOnlyList<ReportLoad> Loads);
public record ReportLoad(long? ReviewerId, int Total, int Waiting);

public record ReportItem(long ProposalId, string ScriptId, long? AssignedReviewerId, string Status);
public record ChangeReviewersRequest(string ExpectedStage, long Version, string RequestId, string Scope,
    List<AssignmentQuotaRequest> Reviewers, List<long>? TaskIds = null);
