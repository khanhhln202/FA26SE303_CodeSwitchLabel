import { httpClient } from "../utils/setting";

// Tiến độ duyệt của chính mình: GET /api/reviewer/progress
// Trả về { totalReviews, activeTasks: [{ taskId, description, targetQty, done, percent, deadline, hoursRemaining, isOverdue }] }
export const getReviewerProgressApi = async () => {
  try {
    const response = await httpClient.get("/api/reviewer/progress");
    return response.data;
  } catch (error) {
    const message =
      error.response?.data?.title ||
      "Không lấy được nhiệm vụ duyệt!";
    throw new Error(message, { cause: error });
  }
};

// Nhiệm vụ đang giao cho mình (gồm Review, Contribution, Video, Report): GET /api/reviewer/tasks
// Mỗi mục: { taskId, description, targetQty, done, percent, deadline, hoursRemaining, isOverdue,
//   taskType: "Review" | "Contribution" | "Video" | "Report" (câu báo lỗi), stage, recordingTaskId, contributionTaskId }
export const getReviewerTasksApi = async () => {
  try {
    const response = await httpClient.get("/api/reviewer/tasks");
    return response.data ?? [];
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được nhiệm vụ duyệt!";
    throw new Error(message, { cause: error });
  }
};

// Danh sách bản ghi trong một task duyệt: GET /api/reviewer/tasks/{taskId}/recordings?page=&pageSize=&groupBy=
// Trả về { items, page, pageSize, total, totalPages, hasNext }
// Mỗi phần tử: { recordingId, speakerId, scriptId, sentenceVariant, scriptText, durationSec, status, queueStatus,
//   reviewsDone, roundsRequired, myReviewDone, blocker, canReview,
//   sibling: { recordingId, sentenceVariant, scriptText, status, reviewsDone, myReviewDone, blocker, canReview } | null }
// groupBy = "Pair": mỗi cặp câu đúng 1 dòng (phân trang theo cặp), dòng là bản đang cần bạn duyệt, sibling là bản còn lại
// onlyReviewable = true: chỉ trả bản bấm vào duyệt được ngay (chờ duyệt, không phải của mình, mình chưa duyệt, chưa đủ lượt)
//   - cùng bộ lọc với GET .../recordings/next; bỏ trống thì trả cả task
export const getReviewTaskRecordingsApi = async ({ taskId, page = 1, pageSize = 100, groupBy, onlyReviewable }) => {
  try {
    const response = await httpClient.get(`/api/reviewer/tasks/${taskId}/recordings`, {
      params: { page, pageSize, groupBy, onlyReviewable: onlyReviewable || undefined },
    });
    return response.data;
  } catch (error) {
    const message =
      error.response?.data?.title ||
      "Không lấy được danh sách bản ghi của nhiệm vụ!";
    throw new Error(message, { cause: error });
  }
};

// Lấy HẾT bản ghi của một task duyệt (gọi lần lượt từng trang 100 bản tới khi hết)
export const getAllReviewTaskRecordingsApi = async (taskId) => {
  const all = [];
  for (let page = 1; ; page += 1) {
    const result = await getReviewTaskRecordingsApi({ taskId, page, pageSize: 100 });
    all.push(...result.items);
    if (!result.hasNext) return all;
  }
};

// Mở một bản ghi để duyệt: GET /api/reviewer/recordings/{recordingId}
// Trả về { recordingId, speakerId, round, roundsRequired, scriptTagged, scriptText, sentenceVariant, durationSec, audioUrl, audioUrlExpiresAt,
//   pair: [{ recordingId, sentenceVariant, scriptText, scriptTagged, durationSec, audioUrl, audioUrlExpiresAt, status, reviewsDone, myReviewDone }] }
// pair = cặp câu đầy đủ (bản cs + bản vi); bản chưa thu thì audioUrl null
// retakeReasons = [{ code, comment }]: lý do lần trước bị từ chối, chỉ có ở nhiệm vụ duyệt lại ghi âm (null / rỗng = không có)
// `round` phải gửi lại nguyên vẹn (expectedRound) khi nộp kết quả duyệt
export const getReviewRecordingApi = async (recordingId) => {
  try {
    const response = await httpClient.get(`/api/reviewer/recordings/${recordingId}`);
    return response.data;
  } catch (error) {
    const message =
      error.response?.data?.title ||
      "Không mở được bản ghi để duyệt!";
    throw new Error(message, { cause: error });
  }
};

