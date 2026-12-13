import { useCallback, useState } from "react";
import {
  CheckCircle2,
  XCircle,
  Filter,
  AlertTriangle,
  FolderKanban,
  X,
  ArrowLeft,
  ClipboardCheck,
  Info,
  Languages,
  Pause,
  Type,
  VolumeX,
} from "lucide-react";
import { useSearchParams, useNavigate } from "react-router-dom";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import WaveformInline from "../../../../components/AudioPlayer/WaveformInline";
import CodeSwitchText from "../../../../components/CodeSwitchText/CodeSwitchText";
import Loading from "../../../../components/Loading/Loading";
import ErrorState from "../../../../components/ErrorState/ErrorState";
import EmptyState from "../../../../components/EmptyState/EmptyState";
import Pagination from "../../../../components/Pagination/Pagination";
import GuidePopover from "../../../../components/Guide/GuidePopover";
import GuideTour from "../../../../components/Guide/GuideTour";
import {
  SPEAKER_ACCENT_ACTIVE_ICON as ACCENT, // xanh lá thương hiệu
  AUDIO_PRIMARY,
} from "../../../../constants/theme";
import {
  getReviewerProgressApi,
  getReviewTaskRecordingsApi,
  getReviewRecordingApi,
  getReviewerChecklistApi,
  getRejectionReasonsApi,
  submitReviewApi,
} from "../../../../services/reviewerApi";
import {
  GET_REVIEWER_PROGRESS_API,
  GET_REVIEW_TASK_RECORDINGS_API,
  GET_REVIEW_RECORDING_API,
  GET_REVIEW_CHECKLIST_API,
  GET_REJECTION_REASONS_API,
  SUBMIT_REVIEW_API,
} from "../../../../utils/queryKey";

// API duyệt mù chỉ trả speakerId, không có tên người đọc
const speakerLabel = (speakerId) => `Người đọc #${speakerId}`;

// Hướng dẫn trên trang: lưu ý trong bảng nổi "Cách duyệt" + các bước tô sáng phần thật (lần đầu vào trang tự chạy)
const GUIDE_SEEN_KEY = "csl_reviewer_recording_tour_seen";
const GUIDE_TIPS = [
  { Icon: Type, text: "Sai, thiếu hoặc dư từ so với câu chữ, kể cả đọc thành tiếng nhãn [vi], [en]." },
  { Icon: Languages, text: "Phát âm tiếng Anh sai. Từ viết tắt đọc theo cách phổ biến là được." },
  { Icon: VolumeX, text: "Nói nhỏ, có tiếng ồn, rè hoặc có từ nghe không rõ." },
  { Icon: Pause, text: "Đọc vấp, ngắt quãng hoặc thêm từ đệm." },
  { Icon: Info, text: "Một bản có lỗi là từ chối cả cặp.", color: "#B7791F" },
];
const GUIDE_STEPS = [
  { target: "review-pair", title: "Nghe cả hai bản", text: "Phát bản VI-EN rồi bản VI. Dò từng từ người đọc nói với câu chữ trên màn hình." },
  { target: "review-actions", title: "Duyệt hoặc từ chối", text: "Cả hai bản đều đạt thì bấm “Duyệt”. Chỉ cần một lỗi là bấm “Từ chối”. Các lỗi phải từ chối xem ở nút “Cách duyệt”." },
];

// Lý do từ chối: giải thích ngắn + gợi ý ô mô tả + tiêu chí checklist tự đánh "không đạt" (popup không hỏi tiêu chí).
// Lý do mới từ backend chưa có ở đây vẫn hiện đúng mô tả backend trả về, tiêu chí lấy mục đầu checklist.
const REASON_EXTRA = {
  content_mismatch: { hint: "Thiếu, dư hoặc đổi từ; đọc thành tiếng nhãn [vi], [en].", example: "Ví dụ: Thiếu từ “trước” ở bản VI-EN", criterion: "transcript_match" },
  mispronunciation: { hint: "Từ tiếng Anh đọc chưa chuẩn.", example: "Ví dụ: “deadline” bị nuốt âm cuối", criterion: "pronunciation" },
  background_noise: { hint: "Quạt, xe, chuông điện thoại lẫn vào bản ghi.", example: "Ví dụ: Tiếng xe máy ở giây thứ 2", criterion: "background_noise" },
  other: { hint: "Nói nhỏ, rè, vấp, ngắt quãng… Ghi rõ ở ô mô tả.", example: "Ghi rõ lỗi gì, ví dụ: Đọc vấp ở giữa câu", criterion: "audio_qc", needsComment: true },
};
// "Đọc thiếu / Sai văn bản — phần đọc ..." -> tên lý do + phần giải thích
const splitReason = (description = "") => {
  const [title, ...rest] = description.split(" — ");
  return { title, detail: rest.join(" — ") };
};

