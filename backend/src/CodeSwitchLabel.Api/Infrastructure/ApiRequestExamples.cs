using CodeSwitchLabel.Services.Reviews;

namespace CodeSwitchLabel.Api.Infrastructure;

// Ví dụ ở cấp request để không thay đổi schema dùng chung với response.
internal static class ApiRequestExamples
{
    internal const string Script = "s_211000001";
    internal const string Recording = "r_cs_211000001_u101";
    internal const string Domain = "Education";
    internal const string ModelId = "20a12e06-32cb-41b1-b59e-622be938f113";
    const string Cs = "[vi]Em nên [en]scan [vi]tài liệu này";
    const string Vi = "[vi]Em nên quét tài liệu này";
    const string Raw = "Em nên scan tài liệu này";
    const string Name = "Nguyễn Minh Anh";
    const string Email = "minhanh@example.com";
    const string Wave = "Thu âm giáo dục";
    const string Start = "2030-05-01";
    const string End = "2030-05-31T16:59:00Z";

    static readonly object Model = new
    {
        id = ModelId, name = "Máy chủ thử nghiệm", provider = "OpenAI",
        endpoint = "https://example.com/v1", model = "demo", stage = "initial",
        timeoutSeconds = 60, isEnabled = true
    };

    static object TaskBody(string taskType) => new
    {
        taskType, domain = Domain, startDate = Start, deadline = End, targetQty = 10
    };

    public static object? Get(string? schema) => schema switch
    {
        "LoginRequest" => new { email = Email, password = "Demo@12345" },
        "GoogleLoginRequest" => new { credential = "GOOGLE_ID_TOKEN" },
        "RegisterSpeakerRequest" => new { fullName = Name, email = Email, password = "Demo@12345", consentAccepted = false },
        "RecordConsentRequest" => new { consentAccepted = true, signatureDataUrl = "data:image/png;base64,..." },
        "ChangePasswordRequest" => new { currentPassword = "Demo@12345", newPassword = "NewDemo@12345" },
        "UpdateSpeakerProfileRequest" => new { birthYear = 2000, province = "Hà Nội", region = "North", occupation = "Student", englishLevel = 6.5 },
        "CreateUserRequest" => new { fullName = Name, email = Email, role = "Speaker" },
        "UpdateUserRequest" => new { fullName = Name, phone = "0900000000" },
        "SetDomainsRequest" => new { domains = new[] { Domain } },
        "ChangeRoleRequest" => new { role = "Reviewer" },
        "PublishConsentDocumentRequest" => new { version = "2", title = "Đồng ý thu âm", body = "Nội dung thử nghiệm." },
        "UpdateConfigRequest" => new { value = "100" },
        "DomainNameRequest" => new { name = "Giáo dục" },

        "CreateFreeBatchRequest" => new { name = "Câu mẫu", scriptIds = new[] { Script }, domain = Domain },
        "MergeFreeBatchesRequest" => new { batchIds = new[] { 101, 102 }, name = "Lô gộp", domain = Domain },
        "FillWaveScriptsRequest" => new { freeBatchIds = new[] { 101 } },
        "MergeWavesRequest" => new { waveName = Wave, domain = Domain, waveIds = new[] { 101, 102 }, batchIds = Array.Empty<int>() },
        "CreateWaveRequest" or "UpdateWaveRequest" => new { waveName = Wave, domain = Domain },
        "CreateWaveFromDomainPoolRequest" => new { waveName = Wave, domain = Domain, count = 10 },
        "AssignWaveRequest" => new { assignedToUserId = 101 },
        "CreateRecordingTaskRequest" => new { targetQty = 10, startDate = Start, deadline = End },
        "CreateTaskRequest" => TaskBody("Contribution"),
        "UpdateTaskRequest" => new { targetQty = 20, deadline = End },
        "CreateContributionReviewTasksRequest" => new { contribution = TaskBody("Contribution"), review = TaskBody("Review") },
        "CreateRecordingReviewTasksRequest" => new { recording = TaskBody("Recording"), review = TaskBody("Review") },
        "AssignTaskRequest" => new { userIds = new[] { 101 } },
        "SetTaskAssignmentsRequest" => new { assignments = new[] { new { userId = 101, targetQty = 10 } } },
        "AddTaskItemsRequest" => new { ids = new[] { Script } },
        "AssignTextBatchRequest" => new { userId = 101, count = 10 },
        "SetTaskVideosRequest" => new { videos = new[] { new { sourceVideoId = 101, reviewerUserId = 102 } } },
        "AttachTaskRequest" => new { waveId = 101 },
        "CloseShortRequest" => new { expectedStage = "Reserve", version = 4, requestId = "close-101", reason = "Hết thời gian ghi bổ sung" },
        "SplitChildrenRequest" => new { version = 4, requestId = "split-101", splits = new[] {
            new { kind = "Reserve", taskScriptIds = new[] { 81 }, fromUserId = 101,
                assignment = new { userId = 102, targetQty = 1 }, deadline = End } } },
        "ChangeReviewersRequest" => new { expectedStage = "Retake", version = 4, requestId = "rv-101-4",
            scope = "selected", taskIds = new[] { 64 },
            reviewers = new object[] { new { userId = 102, targetQty = 80 }, new { userId = 103, targetQty = 70 }, new { userId = 104 } } },
        "AdvanceRequest" => new { expectedStage="Review", version=2, requestId="advance-101-2" },
        "ReserveRequest" => new { scriptIds=new[]{Script},requestId="reserve-101-1" },
        "ChildRequest" => new { kind="Reserve", taskScriptIds=new[]{81,82},fromUserId=101,
            assignments=new[]{new {userId=102,targetQty=2}},deadline=End,requestId="reserve-child-101" },
        "ContributionSchedule" => new {writeUntil="2030-05-20T16:59:00Z",reviewUntil=End},
        "RecordingSchedule" => new
        {
            recordingUntil = "2030-05-10T16:59:00Z", reviewUntil = "2030-05-15T16:59:00Z",
            retakeUntil = "2030-05-20T16:59:00Z", finalReviewUntil = "2030-05-25T16:59:00Z", reserveUntil=End
        },