// Checklist đang áp dụng cho lượt duyệt: GET /api/reviewer/review-checklist
export const getReviewerChecklistApi = async () => {
  try {
    const response = await httpClient.get("/api/reviewer/review-checklist");
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được checklist duyệt!";
    throw new Error(message, { cause: error });
  }
};

// Lý do từ chối bản ghi âm: GET /api/rejection-reasons
// Trả về [{ reasonId, reasonCode, category, description, isActive }]
export const getRejectionReasonsApi = async ({ activeOnly = true } = {}) => {
  try {
    const response = await httpClient.get("/api/rejection-reasons", { params: { activeOnly } });
    return response.data;
  } catch (error) {
    const message =
      error.response?.data?.title ||
      "Không lấy được danh sách lý do từ chối!";
    throw new Error(message, { cause: error });
  }
};

// Nộp kết quả duyệt một bản ghi: POST /api/recordings/{recordingId}/reviews
// Đạt:      { decision: "Approved", expectedRound, taskId }
// Từ chối:  { decision: "Rejected", expectedRound, taskId, rejectionReasonCodes: ["background_noise"], comment }
// Trả về { reviewId, round, roundsRequired, reviewsSoFar, recordingStatus, isFinal }
export const submitReviewApi = async ({ recordingId, ...values }) => {
  try {
    const response = await httpClient.post(`/api/recordings/${recordingId}/reviews`, values);
    return response.data;
  } catch (error) {
    const message =
      error.response?.data?.title ||
      "Gửi kết quả duyệt thất bại, vui lòng thử lại!";
    throw new Error(message, { cause: error });
  }
};

// Tổng số bản chính mình đã duyệt đạt / từ chối: GET /api/reviewer/stats/totals
// Trả về { approvedCount, rejectedCount }
export const getReviewerTotalsApi = async () => {
  try {
    const response = await httpClient.get("/api/reviewer/stats/totals");
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được số liệu kiểm duyệt!";
    throw new Error(message, { cause: error });
  }
};

// Lý do từ chối mình dùng nhiều nhất: GET /api/reviewer/stats/reject-reasons
// Trả về [{ label, percentage, count: "9 lần" }] - label là 1 trong 4 nhóm lý do, đã xếp giảm dần
export const getReviewerRejectReasonsApi = async () => {
  try {
    const response = await httpClient.get("/api/reviewer/stats/reject-reasons");
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được lý do từ chối!";
    throw new Error(message, { cause: error });
  }
};

// Các câu mình từ chối nhiều nhất: GET /api/reviewer/stats/top-rejected-sentences?limit= (tối đa 20)
// Trả về [{ scriptId, text (câu Việt-Anh đã bỏ nhãn), viText, englishWords, task, count, breakdown: [{ category, count }], example }]
export const getTopRejectedSentencesApi = async ({ limit = 20 } = {}) => {
  try {
    const response = await httpClient.get("/api/reviewer/stats/top-rejected-sentences", { params: { limit } });
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được câu bị từ chối!";
    throw new Error(message, { cause: error });
  }
};

// Người đọc có bản ghi mình từ chối nhiều nhất: GET /api/reviewer/stats/top-rejected-speakers?limit= (tối đa 20)
// Trả về [{ speakerId, name, count, topReason, breakdown: [{ category, count }], example }]
export const getTopRejectedSpeakersApi = async ({ limit = 20 } = {}) => {
  try {
    const response = await httpClient.get("/api/reviewer/stats/top-rejected-speakers", { params: { limit } });
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được người bị từ chối!";
    throw new Error(message, { cause: error });
  }
};