// Vì sao một bản không duyệt được (blocker của API)
const BLOCKER_TEXT = {
  OwnRecording: "Bản ghi do chính bạn thu",
  AlreadyReviewedByMe: "Bạn đã duyệt bản này",
  NotPendingReview: "Bản ghi không còn chờ duyệt",
  RoundsFull: "Đã đủ lượt duyệt",
};

/** Nhãn pill (VI-EN / VI) - VI-EN dùng màu phần tiếng Anh (AUDIO_PRIMARY), VI xám trung tính. */
function InlineLabel({ variant, className = "h-4" }) {
  return (
    <span
      className={`text-tag font-emphasis w-9 text-center shrink-0 rounded inline-flex items-center justify-center ${className}`}
      style={variant === 'cs'
        ? { background: `${AUDIO_PRIMARY}1A`, color: AUDIO_PRIMARY, letterSpacing: '0.02em' }
        : { background: '#F0EEE6', color: '#6E7078', letterSpacing: '0.02em' }}
    >
      {variant === 'cs' ? 'VI-EN' : 'VI'}
    </span>
  );
}

/**
 * Câu thường (dòng to, tô màu phần tiếng Anh) + câu gắn nhãn đúng nguyên chuỗi API trả về
 * để Reviewer kiểm tra cả câu lẫn nhãn - Speaker khi thu âm thường không để ý câu có đúng không.
 * Câu gắn nhãn: font chữ đều, nhỏ + nhạt hơn câu chính, dưới đường kẻ đứt; thẳng lề trái với câu thường.
 */
function SentenceLines({ plain, tagged }) {
  return (
    <>
      <p className="text-title font-regular text-[#16171C] break-words mt-2.5">
        {tagged ? <CodeSwitchText transcript={tagged} accent={AUDIO_PRIMARY} /> : plain}
      </p>
      {tagged && (
        <code className="block mt-3 pt-3 border-t border-dashed border-[#E5E2D8] font-mono text-[14px] leading-6 text-[#4A4C53] break-words">
          {tagged}
        </code>
      )}
    </>
  );
}

/** Khối một bản (VI-EN hoặc VI): câu + nhãn + nghe gọn trong 1 khung viền xám để không nghe nhầm bản. */
function VariantBlock({ children }) {
  return (
    <div className="rounded-xl px-4 py-3.5 bg-white border border-[#E5E2D8]">
      {children}
    </div>
  );
}

const variantOf = (rec) => (rec.sentenceVariant === "CodeSwitching" ? "cs" : "vi");

// Số bản ghi mỗi trang của danh sách bên trái (API phân trang theo page / pageSize)
const PAGE_SIZE = 10;

