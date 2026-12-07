/**
 * Duyệt video hội thoại theo hai bước hoặc một lượt kết hợp.
 * - Thẻ nhiệm vụ: nhiệm vụ video đang giao (GET /api/reviewer/progress, taskType "Video")
 * - Video của bạn: mọi video của nhiệm vụ (GET /api/tasks/{id}/videos), mỗi video API = 1 dòng
 * - Mở duyệt theo id: GET /api/reviewer/source-videos/next?taskId=&sourceVideoId= (không truyền stage),
 *   theo trạng thái video trả về mở bước 1 (sửa câu) hoặc bước 2 (duyệt nhãn)
 * - Bước 1 Nghe và sửa câu: tự lưu (PUT segments), ✓ từng câu (PATCH progress), duyệt cả video (approve-transcript)
 * - Bước 2 Duyệt nhãn: sửa câu gán nhãn (taggedText) tự lưu bằng PUT labels, ✓ từng câu
 *   (PATCH progress stage=Labels), duyệt cả video (POST approve).
 */
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import {
  ArrowLeft, ArrowRight, Check, CheckCircle2, ChevronsUpDown, Clapperboard, ExternalLink,
  Loader2, Pause, Play, Trash2, AlertCircle, AlertTriangle, X,
} from "lucide-react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSearchParams } from "react-router-dom";
import { toast } from "sonner";
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT } from "../../../../constants/theme";
import {
  getReviewerProgressApi, claimNextSourceVideoApi, saveSourceSegmentsApi,
  setSourceSegmentProgressApi, approveSourceTranscriptApi, getTaskVideosApi,
  approveSourceVideoApi, saveSourceLabelsApi, getSourceVideoQualityChecklistApi,
  saveCombinedSourceVideoReviewApi, approveCombinedSourceVideoApi, suggestSourceVideoLabelsApi,
} from "../../../../services/reviewerApi";
import Loading from "../../../../components/Loading/Loading";
import ErrorState from "../../../../components/ErrorState/ErrorState";
import { CLAIM_SOURCE_VIDEO_API, GET_REVIEWER_PROGRESS_API, GET_TASK_VIDEOS_API } from "../../../../utils/queryKey";

// ===== Thời gian: giây <-> "mm:ss.s" =====
const formatTime = (sec) => {
  if (sec == null || Number.isNaN(Number(sec))) return "";
  const tenths = Math.round(Math.max(0, Number(sec)) * 10);
  const m = Math.floor(tenths / 600);
  const s = ((tenths - m * 600) / 10).toFixed(1).padStart(4, "0");
  return `${String(m).padStart(2, "0")}:${s}`;
};
const parseTime = (text) => {
  const value = String(text ?? "").trim();
  if (!value) return NaN;
  const parts = value.split(":");
  if (parts.length > 2) return NaN;
  const [m, s] = parts.length === 2 ? parts : ["0", parts[0]];
  if (!/^\d+$/.test(m.trim()) || !/^\d+(\.\d+)?$/.test(s.trim())) return NaN;
  return Number(m) * 60 + Number(s);
};
const formatDuration = (sec) => (sec ? formatTime(sec).replace(/\.\d$/, "") : "—");
const whenText = (ts) => {
  if (!ts) return "";
  const d = new Date(ts);
  const time = d.toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit" });
  return d.toDateString() === new Date().toDateString() ? `${time} hôm nay` : `${time} ${d.toLocaleDateString("vi-VN")}`;
};

// Hạn chót "05/12" + "còn 3 ngày" / "trễ 2 ngày" từ hoursRemaining của API
const deadlineInfo = (task) => {
  const d = task?.deadline ? new Date(task.deadline) : null;
  const date = d ? `${String(d.getDate()).padStart(2, "0")}/${String(d.getMonth() + 1).padStart(2, "0")}` : "—";
  const h = task?.hoursRemaining;
  if (h === null || h === undefined) return { date, text: "", overdue: Boolean(task?.isOverdue) };
  if (task.isOverdue || h < 0) {
    const late = Math.abs(h);
    return { date, overdue: true, text: late >= 24 ? `trễ ${Math.ceil(late / 24)} ngày` : `trễ ${Math.max(1, Math.ceil(late))} giờ` };
  }
  return { date, overdue: false, text: h >= 24 ? `còn ${Math.floor(h / 24)} ngày` : `còn ${Math.max(0, Math.floor(h))} giờ` };
};

// Lỗi giữ video (409/404): video không còn ở bước này hoặc đã đổi người làm
const isClaimLost = (error) => {
  const code = error?.cause?.response?.data?.code;
  return ["source_video_not_in_review", "source_video_not_claimed", "source_video_not_found"].includes(code);
};

// Lỗi từng câu theo luật backend (SourceCorpusRules)
function rowErrors(rows) {
  let prevEnd = null;
  return rows.map((r) => {
    const start = parseTime(r.start);
    const end = parseTime(r.end);
    const errs = [];
    if (!r.text.trim()) errs.push("Chưa có nội dung");
    if (Number.isNaN(start) || Number.isNaN(end)) errs.push("Mốc thời gian sai dạng mm:ss.s");
    else if (end <= start) errs.push("Kết thúc phải sau bắt đầu");
    else if (prevEnd != null && start < prevEnd) errs.push("Bắt đầu trước khi câu trước kết thúc");
    if (!Number.isNaN(end)) prevEnd = end;
    return errs;
  });
}

// Câu của API -> dòng trên giao diện
const sortedSegments = (video) => [...(video?.segments ?? [])].sort((a, b) => a.position - b.position);
const toRow = (seg) => ({
  key: `s${seg.sourceSegmentId}`,
  id: seg.sourceSegmentId,
  start: formatTime(seg.startSec),
  end: formatTime(seg.endSec),
  text: seg.text ?? "",
  language: seg.language ?? null,
  tagged: seg.taggedText ?? null,
  done: Boolean(seg.transcriptCompleted),
});

// Chỉ hiện video đang chờ ở bước nào: bước 1 = Chờ duyệt câu, bước 2 = Chờ duyệt nhãn
const SENTENCE_STEP_STATUS = { label: "Chờ duyệt câu", bg: "#E8F0FB", text: "#1F4E8C" };
const LABEL_STEP_STATUS = { label: "Chờ duyệt nhãn", bg: "#FFF4D6", text: "#8A6100" };
// Video API trả về đang ở bước nào (theo SourceVideoStatus)
const stageOf = (dto) => {
  if (!dto) return null;
  if (dto.status === "CombinedInReview") return "Combined";
  if (dto.status === "ReadyForTranscriptReview" || dto.status === "TranscriptInReview") return "Transcript";
  if (dto.status === "ReadyForLabelReview" || dto.status === "LabelInReview") return "Labels";
  return null;
};
const STEP_OF = { ReadyForTranscriptReview: 0, TranscriptInReview: 0, Labeling: 1, ReadyForLabelReview: 1, LabelInReview: 1, Approved: 2 };

const card = "bg-white rounded-2xl border border-[#E5E2D8] shadow-[0_1px_3px_rgba(16,17,20,0.04)]";

// ===== Thành phần nhỏ =====
// 2 chặng: Sửa câu -> Duyệt nhãn (video đã duyệt thì cả 2 chặng đều tick)
function Stepper({ status, compact = false }) {
  const current = STEP_OF[status] ?? 0;
  const steps = ["Sửa câu", "Duyệt nhãn"];
  return (
    <ol className="flex items-center gap-1.5" aria-label="Các bước">
      {steps.map((label, i) => {
        const done = i < current || status === "Approved";
        const active = i === current && status !== "Approved";
        return (
          <li key={label} className="flex items-center gap-1.5">
            <span
              className={`w-5 h-5 rounded-full flex items-center justify-center type-caption shrink-0 ${done ? "text-white" : active ? "border-2" : "border border-[#D9D6CC] text-[#9A9CA3]"}`}
              style={done ? { background: ACCENT } : active ? { borderColor: ACCENT, color: ACCENT } : undefined}
            >
              {done ? <Check className="w-3 h-3" /> : i + 1}
            </span>
            {!compact && <span className={`type-caption ${active ? "text-[#16171C] font-emphasis" : "text-[#9A9CA3]"}`}>{label}</span>}
            {i < steps.length - 1 && <span className={`h-px ${compact ? "w-3" : "w-5"} ${done ? "bg-[#9FD3B2]" : "bg-[#E5E2D8]"}`} />}
          </li>
        );
      })}
    </ol>
  );
}

function ProgressRing({ value, total }) {
  const r = 15;
  const c = 2 * Math.PI * r;
  const p = total ? Math.min(1, value / total) : 0;
  return (
    <svg width="38" height="38" viewBox="0 0 38 38" aria-hidden="true">
      <circle cx="19" cy="19" r={r} fill="none" stroke="#F0EEE6" strokeWidth="4" />
      <circle cx="19" cy="19" r={r} fill="none" stroke={ACCENT} strokeWidth="4" strokeLinecap="round"
        strokeDasharray={`${c * p} ${c}`} transform="rotate(-90 19 19)" />
    </svg>
  );
}

function AutoTextarea({ value, className = "", ...props }) {
  const ref = useRef(null);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    el.style.height = "auto";
    el.style.height = `${el.scrollHeight + 2}px`;
  }, [value]);
  return <textarea ref={ref} value={value} rows={1} className={`overflow-hidden resize-none ${className}`} {...props} />;
}

function CheckDot({ done }) {
  return (
    <span className={`w-5 h-5 rounded-full flex items-center justify-center shrink-0 ${done ? "text-white" : "border-[1.5px] border-[#D9D6CC]"}`} style={done ? { background: ACCENT } : undefined}>
      {done && <Check className="w-3 h-3" />}
    </span>
  );
}