// Lịch sử duyệt đề xuất câu của chính mình: GET /api/reviewer/history/contributions?Kind=&Category=&Search=&Page=&PageSize=
// Kind: "contribution" (đã chấp nhận) | "edit" (đã sửa) | "report" (đã từ chối) - suy ra từ quyết định của mình
// Trả về { items: [{ scriptId, kind, category, csTranscript, viEquivalent, alignment, speakerId, speakerName,
//   myAction: "Accepted" | "Edited" | "Rejected", reason, comment (khi Từ chối), scriptStatus, reviewedAt }], page, pageSize, total, totalPages, hasNext }
export const getReviewerContributionHistoryApi = async ({ kind, category, search, page = 1, pageSize = 10 } = {}) => {
  try {
    const response = await httpClient.get("/api/reviewer/history/contributions", {
      params: { Kind: kind || undefined, Category: category || undefined, Search: search || undefined, Page: page, PageSize: pageSize },
    });
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được lịch sử duyệt câu!";
    throw new Error(message, { cause: error });
  }
};

// Lịch sử duyệt bản ghi của chính mình: GET /api/reviewer/history/recordings?TaskId=&Status=&Search=&Page=&PageSize=
// Mỗi phần tử là MỘT CẶP bản ghi: { scriptId, speakerId, speakerName, taskTitle, csText, viText (giữ nhãn [vi]/[en]),
//   csRecordingId, viRecordingId, csAudioUrl, viAudioUrl (link tạm 15 phút), durationSec,
//   myDecision: "Approved" | "Rejected", recordingStatus (trạng thái của cặp), reviewedAt,
//   reviews: [{ round, decision, reason }] (chỉ có khi bản đã chốt - duyệt mù) }
// Status lọc theo trạng thái của bản ghi mình đã duyệt; total là số cặp
export const getReviewerRecordingHistoryApi = async ({ taskId, status, search, page = 1, pageSize = 10 } = {}) => {
  try {
    const response = await httpClient.get("/api/reviewer/history/recordings", {
      params: { TaskId: taskId || undefined, Status: status || undefined, Search: search || undefined, Page: page, PageSize: pageSize },
    });
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được lịch sử kiểm duyệt ghi âm!";
    throw new Error(message, { cause: error });
  }
};

// Hàng chờ đề xuất báo lỗi / sửa câu của Speaker: GET /api/reviewer/proposals?ReviewTaskId=&Kind=&Domain=&Keyword=&Page=&PageSize= (cũ nhất trước)
// Mỗi mục: { proposalId, kind: "Report" | "Edit", status, scriptId, domain, proposerId, proposerName, errorReasonCode,
//   errorReasonDescription, comment, createdAt, original: { csContent, csPlain, viContent, viPlain, alignment },
//   proposed (chỉ có với Edit, Report là null), reviewTaskId (nhiệm vụ câu báo lỗi chứa câu này, null = chưa thuộc nhiệm vụ nào) }
// Truyền reviewTaskId = chỉ câu báo lỗi của nhiệm vụ đó mà mình được phân
export const getReviewerProposalsApi = async ({ reviewTaskId, kind, domain, keyword, page = 1, pageSize = 10 } = {}) => {
  try {
    const response = await httpClient.get("/api/reviewer/proposals", {
      params: { ReviewTaskId: reviewTaskId || undefined, Kind: kind || undefined, Domain: domain || undefined, Keyword: keyword || undefined, Page: page, PageSize: pageSize },
    });
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được hàng chờ đề xuất!";
    throw new Error(message, { cause: error });
  }
};