export default function ReviewRecording() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();

  const [filterSpeaker, setFilterSpeaker] = useState("all");
  const [page, setPage] = useState(1);
  // Cặp câu đang chọn (theo scriptId): sau khi duyệt 1 bản, API trả bản còn lại của cặp ở cùng dòng
  const [selectedId, setSelectedId] = useState(null);
  // Kết quả mình đã nộp trong phiên (API duyệt mù không trả lại quyết định) - để tô icon trên danh sách
  const [sessionDecisions, setSessionDecisions] = useState({});

  const [showRejectModal, setShowRejectModal] = useState(false);
  const [rejectReason, setRejectReason] = useState("");
  const [rejectComment, setRejectComment] = useState("");
  // Hướng dẫn từng bước: lần đầu vào trang tự chạy (khi đã có cặp câu duyệt được), sau đó mở lại từ bảng "Cách duyệt"
  const [showTour, setShowTour] = useState(() => !localStorage.getItem(GUIDE_SEEN_KEY));
  const closeTour = useCallback(() => {
    localStorage.setItem(GUIDE_SEEN_KEY, "1");
    setShowTour(false);
  }, []);

  // Call API lấy nhiệm vụ duyệt đang giao - chọn theo ?taskId= trên URL, mặc định nhiệm vụ đầu tiên
  const {
    data: progress,
    isLoading: isLoadingProgress,
    isError: isProgressError,
    error: progressError,
    refetch: refetchProgress,
  } = useQuery({
    queryKey: [GET_REVIEWER_PROGRESS_API],
    queryFn: getReviewerProgressApi,
  });
  // Chỉ nhiệm vụ duyệt ghi âm (bỏ nhiệm vụ duyệt câu đóng góp và duyệt hội thoại - đã có trang riêng)
  const tasks = (progress?.activeTasks ?? []).filter((t) => t.taskType !== "Contribution" && t.taskType !== "Video");
  const selectedTask = tasks.find((t) => String(t.taskId) === searchParams.get("taskId")) ?? tasks[0];
  const taskId = selectedTask?.taskId;

  // Call API lấy 1 trang bản ghi của nhiệm vụ đang chọn (giữ trang cũ trên màn hình trong lúc tải trang mới)
  const {
    data: recordingPage,
    isLoading: isLoadingRecordings,
    isError: isRecordingsError,
    error: recordingsError,
    refetch: refetchRecordings,
  } = useQuery({
    queryKey: [GET_REVIEW_TASK_RECORDINGS_API, taskId, page],
    // groupBy=Pair: mỗi cặp câu 1 dòng, phân trang theo cặp
    // onlyReviewable: chỉ còn cặp mình duyệt được - cặp đã duyệt xem ở Lịch sử duyệt ghi âm
    queryFn: () => getReviewTaskRecordingsApi({ taskId, page, pageSize: PAGE_SIZE, groupBy: "Pair", onlyReviewable: true }),
    enabled: Boolean(taskId),
    placeholderData: keepPreviousData,
  });
  const recordings = recordingPage?.items ?? [];
  const totalPages = Math.max(1, recordingPage?.totalPages ?? 1);
  // Duyệt xong các cặp ở trang cuối thì trang đó hết bản -> lùi về trang cuối còn bản
  // (đặt lại state ngay lúc render, có điều kiện nên không lặp vô hạn)
  if (recordingPage && page > totalPages) setPage(totalPages);

  // API danh sách không lọc theo người đọc -> bộ lọc chỉ áp trên trang đang xem
  const speakerIds = [...new Set(recordings.map((r) => r.speakerId))];
  const list = recordings.filter((r) => filterSpeaker === "all" || String(r.speakerId) === filterSpeaker);
  // Số lượt đã duyệt của CẢ CẶP: API đếm riêng từng bản (VI-EN / VI) -> lấy bản đã được duyệt nhiều nhất,
  // để duyệt 1 bản xong dòng hiện ngay 1/3 thay vì 0/3 của bản còn lại
  const pairReviews = (r) => Math.max(r.reviewsDone ?? 0, r.sibling?.reviewsDone ?? 0);
  // Cặp còn bản duyệt được (bản của dòng hoặc bản còn lại)
  const pairReviewable = (r) => r.canReview || Boolean(r.sibling?.canReview);
  // Bản đang xem: cặp đã chọn (nếu còn trong danh sách), không thì cặp còn duyệt được đầu tiên
  const current = list.find((r) => r.scriptId === selectedId) ?? list.find(pairReviewable) ?? list[0] ?? null;

  // Call API mở bản đang xem: link nghe + round + cặp câu đầy đủ (pair) - chỉ khi bản đó còn duyệt được
  const {
    data: detail,
    isLoading: isLoadingDetail,
    isError: isDetailError,
    error: detailError,
  } = useQuery({
    queryKey: [GET_REVIEW_RECORDING_API, current?.recordingId],
    queryFn: () => getReviewRecordingApi(current.recordingId),
    enabled: Boolean(current?.canReview),
    staleTime: 10 * 60 * 1000, // link nghe hết hạn sau 15 phút
  });

  // Duyệt cả cặp 1 lần bấm: bản còn lại (sibling) mình còn duyệt được thì mở luôn để lấy round (expectedRound)
  const siblingTarget = current?.sibling?.canReview ? current.sibling : null;
  // Call API mở bản còn lại của cặp
  const { data: siblingDetail, isLoading: isLoadingSibling } = useQuery({
    queryKey: [GET_REVIEW_RECORDING_API, siblingTarget?.recordingId],
    queryFn: () => getReviewRecordingApi(siblingTarget.recordingId),
    enabled: Boolean(siblingTarget),
    staleTime: 10 * 60 * 1000,
  });
  // Các bản của cặp sẽ nộp khi bấm Duyệt / Từ chối (API duyệt từng bản -> mỗi bản 1 lần gọi)
  const pairTargets = [
    current?.canReview && detail ? { recordingId: detail.recordingId, round: detail.round } : null,
    siblingTarget && siblingDetail ? { recordingId: siblingDetail.recordingId, round: siblingDetail.round } : null,
  ].filter(Boolean);
  const pairReady = pairTargets.length > 0 && (!current?.canReview || Boolean(detail)) && (!siblingTarget || Boolean(siblingDetail));

  // Call API lấy lý do từ chối - chỉ khi mở popup; hiện đúng mô tả backend trả về
  const {
    data: reasons = [],
    isLoading: isLoadingReasons,
    isError: isReasonsError,
    error: reasonsError,
    refetch: refetchReasons,
  } = useQuery({
    queryKey: [GET_REJECTION_REASONS_API],
    queryFn: getRejectionReasonsApi,
    enabled: showRejectModal,
    staleTime: Infinity,
  });
  const reasonExtra = REASON_EXTRA[rejectReason];
  const commentRequired = Boolean(reasonExtra?.needsComment);

  // Mutation duyệt CẢ CẶP: gọi POST /api/recordings/{id}/reviews lần lượt cho từng bản của cặp
  const { mutate: submitPair, isPending: isSubmitting } = useMutation({
    mutationKey: [SUBMIT_REVIEW_API],
    mutationFn: async (items) => {
      const results = [];
      for (const item of items) {
        try {
          results.push(await submitReviewApi(item));
        } catch (error) {
          // Bản trước vừa chốt Từ chối thì backend từ chối luôn cả cặp -> bản sau không còn chờ duyệt (409).
          // Coi như cặp đã xong, không báo lỗi.
          const code = error.cause?.response?.data?.code;
          if (results.length > 0 && (code === "recording_not_reviewable" || code === "no_more_rounds")) continue;
          throw error;
        }
      }
      return results;
    },
    onSuccess: async (results, items) => {
      setSessionDecisions((prev) => ({ ...prev, ...Object.fromEntries(items.map((it) => [it.recordingId, it.decision])) }));
      const last = results[results.length - 1];
      toast.success(items[0].decision === "Approved" ? "Đã duyệt cặp câu" : "Đã từ chối cặp câu", {
        description: last?.isFinal ? "Bản ghi đã đủ lượt duyệt và được chốt." : `Lượt ${Math.max(...results.map((r) => r.reviewsSoFar))}/${last?.roundsRequired ?? 3}.`,
      });
      // Chờ danh sách và tiến độ tải lại (số lượt mới) rồi mới chuyển cặp
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: [GET_REVIEW_TASK_RECORDINGS_API] }),
        queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROGRESS_API] }),
      ]);
      // Xong cặp -> sang cặp kế tiếp còn duyệt được
      const idx = list.findIndex((r) => r.scriptId === current?.scriptId);
      const next = [...list.slice(idx + 1), ...list.slice(0, idx)].find((r) => pairReviewable(r) && r.scriptId !== current?.scriptId);
      setSelectedId(next?.scriptId ?? null);
    },
    // 409 round_changed / already_reviewed...: người khác vừa duyệt -> tải lại danh sách để lấy lượt mới
    onError: (error) => {
      toast.error(error.message);
      if (error.cause?.response?.data?.code === "review_checklist_changed") {
        queryClient.invalidateQueries({ queryKey: [GET_REVIEW_CHECKLIST_API] });
      }
      queryClient.invalidateQueries({ queryKey: [GET_REVIEW_TASK_RECORDINGS_API] });
      queryClient.invalidateQueries({ queryKey: [GET_REVIEW_RECORDING_API] });
    },
  });

  // Backend bắt buộc gửi kèm checklist (phiên bản + kết quả từng tiêu chí). Không hiện checklist trên màn hình:
  // Duyệt = mọi tiêu chí đạt; Từ chối = tiêu chí người duyệt chọn trong popup là không đạt, còn lại đạt.
  const { data: checklist } = useQuery({
    queryKey: [GET_REVIEW_CHECKLIST_API],
    queryFn: getReviewerChecklistApi,
    staleTime: 5 * 60 * 1000,
  });
  // Tiêu chí "không đạt" suy từ lý do đã chọn - backend bắt buộc phiếu từ chối có ít nhất 1 tiêu chí trượt
  const checklistIds = (checklist?.items ?? []).map((item) => item.id);
  const failedItem = rejectReason
    ? (checklistIds.includes(reasonExtra?.criterion) ? reasonExtra.criterion : checklistIds[0] ?? "")
    : "";
  const checklistPayload = (failedId) =>
    checklist
      ? {
          checklistVersion: checklist.version,
          checklistResults: Object.fromEntries(checklist.items.map((item) => [item.id, item.id !== failedId])),
        }
      : {};

  // Duyệt: mọi bản của cặp đều đạt
  const handleApprove = () => {
    if (!pairReady || !checklist || isSubmitting) return;
    submitPair(
      pairTargets.map((t) => ({ recordingId: t.recordingId, decision: "Approved", expectedRound: t.round, taskId, ...checklistPayload(null) })),
    );
  };

  // Từ chối: mọi bản của cặp cùng lý do
  const handleRejectSubmit = (e) => {
    e.preventDefault();
    if (!pairReady || !rejectReason || !failedItem || !checklist || isSubmitting) return;
    if (commentRequired && !rejectComment.trim()) return;
    submitPair(
      pairTargets.map((t) => ({
        recordingId: t.recordingId,
        decision: "Rejected",
        expectedRound: t.round,
        taskId,
        rejectionReasonCodes: [rejectReason],
        comment: rejectComment.trim() || null,
        ...checklistPayload(failedItem),
      })),
      {
        onSuccess: () => {
          setShowRejectModal(false);
          setRejectReason("");
          setRejectComment("");
        },
      },
    );
  };

  const changeTask = (value) => {
    setSearchParams({ taskId: value });
    setFilterSpeaker("all");
    setSelectedId(null);
    setPage(1);
  };

  const changePage = (value) => {
    setPage(value);
    setSelectedId(null);
  };

  if (isLoadingProgress) return <Loading />;
  if (isProgressError) return <ErrorState message={progressError.message} onRetry={refetchProgress} />;
  // Chưa có nhiệm vụ duyệt ghi âm: vẫn giữ khung trang, chỉ báo trống trong từng ô
  const noTask = !selectedTask;

  const currentDecision = current ? sessionDecisions[current.recordingId] : null;
  const canReviewCurrent = Boolean(current?.canReview && !currentDecision);

  return (
    <div className="h-full min-h-0 flex flex-col gap-2.5 text-left font-sans">
      {/* ================= NHIỆM VỤ + BỘ LỌC (1 hàng) ================= */}
      <div className="shrink-0 bg-white rounded-2xl border border-[#E5E2D8] px-3.5 py-2.5 flex flex-wrap items-center gap-x-4 gap-y-2">
        <div className="flex items-center gap-2 min-w-0">
          <div className="w-6 h-6 rounded-lg flex items-center justify-center shrink-0" style={{ background: `${ACCENT}1A` }}>
            <ClipboardCheck className="w-3.5 h-3.5" style={{ color: ACCENT }} />
          </div>
          <FolderKanban className="w-3.5 h-3.5 text-[#9A9CA3] shrink-0" />
          <select
            value={selectedTask?.taskId ?? ""}
            onChange={(e) => changeTask(e.target.value)}
            disabled={noTask}
            aria-label="Chọn nhiệm vụ"
            className="disabled:text-[#9A9CA3] disabled:cursor-not-allowed type-label border border-[#E5E2D8] rounded-lg px-2 py-1 bg-white text-[#16171C] outline-none focus:border-[#16A34A]"
          >
            {noTask && <option value="">Chưa có nhiệm vụ duyệt ghi âm</option>}
            {tasks.map((t) => <option key={t.taskId} value={t.taskId}>{t.description || `Nhiệm vụ #${t.taskId}`}</option>)}
          </select>
          <Filter className="w-3.5 h-3.5 text-[#9A9CA3] shrink-0" />
          <select
            value={filterSpeaker}
            onChange={(e) => { setFilterSpeaker(e.target.value); setSelectedId(null); }}
            disabled={noTask}
            aria-label="Lọc người đọc"
            className="disabled:text-[#9A9CA3] disabled:cursor-not-allowed type-label border border-[#E5E2D8] rounded-lg px-2 py-1 bg-white text-[#16171C] outline-none focus:border-[#16A34A]"
          >
            <option value="all">Tất cả người đọc</option>
            {speakerIds.map((id) => <option key={id} value={id}>{speakerLabel(id)}</option>)}
          </select>
        </div>
        <div className="ml-auto">
          <GuidePopover
            label="Cách duyệt"
            title="Từ chối khi"
            items={GUIDE_TIPS}
            accent={ACCENT}
            onTour={() => setShowTour(true)}
            guideTo="/reviewer/guide"
            tourId="help"
            buttonClassName="h-7 px-2.5 rounded-lg type-label flex items-center gap-1.5 whitespace-nowrap border transition-colors cursor-pointer"
            buttonStyle={(open) => (open ? { color: ACCENT, background: `${ACCENT}1A`, borderColor: `${ACCENT}66` } : { color: ACCENT, borderColor: "#E5E2D8" })}
          />
        </div>
        <button
          onClick={() => navigate("/reviewer/task")}
          className="type-label flex items-center gap-1.5 hover:underline shrink-0 whitespace-nowrap cursor-pointer"
          style={{ color: ACCENT }}
        >
          <ArrowLeft className="w-3.5 h-3.5" />
          Về danh sách nhiệm vụ
        </button>
      </div>

      <div className="flex-1 min-h-0 grid grid-cols-1 lg:grid-cols-[minmax(280px,0.34fr)_minmax(0,0.66fr)] gap-2.5">
        {/* ================= CỘT TRÁI: TIẾN ĐỘ + DANH SÁCH BẢN GHI ================= */}
        <aside className="bg-white rounded-2xl border border-[#E5E2D8] flex flex-col min-h-0 overflow-hidden">
          <div className="px-3.5 pt-3 pb-3 border-b border-[#F0EEE6]">
            <div className="flex items-baseline justify-between">
              <p className="type-label text-[#6E7078]">Tiến độ</p>
              <p className="type-meta text-[#9A9CA3]">
                <span className="font-emphasis text-[#16171C]">{selectedTask?.done ?? 0}</span>/{selectedTask?.targetQty ?? 0} đã xử lý
              </p>
            </div>
            <div className="mt-2 h-1.5 bg-[#F0EEE6] rounded-full overflow-hidden">
              <div className="h-full rounded-full transition-all duration-300" style={{ width: `${selectedTask?.percent ?? 0}%`, background: ACCENT }} />
            </div>
          </div>

          {/* Vùng danh sách chiếm phần còn lại, thanh phân trang luôn nằm cố định ở đáy khung */}
          <div className="flex-1 min-h-0 flex flex-col">
          {noTask ? (
            <EmptyState title="Chưa có nhiệm vụ duyệt ghi âm" description="Khi được giao nhiệm vụ duyệt ghi âm, bản ghi cần duyệt sẽ hiện ở đây." className="py-10" />
          ) : isLoadingRecordings ? (
            <Loading className="py-10" />
          ) : isRecordingsError ? (
            <ErrorState message={recordingsError.message} onRetry={refetchRecordings} className="py-10" />
          ) : list.length === 0 ? (
            <EmptyState title="Không còn bản ghi cần duyệt" description="Bạn đã duyệt hết các bản ghi của nhiệm vụ này. Xem lại ở Lịch sử duyệt ghi âm." className="py-10" />
          ) : (
            // Luôn chia đúng PAGE_SIZE ô cao bằng nhau lấp đầy khung -> 10 bản ghi vừa 1 màn hình; màn quá thấp (ô < 44px) mới cuộn thay vì cắt chữ
            <ul className="flex-1 min-h-0 grid grid-cols-[minmax(0,1fr)] gap-0.5 p-1.5 [@media(max-height:820px)]:p-1 overflow-y-auto overflow-x-hidden" style={{ gridTemplateRows: `repeat(${PAGE_SIZE}, minmax(44px, 1fr))` }} aria-label="Danh sách bản ghi">
              {[...list, ...Array(Math.max(0, PAGE_SIZE - list.length)).fill(null)].map((rec, i) => {
                if (!rec) return <li key={`empty-${i}`} aria-hidden="true" />;
                // Cặp không còn bản nào mình duyệt được -> làm mờ
                const done = !pairReviewable(rec) || (Boolean(sessionDecisions[rec.recordingId]) && !rec.sibling?.canReview);
                const active = current?.scriptId === rec.scriptId;
                // Cặp câu theo thứ tự VI-EN rồi VI: bản của dòng này (rec) + bản còn lại (sibling) API trả kèm
                const lines = [rec, rec.sibling].filter(Boolean).sort((x, y) => (variantOf(x) === "cs" ? -1 : 1) - (variantOf(y) === "cs" ? -1 : 1));
                return (
                  <li key={rec.scriptId} className="min-h-0 min-w-0">
                    <button
                      type="button"
                      onClick={() => setSelectedId(rec.scriptId)}
                      className={`w-full h-full text-left px-2.5 rounded-lg border transition-colors cursor-pointer outline-none focus-visible:ring-2 focus-visible:ring-[#16A34A]/30 flex flex-col justify-center overflow-hidden ${active ? "bg-[#EDF7F0] border-[#BFE3CB]" : "border-transparent hover:bg-[#F7F5EF]"} ${done && !active ? "opacity-55" : ""}`}
                    >
                      <span className="flex items-center gap-2">
                        <span className={`text-meta font-label leading-4 [@media(max-height:820px)]:leading-[14px] text-[#16171C] truncate flex-1`}>{speakerLabel(rec.speakerId)}</span>
                        <span className="type-caption leading-4 text-[#9A9CA3] tabular-nums shrink-0">{pairReviews(rec)}/{rec.roundsRequired}</span>
                      </span>
                      {/* Luôn giữ chỗ 2 dòng câu để mọi ô giống nhau */}
                      {[0, 1].map((idx) => {
                        const v = lines[idx];
                        if (!v) return <span key={idx} className="h-4 [@media(max-height:820px)]:h-3.5" aria-hidden="true" />;
                        return (
                          <span key={idx} className="flex items-center gap-2 min-w-0">
                            <InlineLabel variant={variantOf(v)} className="h-4 [@media(max-height:820px)]:h-3.5" />
                            <span className={`min-w-0 text-meta leading-4 [@media(max-height:820px)]:text-caption [@media(max-height:820px)]:leading-[14px] truncate text-[#6E7078]`}>{v.scriptText}</span>
                          </span>
                        );
                      })}
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
          </div>
          <div className="shrink-0 border-t border-[#F0EEE6] px-2 flex justify-center">
            <Pagination currentPage={page} totalPages={totalPages} onPageChange={changePage} accent={ACCENT} variant="soft" showPageSize={false} compact />
          </div>
        </aside>

        {/* ================= GIỮA: 1 BẢN + THANH HÀNH ĐỘNG ================= */}
        {current ? (
          <section className="min-h-0 flex flex-col" aria-label="Bản ghi đang duyệt">
            <div className="flex-1 min-h-0 overflow-auto bg-white rounded-2xl border border-[#E5E2D8] flex flex-col">
              <div className="px-5 py-3 border-b border-[#F0EEE6] flex items-center justify-between gap-3">
                <p className="min-w-0">
                  <span className="type-card-title text-[#16171C]">{speakerLabel(current.speakerId)}</span>
                  <span className="type-meta text-[#9A9CA3] ml-2">Lượt duyệt {pairReviews(current)}/{current.roundsRequired}</span>
                </p>
                {/* Hành động ở góc phải tiêu đề; đã xử lý / không duyệt được thì hiện trạng thái thay cho nút */}
                {currentDecision ? (
                  <span className={`type-label shrink-0 flex items-center gap-1 ${currentDecision === "Approved" ? "text-[#1F5C3F]" : "text-[#C63B3B]"}`}>
                    {currentDecision === "Approved" ? <CheckCircle2 className="w-3.5 h-3.5" /> : <XCircle className="w-3.5 h-3.5" />}
                    {currentDecision === "Approved" ? "Đã duyệt" : "Đã từ chối"}
                  </span>
                ) : !current.canReview ? (
                  <span className="type-label shrink-0 text-[#6E7078]">{BLOCKER_TEXT[current.blocker] ?? "Không duyệt được"}</span>
                ) : (
                  <div data-tour="review-actions" className="shrink-0 flex items-center gap-1.5">
                    <button onClick={() => setShowRejectModal(true)} disabled={!pairReady || isSubmitting || isLoadingSibling} className="h-7 px-2.5 rounded-lg type-label flex items-center gap-1 bg-white border border-[#E5E2D8] text-[#C63B3B] hover:bg-[#FDEAEA] hover:border-[#F3C9C9] transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed">
                      <XCircle className="w-3.5 h-3.5" /> Từ chối
                    </button>
                    <button onClick={handleApprove} disabled={!pairReady || isSubmitting || isLoadingSibling} className="h-7 px-2.5 rounded-lg type-label flex items-center gap-1 bg-[#2F855A] border border-[#2F855A] text-white hover:bg-[#276749] hover:border-[#276749] transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed">
                      <CheckCircle2 className="w-3.5 h-3.5" /> {isSubmitting ? "Đang gửi..." : "Duyệt"}
                    </button>
                  </div>
                )}
              </div>

              <div data-tour="review-pair" className="flex-1 px-5 py-5 flex flex-col gap-3">
                {canReviewCurrent && isLoadingDetail ? (
                  <Loading variant="inline" />
                ) : canReviewCurrent && isDetailError ? (
                  <p className="type-meta text-[#C63B3B]">{detailError.message}</p>
                ) : detail?.pair?.length ? (
                  // Cặp câu đầy đủ từ API (bản cs + bản vi); nút Duyệt/Từ chối áp cho mọi bản mình còn duyệt được (pairTargets)
                  detail.pair.map((v) => {
                    return (
                      <VariantBlock key={v.recordingId ?? v.sentenceVariant}>
                        <span className="flex items-center gap-2">
                          <InlineLabel variant={variantOf(v)} />
                        </span>
                        <SentenceLines plain={v.scriptText} tagged={v.scriptTagged} />
                        <div className="mt-3">
                          {v.audioUrl ? (
                          <WaveformInline
                            key={v.recordingId}
                            large
                            label={variantOf(v) === "cs" ? "VI-EN" : "VI"}
                            src={v.audioUrl}
                            demoSeed={v.recordingId}
                            demoDuration={v.durationSec}
                          />
                        ) : (
                          <p className="type-meta text-[#9A9CA3]">Không có audio</p>
                        )}
                        </div>
                      </VariantBlock>
                    );
                  })
                ) : (
                  // Bản không mở được để duyệt (blocker): chỉ hiện câu từ danh sách, không có link nghe
                  [current, current.sibling].filter(Boolean).map((v) => (
                    <VariantBlock key={v.recordingId ?? v.sentenceVariant}>
                      <InlineLabel variant={variantOf(v)} />
                      <SentenceLines plain={v.scriptText} tagged={v.scriptTagged} />
                      <p className="type-meta text-[#9A9CA3] mt-3">Không có audio</p>
                    </VariantBlock>
                  ))
                )}
              </div>
            </div>
          </section>
        ) : (
          <div className="bg-white rounded-2xl border border-[#E5E2D8] py-14 px-6 text-center flex flex-col items-center justify-center">
            {noTask ? (
              <>
                <p className="type-card-title text-[#16171C]">Bạn chưa được giao nhiệm vụ duyệt ghi âm.</p>
                <p className="type-meta text-[#9A9CA3] mt-1">Task Manager giao nhiệm vụ xong, bản ghi cần duyệt sẽ hiện ở đây.</p>
              </>
            ) : (
              <>
                <p className="type-card-title text-[#16171C]">Tuyệt vời! Bạn đã xử lý hết hàng đợi chờ duyệt.</p>
                <p className="type-meta text-[#9A9CA3] mt-1">Các bản ghi đã thao tác sẽ được ghi nhận tại mục Lịch sử kiểm duyệt.</p>
              </>
            )}
          </div>
        )}
      </div>

      {/* Hướng dẫn từng bước - chỉ chạy khi có cặp câu duyệt được, để tô sáng đúng phần thật */}
      {showTour && canReviewCurrent && <GuideTour steps={GUIDE_STEPS} accent={ACCENT} onClose={closeTour} />}

      {/* ================= MODAL TỪ CHỐI ================= */}
      {showRejectModal && current && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4 lg:pl-64"
          style={{
            background: "rgba(22,23,28,0.55)",
            backdropFilter: "blur(2px)",
            WebkitBackdropFilter: "blur(2px)",
          }}
        >
          <div className="bg-white rounded-[24px] w-full max-w-md overflow-hidden shadow-[0_20px_50px_rgba(16,17,20,0.25)]">
            <div className="h-1.5 w-full bg-[#C63B3B]" />

            <div className="p-6">
              {/* Modal header */}
              <div className="flex justify-between items-center mb-4">
                <div className="flex items-center gap-2.5">
                  <div className="w-9 h-9 rounded-full flex items-center justify-center bg-[#FDEAEA] flex-shrink-0">
                    <AlertTriangle className="w-[18px] h-[18px] text-[#C63B3B]" />
                  </div>

                  <span className="type-section text-[#16171C]">
                    Từ chối cặp câu · {speakerLabel(current.speakerId)}
                  </span>
                </div>

                <button
                  onClick={() => setShowRejectModal(false)}
                  aria-label="Đóng"
                  className="w-6 h-6 rounded-full flex items-center justify-center hover:bg-[#F0EEE6] transition-colors flex-shrink-0 cursor-pointer"
                >
                  <X className="w-[18px] h-[18px] text-[#6E7078]" />
                </button>
              </div>

              <form onSubmit={handleRejectSubmit} className="space-y-4">
                {/* Nhắc luật dễ quên nhất: lỗi ở một bản là từ chối cả cặp */}
                <p className="flex items-start gap-2 rounded-xl px-3 py-2.5 bg-[#FFF6E0] text-meta text-[#8A5A00]">
                  <Info className="w-4 h-4 mt-0.5 shrink-0" />
                  Một bản có lỗi là từ chối cả cặp, kể cả bản còn lại đọc tốt.
                </p>

                {/* Lý do từ chối - lấy từ API, mỗi lý do một thẻ có giải thích ngắn để chọn đúng */}
                <fieldset>
                  <legend className="block text-meta font-label text-[#16171C] mb-1.5">
                    Lý do từ chối
                  </legend>
                  {isLoadingReasons ? (
                    <Loading text="Đang tải lý do..." className="py-4" />
                  ) : isReasonsError ? (
                    <ErrorState message={reasonsError.message} onRetry={refetchReasons} className="py-4" />
                  ) : (
                    <div className="flex flex-col gap-1.5">
                      {reasons.map((r) => {
                        const { title, detail } = splitReason(r.description);
                        const checked = rejectReason === r.reasonCode;
                        return (
                          <label
                            key={r.reasonCode}
                            className={`flex items-start gap-2.5 rounded-xl border px-3 py-2.5 cursor-pointer transition-colors has-[:focus-visible]:ring-4 has-[:focus-visible]:ring-[#C63B3B]/15 ${checked ? "border-[#C63B3B] bg-[#FDEAEA]" : "border-[#E5E2D8] hover:bg-[#F7F5EF]"}`}
                          >
                            <input
                              type="radio"
                              name="reject-reason"
                              required
                              value={r.reasonCode}
                              checked={checked}
                              onChange={() => setRejectReason(r.reasonCode)}
                              className="mt-1 accent-[#C63B3B] shrink-0"
                            />
                            <span className="min-w-0">
                              <span className="block text-meta font-label text-[#16171C]">{title}</span>
                              <span className="block type-caption text-[#6E7078] mt-0.5">{REASON_EXTRA[r.reasonCode]?.hint ?? detail}</span>
                            </span>
                          </label>
                        );
                      })}
                    </div>
                  )}
                </fieldset>

                {/* Mô tả: bắt buộc với "Lỗi khác", gợi ý đổi theo lý do */}
                <div>
                  <label htmlFor="reject-comment" className="block text-meta font-label text-[#16171C] mb-1.5">
                    Mô tả chi tiết <span className="font-regular text-[#9A9CA3]">· {commentRequired ? "bắt buộc" : "tuỳ chọn"}</span>
                  </label>

                  <textarea
                    id="reject-comment"
                    rows={3}
                    required={commentRequired}
                    value={rejectComment}
                    onChange={(e) => setRejectComment(e.target.value)}
                    placeholder={reasonExtra?.example ?? "Ví dụ: Phát âm từ 'deadline' chưa rõ, bị nuốt âm đuôi..."}
                    className="w-full text-meta border border-[#E5E2D8] rounded-xl p-3 outline-none resize-none focus:border-[#C63B3B] focus:ring-4 focus:ring-[#C63B3B]/10 transition-all"
                  />
                </div>

                {/* Buttons */}
                <div className="flex gap-2.5 pt-1">
                  <button
                    type="button"
                    onClick={() => setShowRejectModal(false)}
                    className="flex-1 py-2.5 border border-[#E5E2D8] text-[#55565B] rounded-xl type-button hover:bg-[#F7F5EF] transition-colors cursor-pointer"
                  >
                    Hủy bỏ
                  </button>

                  <button
                    type="submit"
                    disabled={!rejectReason || !failedItem || (commentRequired && !rejectComment.trim()) || isSubmitting}
                    className="flex-1 py-2.5 bg-[#C63B3B] text-white rounded-xl type-button hover:opacity-90 transition-opacity cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
                  >
                    {isSubmitting ? "Đang gửi..." : "Xác nhận từ chối"}
                  </button>
                </div>
              </form>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