// ===== Trang =====
export default function ReviewSourceVideo() {
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();
  const [opened, setOpened] = useState(null); // null | { stage: "Transcript" | "Labels" | "Combined", video }
  const [opening, setOpening] = useState(null); // id video đang mở
  const [reviewMode, setReviewMode] = useState("two-step");

  // Call API lấy nhiệm vụ đang giao -> chỉ nhiệm vụ video. API tách mỗi nhiệm vụ video thành 2 dòng (bước Transcript / Labels)
  const progressQuery = useQuery({ queryKey: [GET_REVIEWER_PROGRESS_API], queryFn: getReviewerProgressApi });
  const tasks = useMemo(() => {
    const map = new Map();
    (progressQuery.data?.activeTasks ?? []).filter((t) => t.taskType === "Video").forEach((t) => {
      const cur = map.get(t.taskId) ?? { taskId: t.taskId, description: t.description, deadline: t.deadline, hoursRemaining: t.hoursRemaining, isOverdue: t.isOverdue };
      if (t.stage === "Labels") cur.labels = t;
      else cur.transcript = t;
      map.set(t.taskId, cur);
    });
    return [...map.values()];
  }, [progressQuery.data]);
  const task = tasks.find((t) => String(t.taskId) === searchParams.get("taskId")) ?? tasks[0];
  const taskId = task?.taskId;

  // Hàng đợi hai bước; Combined có query riêng để không lấy nhầm video khỏi luồng cũ.
  const videoQuery = useQuery({
    queryKey: [CLAIM_SOURCE_VIDEO_API, taskId, "Transcript"],
    queryFn: () => claimNextSourceVideoApi({ taskId, stage: "Transcript" }),
    enabled: Boolean(taskId) && reviewMode === "two-step",
    refetchOnWindowFocus: false,
  });

  // Call API lấy video bước 2 (duyệt nhãn) của nhiệm vụ
  const labelQuery = useQuery({
    queryKey: [CLAIM_SOURCE_VIDEO_API, taskId, "Labels"],
    queryFn: () => claimNextSourceVideoApi({ taskId, stage: "Labels" }),
    enabled: Boolean(taskId) && reviewMode === "two-step",
    refetchOnWindowFocus: false,
  });

  const combinedQuery = useQuery({
    queryKey: [CLAIM_SOURCE_VIDEO_API, taskId, "Combined"],
    queryFn: () => claimNextSourceVideoApi({ taskId, stage: "Combined" }),
    enabled: Boolean(taskId) && reviewMode === "combined",
    refetchOnWindowFocus: false,
  });

  // Call API lấy toàn bộ video của nhiệm vụ để hiện danh sách
  const listQuery = useQuery({
    queryKey: [GET_TASK_VIDEOS_API, taskId],
    queryFn: () => getTaskVideosApi(taskId),
    enabled: Boolean(taskId),
  });

  // Mở duyệt theo id: GET next?taskId=&sourceVideoId= (không truyền stage) -> theo trạng thái video trả về mở bước 1 hoặc bước 2
  const openVideo = async (id) => {
    setOpening(id);
    try {
      const dto = await claimNextSourceVideoApi({
        taskId,
        sourceVideoId: id,
        stage: reviewMode === "combined" ? "Combined" : undefined,
      });
      const stage = stageOf(dto);
      if (!dto || dto.sourceVideoId !== id || !stage) {
        toast.info("Video này chưa mở duyệt được.", { description: "Video có thể chưa có transcript hoặc đã duyệt xong." });
        return;
      }
      setOpened({ stage, video: dto });
    } catch (error) {
      toast.error(error.message);
    } finally {
      setOpening(null);
    }
  };

  // Duyệt xong bước 1 -> nhận đúng video đó ở bước duyệt nhãn (next?sourceVideoId=&stage=Labels) rồi mở luôn bước 2
  const goToLabels = async (id) => {
    queryClient.invalidateQueries({ queryKey: [CLAIM_SOURCE_VIDEO_API] });
    queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROGRESS_API] });
    queryClient.invalidateQueries({ queryKey: [GET_TASK_VIDEOS_API] });
    try {
      const dto = await claimNextSourceVideoApi({ taskId, sourceVideoId: id, stage: "Labels" });
      if (dto?.sourceVideoId === id) {
        toast.success("Đã duyệt câu. Chuyển sang bước 2 - duyệt nhãn.");
        setOpened({ stage: "Labels", video: dto });
        return;
      }
    } catch {
      // không nhận được bước 2 -> quay lại danh sách
    }
    toast.success("Đã duyệt câu. Video đang chờ duyệt nhãn.");
    setOpened(null);
  };

  const backToList = () => {
    setOpened(null);
    queryClient.invalidateQueries({ queryKey: [CLAIM_SOURCE_VIDEO_API] });
    queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROGRESS_API] });
    queryClient.invalidateQueries({ queryKey: [GET_TASK_VIDEOS_API] });
  };

  if (progressQuery.isLoading) return <Loading />;
  if (progressQuery.isError) return <ErrorState message={progressQuery.error.message} onRetry={progressQuery.refetch} />;

  if (!task) {
    return (
      <div className={`${card} max-w-3xl mx-auto mt-6 px-6 py-12 text-center`}>
        <div className="w-14 h-14 mx-auto rounded-2xl flex items-center justify-center mb-4" style={{ background: `${ACCENT}14` }}>
          <Clapperboard className="w-7 h-7" style={{ color: ACCENT }} />
        </div>
        <p className="type-label text-[#16171C] mb-1">Bạn chưa có nhiệm vụ duyệt hội thoại nào</p>
        <p className="type-meta text-[#9A9CA3]">Khi quản lý giao video, nhiệm vụ sẽ hiện ở đây.</p>
      </div>
    );
  }

  return (
    <div className="max-w-6xl mx-auto flex flex-col gap-4 pb-4">
      <TaskCard tasks={tasks} task={task} onSelect={(id) => { setOpened(null); setSearchParams({ taskId: String(id) }); }} />

      {!opened && (
        <div className={`${card} flex flex-wrap items-center gap-2 px-4 py-3`}>
          <span className="type-meta text-[#6E7078] mr-1">Cách duyệt</span>
          <button type="button" aria-pressed={reviewMode === "two-step"}
            onClick={() => setReviewMode("two-step")}
            className={`h-9 px-3 rounded-lg border type-button cursor-pointer ${reviewMode === "two-step" ? "text-white border-transparent" : "text-[#16171C] border-[#E5E2D8]"}`}
            style={reviewMode === "two-step" ? { background: ACCENT } : undefined}>
            Hai bước
          </button>
          <button type="button" aria-pressed={reviewMode === "combined"}
            onClick={() => setReviewMode("combined")}
            className={`h-9 px-3 rounded-lg border type-button cursor-pointer ${reviewMode === "combined" ? "text-white border-transparent" : "text-[#16171C] border-[#E5E2D8]"}`}
            style={reviewMode === "combined" ? { background: ACCENT } : undefined}>
            Kết hợp
          </button>
          <span className="type-caption text-[#9A9CA3]">Kết hợp transcript, nhãn và checklist trong một lượt; video phải được giao cùng Reviewer cho cả hai phần.</span>
        </div>
      )}

      {opened?.stage === "Labels" ? (
        <LabelView
          key={`l${opened.video.sourceVideoId}`}
          video={opened.video}
          onBack={backToList}
          onLost={() => {
            toast.error("Video không còn ở bước duyệt nhãn của bạn.", { description: "Có thể quản lý đã đổi người làm." });
            backToList();
          }}
          onApproved={() => {
            toast.success("Đã duyệt video. Hệ thống đang cắt clip từng câu.");
            backToList();
          }}
        />
      ) : opened?.stage === "Transcript" || opened?.stage === "Combined" ? (
        <TranscriptView
          key={`${opened.stage === "Combined" ? "c" : "t"}${opened.video.sourceVideoId}`}
          video={opened.video}
          combined={opened.stage === "Combined"}
          onBack={backToList}
          onLost={() => {
            toast.error(opened.stage === "Combined" ? "Video không còn ở lượt duyệt kết hợp của bạn." : "Video không còn ở bước sửa câu của bạn.", { description: "Có thể quản lý đã đổi người làm." });
            backToList();
          }}
          onApproved={() => {
            if (opened.stage === "Combined") {
              toast.success("Đã duyệt video kết hợp. Hệ thống đang cắt clip từng câu.");
              backToList();
            } else {
              goToLabels(opened.video.sourceVideoId);
            }
          }}
        />
      ) : (
        <VideoList listQuery={listQuery} claimQuery={videoQuery} labelQuery={labelQuery}
          combinedQuery={combinedQuery} reviewMode={reviewMode} opening={opening} onOpen={openVideo} />
      )}
    </div>
  );
}