// Chốt một đề xuất: POST /api/reviewer/proposals/{proposalId}/resolve
// Duyệt:   { decision: "Accepted", appliedCsContent, appliedViContent, appliedAlignment } - Report bắt buộc gửi bản chốt
// Từ chối: { decision: "Rejected", comment } - bắt buộc lý do. Đã chốt rồi gọi lại trả 409
export const resolveProposalApi = async ({ proposalId, ...values }) => {
  try {
    const response = await httpClient.post(`/api/reviewer/proposals/${proposalId}/resolve`, values);
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Chốt đề xuất thất bại, vui lòng thử lại!";
    throw new Error(message, { cause: error });
  }
};

// Câu đóng góp đang chờ duyệt (chỉ đọc, không giữ chỗ câu): GET /api/reviewer/contributions?Domain=&OnlyReviewable=&Page=&PageSize=
// Mỗi mục: { scriptId, csContent, viContent, domain, createdAt, contributor: { userId, fullName },
//   blocker: "None" | "AssignedToOtherTask", canReview } - không kèm alignment, xem chi tiết bằng GET /api/scripts/{id}
// Duyệt / từ chối dùng POST /api/scripts/{id}/review
// Không truyền taskId = kho tự do (câu ngoài nhiệm vụ); truyền taskId = chỉ câu của nhiệm vụ đóng góp đó
export const getReviewerContributionsApi = async ({ taskId, domain, onlyReviewable, page = 1, pageSize = 10 } = {}) => {
  try {
    const response = await httpClient.get("/api/reviewer/contributions", {
      params: { TaskId: taskId || undefined, Domain: domain || undefined, OnlyReviewable: onlyReviewable || undefined, Page: page, PageSize: pageSize },
    });
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được danh sách câu đóng góp!";
    throw new Error(message, { cause: error });
  }
};

// ===== Corpus hội thoại từ YouTube (Source Corpus) =====
// Video: { sourceVideoId, youtubeUrl, title, durationSec, status, errorMessage, attempts, audioUrl, audioUrlExpiresAt,
//   transcript, segments: [{ sourceSegmentId, position, startSec, endSec, text, language: "vi" | "en" | null }],
//   submittedBy, createdAt, approvedAt }
// Lỗi giữ video: 409 source_video_not_in_review / source_video_not_claimed (hết giờ giữ hoặc người khác đã nhận)
const sourceCorpusError = (error, fallback) => {
  const message = error.response?.data?.title || fallback;
  return new Error(message, { cause: error });
};

// Video của một nhiệm vụ video: GET /api/tasks/{id}/videos
// Mỗi mục: { sourceVideoId, title, youtubeUrl, status: Queued|InReview|Reviewed|Reassigned|Cancelled,
//   transcriptReviewerUserId, labelsReviewerUserId, durationSec, sentenceCount }
// API thuộc nhóm Tasks - Reviewer chưa chắc được gọi; lỗi thì trang ẩn danh sách video
export const getTaskVideosApi = async (taskId) => {
  try {
    const response = await httpClient.get(`/api/tasks/${taskId}/videos`);
    return response.data ?? [];
  } catch (error) {
    const message = error.response?.data?.title || "Không lấy được danh sách video của nhiệm vụ!";
    throw new Error(message, { cause: error });
  }
};

// Nhận video kế tiếp của nhiệm vụ: GET /api/reviewer/source-videos/next?taskId=&stage=Transcript|Labels&sourceVideoId=
// Đang giữ video ở bước đó thì trả lại đúng video đang giữ (giữ không hết hạn); 204 (trả null) khi hết video
// sourceVideoId: mở/nhận đúng 1 video đã được giao; bỏ trống stage thì hệ thống tự chọn bước (ưu tiên duyệt nhãn)
export const claimNextSourceVideoApi = async ({ taskId, stage, sourceVideoId }) => {
  try {
    const params = { taskId };
    if (stage) params.stage = stage;
    if (sourceVideoId) params.sourceVideoId = sourceVideoId;
    const response = await httpClient.get("/api/reviewer/source-videos/next", { params });
    return response.status === 204 ? null : response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Không nhận được video, vui lòng thử lại!");
  }
};