        "CreateScriptRequest" => new { csRaw = Raw, viRaw = "Em nên quét tài liệu này", domain = Domain },
        "AutoLabelRequest" => new { csRaw = Raw, viRaw = "Em nên quét tài liệu này" },
        "UpdateScriptContentRequest" or "SaveProposalDraftRequest" => new { csContent = Cs, viContent = Vi },
        "ReviewScriptRequest" => new { action = "Accepted" },
        "MergeImportBatchesRequest" => new { batchIds = new[] { 101, 102 }, batchName = "Câu giáo dục" },
        "CreateProposalRequest" => new { kind = "Edit", proposedCsContent = Cs, proposedViContent = Vi },
        "ResolveProposalRequest" => new { decision = "Accepted", reviewTaskId = 101 },
        "ContributeOrReportRequest" => new { type = "contribution", csContent = Cs, viContent = Vi, domain = Domain },
        "DiscardPairRequest" or "RejectAudioRequest" => new { rejectionReasonCodes = new[] { "background_noise" }, comment = "Có tiếng ồn" },
        "SubmitReviewRequest" => new
        {
            decision = "Approved", expectedRound = 1, checklistVersion = ReviewChecklist.CurrentVersion,
            checklistResults = ReviewChecklist.Items.ToDictionary(item => item.Id, _ => true)
        },
        "SubmitSourceVideoRequest" => new { youtubeUrl = "https://www.youtube.com/watch?v=abcdefghijk" },
        "AssignSourceVideoReviewerRequest" => new { reviewerId = 101, stage = "Transcript" },
        "SourceVideoLabelEvaluationRequest" => new { examples = new[] { new { text = Raw, goldTaggedText = Cs, secondReviewerTaggedText = Cs } } },
        "SaveSourceSegmentsRequest" => new { segments = new[] { new { startSec = 0, endSec = 3, text = Raw } } },
        "SaveSourceSegmentLabelsRequest" => new { segments = new[] { new { position = 1, taggedText = Cs, language = "vi" } } },
        "SaveCombinedSourceVideoReviewRequest" => new { segments = new[] { new { startSec = 0, endSec = 3, text = Raw, taggedText = Cs } } },
        "SetSourceSegmentProgressRequest" => new { stage = "Transcript", completed = true },
        "ApproveCombinedSourceVideoReviewRequest" => new
        {
            checklistVersion = SourceVideoQualityChecklist.CurrentVersion,
            checklistResults = SourceVideoQualityChecklist.Items.ToDictionary(item => item.Id, _ => true)
        },
        "CreateDatasetRequest" => new { datasetName = "Giáo dục", version = "1.0", recordingIds = new[] { Recording } },
        "ReleaseDatasetRequest" => new { fileFormat = "Json" },
        "ExportJobRequest" => new { kind = "report" },
        "ExportSpeakerDataRequest" => new { speakerIds = new[] { 101 } },
        "LlmEntry" => Model,
        "LlmSave" => new { version = 1, items = new[] { Model } },
        "KeyUpdate" => new { version = 1, apiKey = "REPLACE_ME" },
        _ => null
    };
}