// ===== Thẻ nhiệm vụ: chọn nhiệm vụ · số video xong cả 2 bước / chỉ tiêu · hạn chót =====
function TaskCard({ tasks, task, onSelect }) {
  const [menu, setMenu] = useState(false);
  const menuRef = useRef(null);
  useEffect(() => {
    if (!menu) return undefined;
    const onDown = (e) => { if (!menuRef.current?.contains(e.target)) setMenu(false); };
    const onKey = (e) => { if (e.key === "Escape") setMenu(false); };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onKey);
    };
  }, [menu]);

  // Video xong hẳn = đã qua bước duyệt nhãn
  const prog = (t) => t.labels ?? t.transcript ?? { done: 0, targetQty: 0 };
  const { done, targetQty } = prog(task);
  const deadline = deadlineInfo(task);
  const name = (t) => t.description || `Nhiệm vụ #${t.taskId}`;

  return (
    <section className={`${card} flex flex-wrap items-center gap-x-5 gap-y-2 px-4 py-3`}>
      <div ref={menuRef} className="relative min-w-0">
        <p className="type-caption text-[#9A9CA3]">Nhiệm vụ</p>
        <button type="button" onClick={() => setMenu((v) => !v)} aria-haspopup="listbox" aria-expanded={menu}
          className="type-label text-[#16171C] inline-flex items-center gap-1 cursor-pointer hover:text-[#1F5C3F] max-w-[360px]">
          <span className="truncate">{name(task)}</span> <ChevronsUpDown className="w-3.5 h-3.5 text-[#9A9CA3] shrink-0" />
        </button>
        {menu && (
          <ul role="listbox" aria-label="Chọn nhiệm vụ"
            className="absolute left-0 top-full mt-1.5 z-30 w-[360px] max-w-[calc(100vw-32px)] bg-white rounded-xl border border-[#E5E2D8] shadow-[0_12px_32px_rgba(16,17,20,0.14)] p-1">
            {tasks.map((t) => {
              const active = t.taskId === task.taskId;
              const p = prog(t);
              return (
                <li key={t.taskId}>
                  <button type="button" role="option" aria-selected={active} onClick={() => { setMenu(false); onSelect(t.taskId); }}
                    className={`w-full text-left flex items-center gap-2 px-2.5 py-2 rounded-lg cursor-pointer ${active ? "bg-[#EDF7F0]" : "hover:bg-[#F7F5EF]"}`}>
                    <span className="flex-1 min-w-0 truncate type-meta text-[#16171C]">{name(t)}</span>
                    <span className="type-caption text-[#9A9CA3] tabular-nums shrink-0">{p.done}/{p.targetQty}</span>
                    {active && <Check className="w-3.5 h-3.5 text-[#1F5C3F] shrink-0" />}
                  </button>
                </li>
              );
            })}
          </ul>
        )}
      </div>
      <div className="ml-auto flex items-center gap-4">
        <div className="flex items-center gap-2">
          <ProgressRing value={done} total={targetQty} />
          <p className="type-meta text-[#6E7078] tabular-nums"><span className="font-emphasis text-[#16171C]">{done}</span>/{targetQty}</p>
        </div>
        <span className="w-px h-7 bg-[#F0EEE6]" />
        <div className="leading-tight">
          <p className="type-caption text-[#9A9CA3]">Hạn chót</p>
          <p className="type-meta text-[#16171C]">
            {deadline.date}
            {deadline.text && (
              <span className={`type-caption rounded px-1.5 ml-1 ${deadline.overdue ? "text-[#C63B3B] bg-[#FDEAEA]" : "text-[#1F5C3F] bg-[#EAF7EF]"}`}>{deadline.text}</span>
            )}
          </p>
        </div>
      </div>
    </section>
  );
}