export const getSourceVideoQualityChecklistApi = async () => {
  try {
    const response = await httpClient.get("/api/reviewer/source-videos/checklist");
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Không lấy được checklist chất lượng video!");
  }
};

export const suggestSourceVideoLabelsApi = async (sourceVideoId) => {
  try {
    const response = await httpClient.post(`/api/reviewer/source-videos/${sourceVideoId}/suggest-labels`);
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Không gợi ý được nhãn cho video!");
  }
};

// Ghi đè toàn bộ câu của video đang giữ: PUT /api/reviewer/source-videos/{id}/segments
// segments: [{ startSec, endSec, text, language }] - thứ tự mảng là thứ tự trong video; câu không gửi sẽ bị xoá
export const saveSourceSegmentsApi = async ({ sourceVideoId, segments }) => {
  try {
    const response = await httpClient.put(`/api/reviewer/source-videos/${sourceVideoId}/segments`, { segments });
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Lưu danh sách câu thất bại!");
  }
};

export const saveCombinedSourceVideoReviewApi = async ({ sourceVideoId, segments, checklistVersion, checklistResults }) => {
  try {
    const response = await httpClient.put(`/api/reviewer/source-videos/${sourceVideoId}/review`, {
      segments, checklistVersion, checklistResults,
    });
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Lưu transcript, nhãn và checklist thất bại!");
  }
};

// Đánh dấu / bỏ dấu 1 câu đã kiểm tra: PATCH /api/reviewer/source-videos/{id}/segments/{segmentId}/progress
// body { stage: "Transcript" | "Labels", completed } - trả lại cả video (segments có transcriptCompleted / labelsCompleted)
export const setSourceSegmentProgressApi = async ({ sourceVideoId, segmentId, stage = "Transcript", completed }) => {
  try {
    const response = await httpClient.patch(
      `/api/reviewer/source-videos/${sourceVideoId}/segments/${segmentId}/progress`, { stage, completed });
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Không lưu được dấu đã duyệt của câu!");
  }
};

// Duyệt xong bước 1 (sửa câu) cho cả video: POST /api/reviewer/source-videos/{id}/approve-transcript
// Video chuyển sang chờ duyệt nhãn (ReadyForLabelReview)
export const approveSourceTranscriptApi = async (sourceVideoId) => {
  try {
    const response = await httpClient.post(`/api/reviewer/source-videos/${sourceVideoId}/approve-transcript`);
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Duyệt video thất bại!");
  }
};

// Lưu nhãn câu ở bước 2: PUT /api/reviewer/source-videos/{id}/labels
// segments: [{ position, language, taggedText, text, startSec, endSec }] - phải gửi đủ mọi câu theo position;
// câu mới cần startSec, endSec, text. Sửa câu nào thì câu đó mất dấu đã duyệt
export const saveSourceLabelsApi = async ({ sourceVideoId, segments }) => {
  try {
    const response = await httpClient.put(`/api/reviewer/source-videos/${sourceVideoId}/labels`, { segments });
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Lưu nhãn thất bại!");
  }
};

// Duyệt video (cắt clip WAV từng câu): POST /api/reviewer/source-videos/{id}/approve
export const approveSourceVideoApi = async (sourceVideoId) => {
  try {
    const response = await httpClient.post(`/api/reviewer/source-videos/${sourceVideoId}/approve`);
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Duyệt video thất bại!");
  }
};

export const approveCombinedSourceVideoApi = async ({ sourceVideoId, checklistVersion, checklistResults }) => {
  try {
    const response = await httpClient.post(`/api/reviewer/source-videos/${sourceVideoId}/approve-combined`, {
      checklistVersion, checklistResults,
    });
    return response.data;
  } catch (error) {
    throw sourceCorpusError(error, "Duyệt video kết hợp thất bại!");
  }
};