// ===== Màn 1: video của bạn (GET /api/tasks/{id}/videos, mỗi video = 1 dòng) =====
function VideoList({ listQuery, claimQuery, labelQuery, combinedQuery, reviewMode, opening, onOpen }) {
  const videos = listQuery.data ?? [];
  const claimed = (reviewMode === "combined" ? combinedQuery : claimQuery).data ?? null;
  const labelClaimed = labelQuery.data ?? null; // video API đang giao ở bước duyệt nhãn
  const combined = reviewMode === "combined";
  const doneCount = videos.filter((v) => v.status === "Reviewed").length;

  return (
    <section className={card}>
      <div className="flex flex-wrap items-center gap-3 px-4 py-3 border-b border-[#F0EEE6]">
        <p className="type-label text-[#16171C]">Video của bạn</p>
        <p className="type-meta text-[#9A9CA3]">
          {listQuery.isSuccess ? `${videos.length} video trong nhiệm vụ · ${doneCount} đã xong` : "Nghe và sửa câu từng video"}
        </p>
      </div>

      {listQuery.isLoading ? (
        <Loading text="Đang lấy video..." className="py-10" />
      ) : listQuery.isError ? (
        <ErrorState message={listQuery.error.message} onRetry={listQuery.refetch} className="py-10" />
      ) : videos.length === 0 ? (
        <p className="px-4 py-10 text-center type-meta text-[#9A9CA3]">Nhiệm vụ này chưa có video nào.</p>
      ) : (
        <ul className="divide-y divide-[#F0EEE6]">
          {videos.map((v) => {
            const isLabel = labelClaimed?.sourceVideoId === v.sourceVideoId;
            const isClaimed = claimed?.sourceVideoId === v.sourceVideoId;
            const isOpenable = isClaimed || v.status === "Queued" || v.status === "InReview";
            // Video còn của bạn mà chưa sang bước duyệt nhãn thì đang ở bước 1; đã xong / không còn của bạn thì không gắn nhãn
            const s = combined && isClaimed
              ? { label: "Duyệt kết hợp", bg: "#EAF7EF", text: "#1F5C3F" }
              : combined && isOpenable
                ? { label: "Chờ duyệt kết hợp", bg: "#EAF7EF", text: "#1F5C3F" }
                : isLabel ? LABEL_STEP_STATUS : isOpenable ? SENTENCE_STEP_STATUS : null;
            // Mở theo id: mọi video còn của bạn và chưa duyệt xong đều mở được
            const openable = combined ? isOpenable : isLabel || isOpenable;
            const busy = opening === v.sourceVideoId;
            return (
              <li key={v.sourceVideoId} className="px-4 py-3.5 flex flex-wrap items-center gap-x-5 gap-y-3">
                <span className="w-10 h-10 rounded-xl bg-[#F7F5EF] flex items-center justify-center shrink-0">
                  <Clapperboard className="w-5 h-5 text-[#6E7078]" />
                </span>
                <div className="min-w-[240px] flex-1">
                  <div className="flex items-center gap-2 mb-0.5 min-w-0">
                    <p className="type-label text-[#16171C] truncate">{v.title || `Video #${v.sourceVideoId}`}</p>
                    {s && <span className="h-6 px-2 rounded-md type-caption inline-flex items-center whitespace-nowrap" style={{ background: s.bg, color: s.text }}>{s.label}</span>}
                  </div>
                  <p className="type-meta text-[#9A9CA3] flex flex-wrap items-center gap-x-1">
                    {formatDuration(v.durationSec)} · {v.sentenceCount ?? 0} câu
                    {v.youtubeUrl && (
                      <>
                        {" · "}
                        <a href={v.youtubeUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 hover:text-[#1F5C3F]">
                          Mở YouTube <ExternalLink className="w-3 h-3" />
                        </a>
                      </>
                    )}
                  </p>
                </div>
                <div className="w-[150px] flex justify-end">
                  {openable ? (
                    <button type="button" onClick={() => onOpen(v.sourceVideoId)} disabled={Boolean(opening)}
                      className="h-9 px-3.5 rounded-xl type-button whitespace-nowrap inline-flex items-center gap-1.5 cursor-pointer text-white disabled:opacity-60 disabled:cursor-wait" style={{ background: ACCENT }}>
                      Duyệt
                      {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <ArrowRight className="w-4 h-4" />}
                    </button>
                  ) : (
                    <span className="type-caption text-[#9A9CA3] whitespace-nowrap">
                      {v.status === "Reviewed" ? "Đã duyệt xong" : "Không còn của bạn"}
                    </span>
                  )}
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

// ===== Màn 2: sửa câu, hoặc sửa câu + nhãn + checklist =====
function TranscriptView({ video, onBack, onLost, onApproved, combined = false }) {
  const checklistQuery = useQuery({
    queryKey: ["source-video-quality-checklist"],
    queryFn: getSourceVideoQualityChecklistApi,
    enabled: combined,
  });
  const [rows, setRows] = useState(() => sortedSegments(video).map(toRow));
  const [checklistResults, setChecklistResults] = useState(() => video.qualityChecklistResults ?? {});
  const [contentChanged, setContentChanged] = useState(false);
  const [version, setVersion] = useState(0); // tăng mỗi lần sửa -> kích hoạt tự lưu
  const [saved, setSaved] = useState({ status: "idle", at: null }); // idle | saving | saved | error
  const [savedVersion, setSavedVersion] = useState(0); // bản đã lưu lên server (hiện "chưa lưu")
  const [active, setActive] = useState(null);
  const [confirmRemove, setConfirmRemove] = useState(null); // câu đang chờ xác nhận xoá
  const [playing, setPlaying] = useState(null);
  const [approving, setApproving] = useState(false);
  const [suggesting, setSuggesting] = useState(false);
  const rowsRef = useRef(rows);
  const versionRef = useRef(version);
  const savedVersionRef = useRef(0);
  const savingRef = useRef(Promise.resolve(null));
  const audioRef = useRef(null);
  const stopAtRef = useRef(null);
  const listRefs = useRef({});
  const newRowId = useRef(0);

  useEffect(() => {
    if (!combined || !checklistQuery.data) return;
    const stored = video.qualityChecklistVersion === checklistQuery.data.version
      ? video.qualityChecklistResults
      : null;
    setChecklistResults((prev) => Object.fromEntries(checklistQuery.data.items.map((item) => [
      item.id, (contentChanged ? prev : stored)?.[item.id] ?? null,
    ])));
  }, [combined, contentChanged, checklistQuery.data, video.qualityChecklistResults, video.qualityChecklistVersion]);

  useEffect(() => {
    rowsRef.current = rows;
    versionRef.current = version;
  }, [rows, version]);

  const view = rows.map((r, i) => ({ ...r, pos: i + 1 }));
  const errors = rowErrors(rows);
  const invalidCount = errors.filter((e) => e.length).length;
  const dirty = version !== savedVersion;
  const doneCount = rows.filter((r) => r.done).length;
  const taggedCount = rows.filter((r) => Boolean(String(r.tagged ?? "").trim())).length;
  const percent = rows.length ? Math.round((doneCount / rows.length) * 100) : 0;
  const firstTodo = view.find((r) => !r.done);
  const checklistItems = checklistQuery.data?.items ?? [];
  const checklistPassed = checklistItems.length > 0 && checklistItems.every((item) => checklistResults[item.id] === true);
  const checklistPassedCount = checklistItems.filter((item) => checklistResults[item.id] === true).length;
  const missingTagRow = rows.find((r) => !String(r.tagged ?? "").trim());

  const fail = useCallback((error) => {
    if (isClaimLost(error)) onLost();
    else toast.error(error.message);
  }, [onLost]);

  const resetChecklist = () => {
    if (!combined) return;
    setContentChanged(true);
    setChecklistResults(Object.fromEntries((checklistQuery.data?.items ?? []).map((item) => [item.id, null])));
  };

  // Cập nhật dấu ✓ theo video API trả về (khớp theo mã câu)
  const applyDone = (dto) => {
    const map = new Map((dto?.segments ?? []).map((s) => [s.sourceSegmentId, Boolean(s.transcriptCompleted)]));
    setRows((prev) => prev.map((r) => (r.id && map.has(r.id) ? { ...r, done: map.get(r.id) } : r)));
  };

  // Lưu toàn bộ câu (PUT segments). Chạy nối tiếp; câu đã ✓ mà bị mất dấu do dồn thứ tự (xoá câu) thì đánh dấu lại.
  const flush = useCallback(() => {
    savingRef.current = savingRef.current.then(async () => {
      const snapshot = rowsRef.current;
      const snapVersion = versionRef.current;
      if (snapVersion === savedVersionRef.current) return { ok: true, rows: snapshot };
      if (rowErrors(snapshot).some((e) => e.length)) return { ok: false };
      setSaved((s) => ({ ...s, status: "saving" }));
      try {
        const segments = snapshot.map((r, i) => ({
          position: i + 1,
          startSec: Number(parseTime(r.start).toFixed(3)),
          endSec: Number(parseTime(r.end).toFixed(3)),
          text: r.text.trim(),
          language: combined ? null : r.language,
          taggedText: r.tagged,
        }));
        let dto = combined
          ? await saveCombinedSourceVideoReviewApi({
            sourceVideoId: video.sourceVideoId,
            segments,
            ...(checklistQuery.data ? {
              checklistVersion: checklistQuery.data.version,
              checklistResults,
            } : {}),
          })
          : await saveSourceSegmentsApi({
            sourceVideoId: video.sourceVideoId,
            segments: segments.map(({ startSec, endSec, text, language }) => ({ startSec, endSec, text, language })),
          });
        let segs = sortedSegments(dto);
        const lost = combined ? [] : snapshot.map((r, i) => (r.done && segs[i] && !segs[i].transcriptCompleted ? segs[i].sourceSegmentId : null)).filter(Boolean);
        for (let i = 0; i < lost.length; i += 8) {
          const results = await Promise.all(lost.slice(i, i + 8).map((segmentId) =>
            setSourceSegmentProgressApi({ sourceVideoId: video.sourceVideoId, segmentId, completed: true })));
          dto = results[results.length - 1] ?? dto;
        }
        segs = sortedSegments(dto);
        savedVersionRef.current = snapVersion;
        setSavedVersion(snapVersion);
        // Không sửa thêm trong lúc lưu -> lấy đúng bản server; có sửa thêm -> chỉ cập nhật mã câu + dấu ✓ theo vị trí
        // Giữ nguyên khoá dòng theo vị trí (backend khớp câu theo vị trí) để câu đang mở không nhảy
        setRows((prev) => (versionRef.current === snapVersion
          ? segs.map((seg, i) => ({ ...toRow(seg), key: snapshot[i]?.key ?? `s${seg.sourceSegmentId}` }))
          : prev.map((r, i) => (segs[i] ? { ...r, id: segs[i].sourceSegmentId, done: segs[i].transcriptCompleted } : r))));
        setSaved({ status: "saved", at: Date.now() });
        return { ok: true, rows: segs.map(toRow) };
      } catch (error) {
        setSaved((s) => ({ ...s, status: "error" }));
        fail(error);
        return { ok: false };
      }
    });
    return savingRef.current;
  }, [video.sourceVideoId, fail, combined, checklistQuery.data, checklistResults]);

  // Tự lưu 1,5 giây sau lần sửa cuối
  useEffect(() => {
    if (version === savedVersionRef.current) return undefined;
    const t = setTimeout(() => { flush(); }, 1500);
    return () => clearTimeout(t);
  }, [version, flush]);

  // Cảnh báo đóng tab khi còn thay đổi chưa lưu
  useEffect(() => {
    if (!dirty) return undefined;
    const handler = (e) => { e.preventDefault(); e.returnValue = ""; };
    window.addEventListener("beforeunload", handler);
    return () => window.removeEventListener("beforeunload", handler);
  }, [dirty]);

  const edit = (key, field, value) => {
    // Sửa câu đã ✓ -> backend bỏ dấu khi lưu, nên bỏ dấu luôn trên giao diện
    setRows((prev) => prev.map((r) => {
      if (r.key !== key) return r;
      return field === "text" && combined
        ? { ...r, text: value, tagged: null, language: null, done: false }
        : { ...r, [field]: value, done: false };
    }));
    resetChecklist();
    setVersion((v) => v + 1);
  };

  const editTagged = (key, value) => {
    setRows((prev) => prev.map((r) => (r.key === key ? { ...r, tagged: value, language: null, done: false } : r)));
    resetChecklist();
    setVersion((v) => v + 1);
  };

  const editChecklist = (id, value) => {
    setChecklistResults((prev) => ({ ...prev, [id]: value }));
    setVersion((v) => v + 1);
  };

  const addRow = () => {
    const lastEnd = rowsRef.current.length ? parseTime(rowsRef.current.at(-1).end) : 0;
    const start = Number.isFinite(lastEnd) ? lastEnd : 0;
    const key = `new-${newRowId.current++}`;
    setRows((prev) => [...prev, {
      key, id: null, start: formatTime(start), end: formatTime(start + 1),
      text: "", language: null, tagged: null, done: false,
    }]);
    resetChecklist();
    setVersion((v) => v + 1);
    setActive(key);
  };

  const openRow = (key) => {
    setActive(key);
    requestAnimationFrame(() => listRefs.current[key]?.scrollIntoView({ behavior: "smooth", block: "center" }));
  };

  // Phát đúng đoạn [bắt đầu, kết thúc] của câu
  const playRow = (r) => {
    const audio = audioRef.current;
    if (!audio) return;
    if (playing === r.key) {
      audio.pause();
      setPlaying(null);
      return;
    }
    const start = parseTime(r.start);
    const end = parseTime(r.end);
    if (Number.isNaN(start)) return;
    audio.currentTime = start;
    stopAtRef.current = Number.isNaN(end) ? null : end;
    setPlaying(r.key);
    audio.play().catch(() => {
      setPlaying(null);
      toast.error("Không phát được âm thanh.", { description: "Link nghe có thể đã hết hạn - quay lại danh sách rồi mở lại video." });
    });
  };
  const onTimeUpdate = () => {
    const audio = audioRef.current;
    if (audio && stopAtRef.current != null && audio.currentTime >= stopAtRef.current) {
      audio.pause();
      stopAtRef.current = null;
      setPlaying(null);
    }
  };

  // Đánh dấu / bỏ dấu 1 câu: lưu nội dung trước (nếu có sửa) rồi mới gọi PATCH progress
  const setDone = async (r, completed) => {
    setRows((prev) => prev.map((x) => (x.key === r.key ? { ...x, done: completed } : x)));
    const result = await flush();
    if (!result.ok) {
      setRows((prev) => prev.map((x) => (x.key === r.key ? { ...x, done: !completed } : x)));
      return;
    }
    const segmentId = result.rows[r.pos - 1]?.id ?? r.id;
    try {
      applyDone(await setSourceSegmentProgressApi({ sourceVideoId: video.sourceVideoId, segmentId, completed }));
    } catch (error) {
      setRows((prev) => prev.map((x) => (x.id === segmentId ? { ...x, done: !completed } : x)));
      fail(error);
    }
  };

  const markDone = (r) => {
    if (errors[r.pos - 1]?.length) {
      toast.error(`Câu ${r.pos}: ${errors[r.pos - 1].join(" · ")}`);
      return;
    }
    if (combined) {
      const next = view.slice(r.pos).find((x) => !x.tagged);
      if (next) {
        openRow(next.key);
        playRow(next);
      } else setActive(null);
      return;
    }
    setDone(r, true);
    const next = view.slice(r.pos).find((x) => !x.done);
    if (next) {
      openRow(next.key);
      playRow(next);
    } else setActive(null);
  };

  const removeRow = (r) => {
    const next = view[r.pos]?.key ?? null;
    setRows((prev) => prev.filter((x) => x.key !== r.key));
    resetChecklist();
    setVersion((v) => v + 1);
    setActive(next);
  };

  useEffect(() => {
    if (!confirmRemove) return undefined;
    const onKey = (e) => { if (e.key === "Escape") setConfirmRemove(null); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [confirmRemove]);

  const pauseAndBack = async () => {
    const result = await flush();
    if (!result.ok) return;
    toast.success(!combined && firstTodo ? `Đã lưu. Lần sau tiếp tục từ câu ${firstTodo.pos}.` : "Đã lưu.");
    onBack();
  };

  const approve = async () => {
    if (combined) {
      if (missingTagRow) {
        toast.error(`Câu ${rows.indexOf(missingTagRow) + 1} chưa có nhãn từ [vi]/[en].`);
        return;
      }
      if (!checklistQuery.data || !checklistPassed) {
        toast.error("Hãy xác nhận đạt tất cả tiêu chí checklist trước khi duyệt.");
        return;
      }
    }
    setApproving(true);
    const result = await flush();
    if (!result.ok) {
      setApproving(false);
      return;
    }
    try {
      if (combined) {
        await approveCombinedSourceVideoApi({
          sourceVideoId: video.sourceVideoId,
          checklistVersion: checklistQuery.data.version,
          checklistResults,
        });
      } else {
        await approveSourceTranscriptApi(video.sourceVideoId);
      }
      onApproved();
    } catch (error) {
      setApproving(false);
      fail(error);
    }
  };

  const suggestLabels = async () => {
    if (!(await flush()).ok) return;
    setSuggesting(true);
    try {
      const dto = await suggestSourceVideoLabelsApi(video.sourceVideoId);
      resetChecklist();
      setVersion((v) => v + 1);
      setRows(sortedSegments(dto).map((segment, i) => ({
        ...toRow(segment),
        key: rowsRef.current[i]?.key ?? `s${segment.sourceSegmentId}`,
      })));
      setSaved({ status: "saved", at: Date.now() });
    } catch (error) {
      fail(error);
    } finally {
      setSuggesting(false);
    }
  };

  const status = video.status === "ReadyForTranscriptReview" ? "TranscriptInReview" : video.status;
  const savedText = saved.status === "saving" ? "Đang lưu..."
    : dirty ? "Có thay đổi chưa lưu"
      : saved.at ? `Tự lưu lúc ${whenText(saved.at)}` : "Chưa có thay đổi";

  return (
    <>
      {/* Đầu trang: quay lại · các bước · tên video · nghe */}
      <section className={`${card} p-4`}>
        <div className="flex flex-wrap items-center gap-3 mb-3">
          <button type="button" onClick={pauseAndBack} className="h-8 px-2.5 rounded-lg border border-[#E5E2D8] type-meta text-[#16171C] inline-flex items-center gap-1 cursor-pointer hover:bg-[#F7F5EF]">
            <ArrowLeft className="w-4 h-4" /> Danh sách video
          </button>
          {combined
            ? <span className="h-8 px-2.5 rounded-lg bg-[#EAF7EF] type-meta text-[#1F5C3F] inline-flex items-center">Duyệt kết hợp</span>
            : <Stepper status={status} />}
        </div>
        <div className="flex flex-wrap items-start justify-between gap-2 mb-3">
          <div className="min-w-0">
            <p className="type-caption text-[#9A9CA3]">{combined ? "Transcript, nhãn và checklist" : "Bước 1 · Nghe và sửa câu"}</p>
            <p className="type-label text-[#16171C] break-words">{video.title || `Video #${video.sourceVideoId}`}</p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {combined && (
              <button type="button" onClick={suggestLabels} disabled={suggesting || approving || saved.status === "saving"}
                className="h-9 px-3 rounded-lg border border-[#E5E2D8] type-meta text-[#16171C] inline-flex items-center gap-1.5 cursor-pointer disabled:opacity-50">
                {suggesting && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
                Gợi ý nhãn
              </button>
            )}
            <a href={video.youtubeUrl} target="_blank" rel="noopener noreferrer" className="type-meta inline-flex items-center gap-1 hover:underline shrink-0" style={{ color: ACCENT }}>
              Mở trên YouTube <ExternalLink className="w-3.5 h-3.5" />
            </a>
          </div>
        </div>
        {video.audioUrl ? (
          <audio ref={audioRef} src={video.audioUrl} controls preload="metadata" onTimeUpdate={onTimeUpdate} onPause={() => setPlaying(null)} className="w-full h-11" />
        ) : (
          <p className="type-meta text-[#9F2D2D]">Video chưa có file âm thanh.</p>
        )}
      </section>

      {combined && (
        <section className={`${card} p-4`}>
          <div className="flex flex-wrap items-center justify-between gap-2 mb-3">
            <div>
              <h2 className="type-label text-[#16171C]">Checklist chất lượng</h2>
              <p className="type-caption text-[#9A9CA3]">Xác nhận từng tiêu chí trước khi duyệt video.</p>
            </div>
            <span className="type-meta text-[#6E7078]">{checklistPassedCount}/{checklistItems.length} đạt</span>
          </div>
          {checklistQuery.isPending ? (
            <p className="type-meta text-[#6E7078] inline-flex items-center gap-2"><Loader2 className="w-4 h-4 animate-spin" />Đang tải checklist...</p>
          ) : checklistQuery.isError ? (
            <div className="type-meta text-[#9F2D2D]">
              Không tải được checklist. <button type="button" onClick={() => checklistQuery.refetch()} className="underline cursor-pointer">Thử lại</button>
            </div>
          ) : (
            <ul className="divide-y divide-[#F0EEE6]">
              {checklistItems.map((item) => (
                <li key={item.id} className="flex flex-wrap items-center gap-3 py-3 first:pt-0 last:pb-0">
                  <div className="min-w-[220px] flex-1">
                    <p className="type-meta font-label text-[#16171C]">{item.title}</p>
                    <p className="type-caption text-[#9A9CA3]">{item.guidance}</p>
                  </div>
                  <select value={checklistResults[item.id] === true ? "true" : checklistResults[item.id] === false ? "false" : ""}
                    onChange={(e) => editChecklist(item.id, e.target.value === "" ? null : e.target.value === "true")}
                    aria-label={`Checklist: ${item.title}`}
                    className="h-9 min-w-[150px] rounded-lg border border-[#E5E2D8] bg-white px-2 type-meta text-[#16171C]">
                    <option value="">Chưa đánh giá</option>
                    <option value="true">Đạt</option>
                    <option value="false">Không đạt</option>
                  </select>
                </li>
              ))}
            </ul>
          )}
        </section>
      )}

      <section className={card}>
        <div className="sticky -top-4 sm:-top-6 lg:-top-8 z-10 bg-white rounded-t-2xl border-b border-[#F0EEE6] px-4 pt-3 pb-2.5">
          <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
            <p className="type-label text-[#16171C]">{combined ? "Transcript và nhãn" : "Danh sách câu"}</p>
            <p className="type-meta text-[#6E7078] tabular-nums"><span className="font-emphasis text-[#16171C]">{combined ? taggedCount : doneCount}</span>/{rows.length} {combined ? "câu có nhãn" : `đã duyệt · ${percent}%`}</p>
            {invalidCount > 0 && <p className="type-meta text-[#C0392B]">{invalidCount} câu cần sửa</p>}
            {combined && rows.length > taggedCount && <p className="type-meta text-[#C0392B]">{rows.length - taggedCount} câu chưa có nhãn từ</p>}
            {combined && (
              <button type="button" onClick={addRow} className="ml-auto h-8 px-3 rounded-lg border border-[#E5E2D8] type-meta text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">
                Thêm câu
              </button>
            )}
          </div>
          {/* Thanh tiến độ: tỉ lệ câu đã duyệt (transcriptCompleted) */}
          <div className="mt-2 flex items-center gap-3">
            <div className="flex-1 h-2 rounded-full bg-[#F0EEE6] overflow-hidden" role="progressbar" aria-valuemin={0} aria-valuemax={rows.length} aria-valuenow={combined ? taggedCount : doneCount} aria-label={combined ? "Câu đã có nhãn" : "Tiến độ duyệt câu"}>
              <div className="h-full rounded-full transition-all duration-300" style={{ width: `${combined ? (rows.length ? Math.round(taggedCount / rows.length * 100) : 0) : percent}%`, background: ACCENT }} />
            </div>
            {!combined && firstTodo && (
              <button type="button" onClick={() => openRow(firstTodo.key)} className="shrink-0 h-8 px-3 rounded-lg text-white type-label inline-flex items-center gap-1.5 cursor-pointer hover:opacity-90" style={{ background: ACCENT }}>
                Tiếp tục từ câu {firstTodo.pos} <ArrowRight className="w-3.5 h-3.5" />
              </button>
            )}
          </div>
        </div>

        <ul>
          {view.map((r) => {
            const errs = errors[r.pos - 1];
            const bad = errs.length > 0;
            const timeCls = (v) => `w-24 h-9 px-2 rounded-lg border bg-white type-meta tabular-nums outline-none focus:border-[#9A9CA3] ${Number.isNaN(parseTime(v)) ? "border-[#E8A5A5]" : "border-[#E5E2D8]"}`;
            return (
              <li key={r.key} ref={(el) => { listRefs.current[r.key] = el; }} className="border-t border-[#F0EEE6] first:border-t-0 scroll-mt-48">
                {r.key === active ? (
                  <div className="px-4 py-3 bg-[#FAF9F5] border-l-[3px]" style={{ borderLeftColor: ACCENT }}>
                    <div className="flex flex-wrap items-center gap-2 mb-2">
                      {!combined && <CheckDot done={r.done} />}
                      <p className="type-label text-[#16171C]">Câu {r.pos}</p>
                      {!combined && <p className="type-meta text-[#9A9CA3]">· {r.done ? "đã duyệt" : "đang duyệt"}</p>}
                      <div className="ml-auto flex items-center gap-1.5">
                        <input value={r.start} onChange={(e) => edit(r.key, "start", e.target.value)} aria-label={`Bắt đầu câu ${r.pos}`} className={timeCls(r.start)} />
                        <span className="text-[#9A9CA3]">→</span>
                        <input value={r.end} onChange={(e) => edit(r.key, "end", e.target.value)} aria-label={`Kết thúc câu ${r.pos}`} className={timeCls(r.end)} />
                        <button type="button" onClick={() => playRow(r)} disabled={!video.audioUrl} aria-label={`Nghe câu ${r.pos}`}
                          className="w-9 h-9 rounded-lg border border-[#E5E2D8] bg-white flex items-center justify-center cursor-pointer hover:bg-[#F0EEE6] disabled:opacity-40">
                          {playing === r.key ? <Pause className="w-4 h-4" style={{ color: ACCENT }} /> : <Play className="w-4 h-4" style={{ color: ACCENT }} />}
                        </button>
                      </div>
                    </div>
                    <div className={combined ? "grid gap-3 md:grid-cols-2" : ""}>
                      <div>
                        {combined && <label className="type-caption mb-1.5 block text-[#9A9CA3]">Transcript</label>}
                        <AutoTextarea autoFocus value={r.text} onChange={(e) => edit(r.key, "text", e.target.value)} aria-label={`Nội dung câu ${r.pos}`}
                          onKeyDown={(e) => {
                            if (!combined && e.key === "Enter" && !e.shiftKey) {
                              e.preventDefault();
                              markDone(r);
                            }
                          }}
                          className={`block w-full px-3 py-2 rounded-lg border bg-white type-body leading-relaxed text-[#16171C] outline-none focus:border-[#9A9CA3] ${r.text.trim() ? "border-[#E5E2D8]" : "border-[#E8A5A5]"}`} />
                      </div>
                      {combined && (
                        <div>
                          <label className="type-caption mb-1.5 block text-[#9A9CA3]">Nhãn từng từ [vi] / [en]</label>
                          <AutoTextarea value={r.tagged ?? ""} onChange={(e) => editTagged(r.key, e.target.value)} aria-label={`Nhãn từng từ câu ${r.pos}`}
                            className={`block w-full px-3 py-2 rounded-lg border bg-white font-mono text-[13px] leading-relaxed text-[#16171C] outline-none focus:border-[#9A9CA3] ${String(r.tagged ?? "").trim() ? "border-[#E5E2D8]" : "border-[#E8A5A5]"}`} />
                        </div>
                      )}
                    </div>
                    <div className="flex flex-wrap items-center gap-3 mt-2">
                      {bad
                        ? <p className="type-meta text-[#C0392B] inline-flex items-center gap-1"><AlertCircle className="w-4 h-4" /> {errs.join(" · ")}</p>
                        : <p className="type-caption text-[#9A9CA3]">{combined ? "Tagged text phải giữ nguyên transcript." : <><kbd className="px-1 rounded border border-[#E5E2D8] bg-white">Enter</kbd> xong và sang câu sau</>}</p>}
                      <div className="ml-auto flex items-center gap-2">
                        <button type="button" onClick={() => setConfirmRemove(r)}
                          className="h-9 px-3 rounded-lg text-[#9A9CA3] hover:bg-[#FDEAEA] hover:text-[#C0392B] inline-flex items-center gap-1 type-meta cursor-pointer">
                          <Trash2 className="w-4 h-4" /> Xoá câu
                        </button>
                        {!combined && r.done ? (
                          <button type="button" onClick={() => setDone(r, false)}
                            className="h-9 px-3 rounded-lg border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">
                            Bỏ đánh dấu
                          </button>
                        ) : !combined ? (
                          <button type="button" onClick={() => markDone(r)} disabled={bad}
                            className="h-9 px-4 rounded-lg text-white type-button inline-flex items-center gap-1.5 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed" style={{ background: ACCENT }}>
                            <Check className="w-4 h-4" /> Xong câu
                          </button>
                        ) : null}
                      </div>
                    </div>
                  </div>
                ) : (
                  <button type="button" onClick={() => openRow(r.key)}
                    className={`w-full grid ${combined ? "grid-cols-[36px_150px_minmax(0,1fr)_auto]" : "grid-cols-[20px_36px_150px_minmax(0,1fr)_auto]"} items-center gap-3 px-4 py-2 text-left hover:bg-[#FAF9F5] cursor-pointer group ${bad ? "bg-[#FDF5F5]" : ""}`}>
                    {!combined && <CheckDot done={r.done} />}
                    <span className="type-meta text-[#9A9CA3] tabular-nums">{r.pos}</span>
                    <span className="type-meta text-[#9A9CA3] tabular-nums">{r.start} → {r.end}</span>
                    <span className={`type-meta truncate ${bad ? "text-[#C0392B]" : r.done ? "text-[#9A9CA3]" : "text-[#16171C]"}`}>{combined ? <TaggedText tagged={r.tagged} text={r.text} /> : r.text || "(chưa có nội dung)"}</span>
                    <span className="type-caption text-[#9A9CA3] opacity-0 group-hover:opacity-100">Sửa</span>
                  </button>
                )}
              </li>
            );
          })}
          {view.length === 0 && (
            <li className="px-4 py-10 text-center type-meta text-[#9A9CA3]">Video chưa có câu nào.</li>
          )}
        </ul>

        <div className="sticky -bottom-4 sm:-bottom-6 lg:-bottom-8 z-10 flex flex-wrap items-center justify-between gap-3 px-4 py-3 border-t border-[#E5E2D8] bg-[#FAF9F5] rounded-b-2xl">
          <p className="type-meta inline-flex items-center gap-1.5 text-[#6E7078]">
            {saved.status === "saving" ? <Loader2 className="w-4 h-4 animate-spin" />
              : dirty || saved.status === "error" ? <span className="w-2 h-2 rounded-full bg-[#E0A100]" />
                : <CheckCircle2 className="w-4 h-4" style={{ color: ACCENT }} />}
            {invalidCount > 0 ? `${invalidCount} câu cần sửa trước khi lưu`
              : combined && missingTagRow ? `${rows.filter((r) => !String(r.tagged ?? "").trim()).length} câu chưa có nhãn từ`
                : combined && checklistQuery.isError ? "Không tải được checklist"
                  : combined && !checklistPassed ? `${checklistPassedCount}/${checklistItems.length} checklist đạt`
                    : savedText}
          </p>
          <div className="flex items-center gap-2">
            <button type="button" onClick={pauseAndBack} disabled={approving}
              className="h-10 px-4 rounded-xl border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF] disabled:opacity-50">
              Lưu & tạm dừng
            </button>
            <button type="button" onClick={approve} disabled={approving || invalidCount > 0 || rows.length === 0 || (combined && (!checklistPassed || Boolean(missingTagRow) || checklistQuery.isPending || checklistQuery.isError))}
              className="h-10 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 cursor-pointer tabular-nums disabled:opacity-50 disabled:cursor-not-allowed" style={{ background: ACCENT }}>
              {approving ? <Loader2 className="w-4 h-4 animate-spin" /> : <CheckCircle2 className="w-4 h-4" />}
              {combined ? "Duyệt kết hợp" : `Duyệt video (${doneCount}/${rows.length})`}
            </button>
          </div>
        </div>
      </section>

      {/* Hỏi lại trước khi xoá câu */}
      {confirmRemove && (
        <div className="fixed inset-0 z-50 flex items-center justify-center p-4 lg:pl-64" style={{ background: "rgba(22,23,28,0.55)", backdropFilter: "blur(2px)", WebkitBackdropFilter: "blur(2px)" }} onClick={() => setConfirmRemove(null)}>
          <div role="dialog" aria-modal="true" className="bg-white rounded-[24px] w-full max-w-md overflow-hidden shadow-[0_20px_50px_rgba(16,17,20,0.25)]" onClick={(e) => e.stopPropagation()}>
            <div className="h-1.5 w-full bg-[#C63B3B]" />
            <div className="p-6">
              <div className="flex justify-between items-center mb-4">
                <div className="flex items-center gap-2.5">
                  <div className="w-9 h-9 rounded-full flex items-center justify-center bg-[#FDEAEA] shrink-0">
                    <AlertTriangle className="w-[18px] h-[18px] text-[#C63B3B]" />
                  </div>
                  <span className="type-section text-[#16171C]">Xoá câu {confirmRemove.pos}?</span>
                </div>
                <button type="button" onClick={() => setConfirmRemove(null)} aria-label="Đóng" className="w-8 h-8 rounded-full flex items-center justify-center hover:bg-[#F0EEE6] cursor-pointer">
                  <X className="w-[18px] h-[18px] text-[#6E7078]" />
                </button>
              </div>
              <p className="type-meta text-[#6E7078] mb-1">{confirmRemove.start} → {confirmRemove.end}</p>
              <p className="type-body text-[#16171C] line-clamp-3 mb-4">{confirmRemove.text || "(trống)"}</p>
              <p className="type-meta text-[#6E7078] mb-5">Câu này sẽ bị bỏ khỏi video khi lưu.</p>
              <div className="flex justify-end gap-2">
                <button type="button" autoFocus onClick={() => setConfirmRemove(null)} className="h-10 px-4 rounded-xl border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">Huỷ</button>
                <button type="button" onClick={() => { removeRow(confirmRemove); setConfirmRemove(null); }} className="h-10 px-4 rounded-xl bg-[#C63B3B] text-white type-button inline-flex items-center gap-1.5 cursor-pointer hover:opacity-90">
                  <Trash2 className="w-4 h-4" /> Xoá câu
                </button>
              </div>
            </div>
          </div>
        </div>
      )}
    </>
  );
}

// ===== Màn 3: Bước 2 - Duyệt nhãn =====
// Gợi ý của AI theo từng từ (taggedText "[vi]Hãy [en]subscribe ...") - chỉ để xem, API chỉ lưu 1 nhãn cho mỗi câu
function TaggedText({ tagged, text }) {
  if (!tagged) return <span>{text}</span>;
  const parts = tagged.split(/(\[(?:vi|en)\])/).filter(Boolean);
  return (
    <span className="break-words">
      {parts.map((part, i) =>
        part === "[en]" ? <span key={i} className="font-mono text-[12px] font-semibold text-[#C2410C]">{part}</span>
          : part === "[vi]" ? <span key={i} className="font-mono text-[12px] font-semibold text-[#1F5C3F]">{part}</span>
            : <span key={i}>{part}</span>,
      )}
    </span>
  );
}

const toLabelRow = (seg) => ({
  id: seg.sourceSegmentId,
  pos: seg.position,
  start: formatTime(seg.startSec),
  end: formatTime(seg.endSec),
  startSec: seg.startSec,
  endSec: seg.endSec,
  text: seg.text ?? "",
  tagged: seg.taggedText ?? null,
  language: seg.language === "vi" || seg.language === "en" ? seg.language : null,
  done: Boolean(seg.labelsCompleted),
});

// Bỏ thẻ [vi]/[en] -> câu thường (field text của PUT labels)
const stripTags = (tagged) => String(tagged ?? "").replace(/\[(?:vi|en)\]/g, " ").replace(/\s+/g, " ").trim();

function LabelView({ video, onBack, onLost, onApproved }) {
  const [rows, setRows] = useState(() => sortedSegments(video).map(toLabelRow));
  const [saving, setSaving] = useState(0); // số lệnh đang gửi
  const [savedAt, setSavedAt] = useState(null);
  const [version, setVersion] = useState(0); // tăng mỗi lần sửa câu -> kích hoạt tự lưu
  const [savedVersion, setSavedVersion] = useState(0); // bản đã lưu lên server (hiện "chưa lưu")
  const [playing, setPlaying] = useState(null);
  const [approving, setApproving] = useState(false);
  const [active, setActive] = useState(null);
  const listRefs = useRef({});
  const activeRef = useRef(null);
  const rowsRef = useRef(rows);
  const versionRef = useRef(0);
  const savedVersionRef = useRef(0);
  const queueRef = useRef(Promise.resolve());
  const audioRef = useRef(null);
  const fullAudioRef = useRef(null);
  const stopAtRef = useRef(null);

  useEffect(() => {
    rowsRef.current = rows;
    versionRef.current = version;
  }, [rows, version]);

  const doneCount = rows.filter((r) => r.done).length;
  const missing = rows.filter((r) => !r.language);
  const empty = rows.filter((r) => !stripTags(r.tagged ?? r.text));
  const dirty = version !== savedVersion;
  const percent = rows.length ? Math.round((doneCount / rows.length) * 100) : 0;

  const fail = useCallback((error) => {
    if (isClaimLost(error)) onLost();
    else toast.error(error.message);
  }, [onLost]);

  // Chỉ lấy dấu ✓ theo video API trả về (không đè nội dung đang sửa)
  const applyDone = (dto) => {
    const map = new Map((dto?.segments ?? []).map((s) => [s.sourceSegmentId, Boolean(s.labelsCompleted)]));
    setRows((p) => p.map((r) => (map.has(r.id) ? { ...r, done: map.get(r.id) } : r)));
  };

  // Gửi lần lượt để các lệnh không đè nhau
  const enqueue = (job) => {
    setSaving((n) => n + 1);
    const run = queueRef.current.then(job).finally(() => setSaving((n) => n - 1));
    queueRef.current = run.catch(() => null);
    return run;
  };

  // Lưu nội dung câu gán nhãn (PUT labels, gửi đủ mọi câu theo position)
  const flush = useCallback(() => enqueue(async () => {
    const snapshot = rowsRef.current;
    const snapVersion = versionRef.current;
    if (snapVersion === savedVersionRef.current) return true;
    if (snapshot.some((r) => !stripTags(r.tagged ?? r.text))) return false;
    try {
      const dto = await saveSourceLabelsApi({
        sourceVideoId: video.sourceVideoId,
        segments: snapshot.map((r) => ({
          position: r.pos,
          language: r.language,
          taggedText: r.tagged,
          text: r.tagged ? stripTags(r.tagged) : r.text,
        })),
      });
      savedVersionRef.current = snapVersion;
      setSavedVersion(snapVersion);
      // Không sửa thêm trong lúc lưu -> lấy đúng bản server; có sửa thêm -> chỉ cập nhật dấu ✓
      if (versionRef.current === snapVersion && dto?.segments) setRows(sortedSegments(dto).map(toLabelRow));
      else applyDone(dto);
      setSavedAt(Date.now());
      return true;
    } catch (error) {
      fail(error);
      return false;
    }
  }), [video.sourceVideoId, fail]);

  // Tự lưu 1,5 giây sau lần sửa cuối
  useEffect(() => {
    if (version === savedVersionRef.current) return undefined;
    const t = setTimeout(() => { flush(); }, 1500);
    return () => clearTimeout(t);
  }, [version, flush]);

  // Cảnh báo đóng tab khi còn thay đổi chưa lưu
  useEffect(() => {
    if (!dirty) return undefined;
    const handler = (e) => { e.preventDefault(); e.returnValue = ""; };
    window.addEventListener("beforeunload", handler);
    return () => window.removeEventListener("beforeunload", handler);
  }, [dirty]);

  // Sửa câu gán nhãn -> câu đó mất dấu đã duyệt (backend bỏ dấu khi lưu)
  const editTagged = (id, value) => {
    setRows((p) => p.map((r) => (r.id === id ? { ...r, tagged: value, done: false } : r)));
    setVersion((v) => v + 1);
  };

  // Đánh dấu / bỏ dấu đã duyệt nhãn 1 câu: lưu nội dung trước (nếu có sửa) rồi mới PATCH progress
  const setDone = async (row, completed) => {
    if (completed && !row.language) {
      toast.error(`Câu ${row.pos} chưa có nhãn vi/en.`);
      return;
    }
    setRows((p) => p.map((r) => (r.id === row.id ? { ...r, done: completed } : r)));
    const ok = await flush();
    if (!ok) {
      setRows((p) => p.map((r) => (r.id === row.id ? { ...r, done: !completed } : r)));
      return;
    }
    await enqueue(async () => {
      try {
        applyDone(await setSourceSegmentProgressApi({ sourceVideoId: video.sourceVideoId, segmentId: row.id, stage: "Labels", completed }));
        setSavedAt(Date.now());
      } catch (error) {
        setRows((p) => p.map((r) => (r.id === row.id ? { ...r, done: !completed } : r)));
        fail(error);
      }
    });
  };

  // Phát đúng đoạn của câu
  const playRow = (r) => {
    const audio = audioRef.current;
    if (!audio) return;
    fullAudioRef.current?.pause();
    if (playing === r.id) {
      audio.pause();
      setPlaying(null);
      return;
    }
    audio.currentTime = r.startSec;
    stopAtRef.current = r.endSec;
    setPlaying(r.id);
    audio.play().catch(() => {
      setPlaying(null);
      toast.error("Không phát được âm thanh.", { description: "Link nghe có thể đã hết hạn - quay lại danh sách rồi mở lại video." });
    });
  };
  const onTimeUpdate = () => {
    const audio = audioRef.current;
    if (audio && stopAtRef.current != null && audio.currentTime >= stopAtRef.current) {
      audio.pause();
      stopAtRef.current = null;
      setPlaying(null);
    }
  };

  const pauseAndBack = async () => {
    if (!(await flush())) {
      toast.error("Còn câu trống nội dung, sửa lại trước khi lưu.");
      return;
    }
    await queueRef.current;
    const firstTodo = rowsRef.current.find((r) => !r.done);
    toast.success(firstTodo ? `Đã lưu. Lần sau tiếp tục từ câu ${firstTodo.pos}.` : "Đã lưu.");
    onBack();
  };

  const approve = async () => {
    if (missing.length) {
      toast.error(`Câu ${missing[0].pos} chưa có nhãn vi/en.`);
      return;
    }
    setApproving(true);
    if (!(await flush())) {
      setApproving(false);
      toast.error("Còn câu trống nội dung, sửa lại trước khi duyệt.");
      return;
    }
    await queueRef.current;
    try {
      await approveSourceVideoApi(video.sourceVideoId);
      onApproved();
    } catch (error) {
      setApproving(false);
      fail(error);
    }
  };


  // Mở 1 câu (cuộn tới, focus ô sửa câu để gõ / bấm Enter)
  const openRow = (id) => {
    setActive(id);
    requestAnimationFrame(() => {
      listRefs.current[id]?.scrollIntoView({ behavior: "smooth", block: "center" });
      activeRef.current?.querySelector("textarea")?.focus({ preventScroll: true });
    });
  };

  // Xong câu -> sang câu chưa duyệt kế tiếp
  const markDone = (r) => {
    if (!r.language) {
      toast.error(`Câu ${r.pos} chưa có nhãn vi/en.`);
      return;
    }
    if (!stripTags(r.tagged ?? r.text)) {
      toast.error(`Câu ${r.pos} chưa có nội dung.`);
      return;
    }
    setDone(r, true);
    const idx = rows.findIndex((x) => x.id === r.id);
    const next = rows.slice(idx + 1).find((x) => !x.done);
    if (next) {
      openRow(next.id);
      playRow(next);
    } else setActive(null);
  };

  return (
    <>
      <section className={`${card} p-4`}>
        <div className="flex flex-wrap items-center gap-3 mb-3">
          <button type="button" onClick={pauseAndBack} className="h-8 px-2.5 rounded-lg border border-[#E5E2D8] type-meta text-[#16171C] inline-flex items-center gap-1 cursor-pointer hover:bg-[#F7F5EF]">
            <ArrowLeft className="w-4 h-4" /> Danh sách video
          </button>
          <Stepper status="LabelInReview" />
        </div>
        <div className="flex flex-wrap items-start justify-between gap-2">
          <p className="min-w-0 type-label text-[#16171C] break-words">{video.title || `Video #${video.sourceVideoId}`}</p>
          <a href={video.youtubeUrl} target="_blank" rel="noopener noreferrer" className="type-meta inline-flex items-center gap-1 hover:underline shrink-0" style={{ color: ACCENT }}>
            Mở trên YouTube <ExternalLink className="w-3.5 h-3.5" />
          </a>
        </div>
        {video.audioUrl ? (
          <audio
            ref={fullAudioRef}
            src={video.audioUrl}
            controls
            preload="metadata"
            onPlay={() => {
              audioRef.current?.pause();
              stopAtRef.current = null;
              setPlaying(null);
            }}
            className="mt-3 h-11 w-full"
          />
        ) : (
          <p className="type-meta mt-2 text-[#9F2D2D]">Video chưa có file âm thanh.</p>
        )}
        {/* Player ẩn dùng cho nút nghe từng câu, cắt đúng mốc thời gian. */}
        {video.audioUrl ? (
          <audio ref={audioRef} src={video.audioUrl} preload="metadata" onTimeUpdate={onTimeUpdate} onPause={() => setPlaying(null)} className="hidden" />
        ) : (
          <p className="type-meta text-[#9F2D2D] mt-2">Video chưa có file âm thanh.</p>
        )}
      </section>

      <section className={card}>
        <div className="sticky -top-4 sm:-top-6 lg:-top-8 z-10 bg-white rounded-t-2xl border-b border-[#F0EEE6] px-4 pt-3 pb-2.5">
          <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
            <p className="type-label text-[#16171C]">Câu có nhãn</p>
            <p className="type-meta text-[#6E7078] tabular-nums"><span className="font-emphasis text-[#16171C]">{doneCount}</span>/{rows.length} đã duyệt · {percent}%</p>
            {missing.length > 0 && <p className="type-meta text-[#C0392B]">{missing.length} câu chưa có nhãn</p>}
          </div>
          <div className="mt-2 h-2 rounded-full bg-[#F0EEE6] overflow-hidden" role="progressbar" aria-valuemin={0} aria-valuemax={rows.length} aria-valuenow={doneCount} aria-label="Tiến độ duyệt nhãn">
            <div className="h-full rounded-full transition-all duration-300" style={{ width: `${percent}%`, background: ACCENT }} />
          </div>
        </div>

        <ul>
          {rows.map((r) => (
            <li key={r.id} ref={(el) => { listRefs.current[r.id] = el; }} className="border-t border-[#F0EEE6] first:border-t-0 scroll-mt-48">
              {r.id === active ? (
                <div ref={activeRef} tabIndex={-1} className="px-4 py-3 bg-[#FAF9F5] border-l-[3px] outline-none" style={{ borderLeftColor: ACCENT }}
                  onKeyDown={(e) => {
                    if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); markDone(r); }
                  }}>
                  <div className="flex flex-wrap items-center gap-2 mb-2">
                    <CheckDot done={r.done} />
                    <p className="type-label text-[#16171C]">Câu {r.pos}</p>
                    <p className="type-meta text-[#9A9CA3]">· {r.done ? "đã duyệt" : "đang duyệt"}</p>
                    <div className="ml-auto flex items-center gap-2">
                      <p className="type-caption text-[#9A9CA3] tabular-nums">{r.start} → {r.end}</p>
                      <button type="button" onClick={() => playRow(r)} disabled={!video.audioUrl} aria-label={`Nghe câu ${r.pos}`}
                        className="w-9 h-9 rounded-lg border border-[#E5E2D8] bg-white flex items-center justify-center cursor-pointer hover:bg-[#F0EEE6] disabled:opacity-40">
                        {playing === r.id ? <Pause className="w-4 h-4" style={{ color: ACCENT }} /> : <Play className="w-4 h-4" style={{ color: ACCENT }} />}
                      </button>
                    </div>
                  </div>
                  <div className="grid gap-3 md:grid-cols-2">
                    <div className="min-w-0 rounded-xl border border-[#E5E2D8] bg-white p-3">
                      <p className="type-caption mb-1.5 text-[#9A9CA3]">Transcript hiện tại</p>
                      <p className="type-body whitespace-pre-wrap break-words leading-relaxed text-[#16171C]">{r.text || "(chưa có nội dung)"}</p>
                    </div>
                    <div className="min-w-0 rounded-xl border border-[#E5E2D8] bg-white p-3">
                      <label className="type-caption mb-1.5 block text-[#9A9CA3]">Nhãn [vi] / [en]</label>
                      <AutoTextarea value={r.tagged ?? r.text} onChange={(e) => editTagged(r.id, e.target.value)} aria-label={`Câu gán nhãn ${r.pos}`}
                        className={`block w-full px-3 py-2 rounded-lg border bg-white font-mono text-[13px] leading-relaxed text-[#16171C] outline-none focus:border-[#9A9CA3] ${stripTags(r.tagged ?? r.text) ? "border-[#E5E2D8]" : "border-[#E8A5A5]"}`} />
                    </div>
                  </div>
                  <div className="flex flex-wrap items-center gap-3 mt-2">
                    {!r.language
                      ? <p className="type-meta text-[#C0392B] inline-flex items-center gap-1"><AlertCircle className="w-4 h-4" /> Câu chưa có nhãn vi/en</p>
                      : !stripTags(r.tagged ?? r.text)
                        ? <p className="type-meta text-[#C0392B] inline-flex items-center gap-1"><AlertCircle className="w-4 h-4" /> Chưa có nội dung</p>
                        : <p className="type-caption text-[#9A9CA3]">Sửa nhãn bằng [vi] / [en] trước từng đoạn · <kbd className="px-1 rounded border border-[#E5E2D8] bg-white">Enter</kbd> xong và sang câu sau</p>}
                    <div className="ml-auto flex items-center gap-2">
                      {r.done ? (
                        <button type="button" onClick={() => setDone(r, false)}
                          className="h-9 px-3 rounded-lg border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">
                          Bỏ đánh dấu
                        </button>
                      ) : (
                        <button type="button" onClick={() => markDone(r)} disabled={!r.language}
                          className="h-9 px-4 rounded-lg text-white type-button inline-flex items-center gap-1.5 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed" style={{ background: ACCENT }}>
                          <Check className="w-4 h-4" /> Xong câu
                        </button>
                      )}
                    </div>
                  </div>
                </div>
              ) : (
                <button type="button" onClick={() => openRow(r.id)}
                  className={`w-full grid grid-cols-[20px_36px_minmax(0,1fr)_auto] items-start gap-3 px-4 py-2 text-left hover:bg-[#FAF9F5] cursor-pointer group ${r.language ? "" : "bg-[#FDF5F5]"}`}>
                  <span className="pt-0.5"><CheckDot done={r.done} /></span>
                  <span className="type-meta text-[#9A9CA3] tabular-nums pt-0.5">{r.pos}</span>
                  <span className={`type-body leading-relaxed text-[#16171C] ${r.done ? "opacity-60" : ""}`}><TaggedText tagged={r.tagged} text={r.text} /></span>
                  <span className="type-caption text-[#9A9CA3] opacity-0 group-hover:opacity-100 pt-0.5">Sửa</span>
                </button>
              )}
            </li>
          ))}
          {rows.length === 0 && <li className="px-4 py-10 text-center type-meta text-[#9A9CA3]">Video chưa có câu nào.</li>}
        </ul>

        <div className="sticky -bottom-4 sm:-bottom-6 lg:-bottom-8 z-10 flex flex-wrap items-center justify-between gap-3 px-4 py-3 border-t border-[#E5E2D8] bg-[#FAF9F5] rounded-b-2xl">
          <p className="type-meta inline-flex items-center gap-1.5 text-[#6E7078]">
            {saving > 0 ? <Loader2 className="w-4 h-4 animate-spin" />
              : dirty ? <span className="w-2 h-2 rounded-full bg-[#E0A100]" />
                : <CheckCircle2 className="w-4 h-4" style={{ color: ACCENT }} />}
            {saving > 0 ? "Đang lưu..."
              : empty.length ? `${empty.length} câu trống nội dung`
                : missing.length ? `${missing.length} câu chưa có nhãn`
                  : dirty ? "Có thay đổi chưa lưu"
                    : savedAt ? `Tự lưu lúc ${whenText(savedAt)}` : "Chưa có thay đổi"}
          </p>
          <div className="flex items-center gap-2">
            <button type="button" onClick={pauseAndBack} disabled={approving}
              className="h-10 px-4 rounded-xl border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF] disabled:opacity-50">
              Lưu & tạm dừng
            </button>
            <button type="button" onClick={approve} disabled={approving || rows.length === 0}
              className="h-10 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 cursor-pointer tabular-nums disabled:opacity-50 disabled:cursor-not-allowed" style={{ background: ACCENT }}>
              {approving ? <Loader2 className="w-4 h-4 animate-spin" /> : <CheckCircle2 className="w-4 h-4" />} Duyệt video ({doneCount}/{rows.length})
            </button>
          </div>
        </div>
      </section>
    </>
  );
}
