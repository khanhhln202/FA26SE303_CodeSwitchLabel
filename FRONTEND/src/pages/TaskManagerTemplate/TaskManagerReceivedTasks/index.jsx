import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { toast } from "sonner";
import { AlertTriangle, CalendarPlus, Check, ChevronDown, Mic, PencilLine, RefreshCw, Search, ShieldCheck, Trash2, Users, X } from "lucide-react";
import Pagination from "../../../components/Pagination/Pagination";
import { DANGER, TASK_MANAGER_ACCENT } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { taskService } from "../../../services/taskService";
import { CARD, DeadlineCell, FilterDropdown, PeopleSection, POP_CSS, ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import RenameTaskDialog from "../../AdminTemplate/AdminAssignTasks/RenameTaskDialog";
import { DONE, REVIEW, STATUS, TYPE_ICON, TYPE_LABEL, VIDEO_STATUS, mmss, statusOf } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import ExtendDialog from "./ExtendDialog";
import SplitTaskDialog from "./SplitTaskDialog";
import VideoSplitDialog from "./VideoSplitDialog";

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
const dmy = (iso) => (iso ? iso.slice(0, 10).split("-").reverse().slice(0, 2).join("/") : "");
const dmyFull = (iso) => (iso ? iso.slice(0, 10).split("-").reverse().join("/") : "");
const sumOf = (people) => people.reduce((s, p) => s + (p.targetQty || 0), 0);

function getCurrentUserId() {
  try {
    const raw =
      localStorage.getItem("user") ||
      localStorage.getItem("currentUser") ||
      localStorage.getItem("authUser") ||
      sessionStorage.getItem("user") ||
      sessionStorage.getItem("currentUser");
    if (raw) {
      const parsed = JSON.parse(raw);
      const id = parsed?.userId ?? parsed?.id ?? parsed?.sub;
      if (id != null) return Number(id);
    }
    const token =
      localStorage.getItem("accessToken") ||
      localStorage.getItem("token") ||
      sessionStorage.getItem("accessToken") ||
      sessionStorage.getItem("token");
    if (token && token.split(".").length === 3) {
      const payload = JSON.parse(atob(token.split(".")[1].replace(/-/g, "+").replace(/_/g, "/")));
      const id =
        payload?.userId ??
        payload?.id ??
        payload?.nameid ??
        payload?.sub ??
        payload?.["http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier"];
      if (id != null && !Number.isNaN(Number(id))) return Number(id);
    }
  } catch {
    // ignore storage parse error
  }
  return null;
}

function isNeedsSplit(t) {
  const base = statusOf(t);
  if (base === "done" || base === "cancelled") return false;
  if (t.taskType === "Video") return !t.videos?.some((v) => v.reviewerId);
  const target = t.progress.targetQty;
  return Boolean(t.draft || sumOf(t.assignees) !== target || sumOf(t.reviewers) !== target);
}

const STATUS_DISPLAY = {
  needsSplit: {
    label: "Cần chia",
    dot: "#E0A43B",
    chip: "bg-[#FEF6E7] text-[#8B5E0F] dark:bg-[#332710] dark:text-[#F4C46A]",
  },
  inProgress: STATUS.inProgress,
  overdue: STATUS.overdue,
  done: STATUS.done,
  cancelled: STATUS.cancelled || {
    label: "Đã huỷ",
    dot: "#9A9CA3",
    chip: "bg-[#F0EEE7] text-[#6E7078] dark:bg-gray-800 dark:text-gray-400",
  },
};

// Cùng một kiểu hiển thị cho mọi dòng: số speaker · số reviewer
function TeamCell({ t }) {
  if (!t.assignees.length && !t.reviewers.length) return <span className="text-[#9A9CA3]">Chưa có ai</span>;
  const spCount = t.assignees.length;
  const rvCount = t.reviewers.length;
  const spLabel = `${spCount} speaker${spCount > 1 ? "s" : ""}`;
  const rvLabel = `${rvCount} reviewer${rvCount > 1 ? "s" : ""}`;
  if (t.taskType === "Video") {
    return (
      <span className="whitespace-nowrap text-[#4A4C53] dark:text-gray-300">
        {rvLabel}
      </span>
    );
  }
  return (
    <span className="whitespace-nowrap text-[#4A4C53] dark:text-gray-300">
      {spLabel}{rvCount > 0 ? ` · ${rvLabel}` : ""}
    </span>
  );
}

// Danh sách video của task video (phần mở rộng): ai duyệt + trạng thái
function VideoSection({ videos, reviewersPool = [] }) {
  const nameOf = (id, fallback) => reviewersPool.find((u) => u.userId === id)?.fullName || fallback || "Chưa giao";
  return (
    <div className="min-w-0 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] px-3.5 py-3">
      <div className="flex items-center justify-between gap-2">
        <p className="type-meta font-label text-[#16171C] dark:text-gray-100 inline-flex items-center gap-1.5">
          <TYPE_ICON.Video.Icon className="w-3.5 h-3.5 text-[#3C3489] dark:text-[#B7B2F2]" /> Video hội thoại
        </p>
        <p className="type-caption text-[#9A9CA3]">
          {videos.length} video · {videos.reduce((s, v) => s + (v.sentenceCount || 0), 0)} câu
        </p>
      </div>
      <div className="mt-2.5 space-y-2">
        {videos.map((v) => {
          const reviewerLabel = nameOf(v.reviewerId, v.reviewerName);
          return (
            <div key={v.sourceVideoId} className="grid grid-cols-[minmax(0,1fr)_auto_auto_auto_auto] items-center gap-3 type-meta">
              <span className="truncate text-[#16171C] dark:text-gray-200" title={v.title}>{v.title}</span>
              <span className="tabular-nums text-right text-[#6E7078] whitespace-nowrap">{v.sentenceCount} câu</span>
              <span className="tabular-nums text-right text-[#9A9CA3] whitespace-nowrap">{mmss(v.durationSec)}</span>
              <span className="text-[#6E7078] dark:text-gray-400 whitespace-nowrap" title={reviewerLabel}>{reviewerLabel}</span>
              <span className={`justify-self-end px-1.5 py-px rounded type-caption whitespace-nowrap ${VIDEO_STATUS[v.status]?.cls}`}>{VIDEO_STATUS[v.status]?.label}</span>
            </div>
          );
        })}
      </div>
    </div>
  );
}

// Nút phụ (viền) dùng trong phần mở rộng
const GHOST_BTN =
  "h-8 px-3 rounded-lg border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] type-button text-[#4A4C53] dark:text-gray-200 inline-flex items-center gap-1.5 hover:border-[#15803D] hover:text-[#15803D] cursor-pointer transition-colors";

// Đồng bộ chia đều tổng mục tiêu của đợt cho tất cả nhiệm vụ thuộc đợt đó (cộng dư cho task đầu tiên)
async function rebalanceWaveTaskTargets(waveId, waveTargetQty) {
  const wId = Number(waveId);
  if (!wId) return;

  const tasksRes = await taskService.getTasks({ page: 1, pageSize: 500 }).catch(() => ({ items: [] }));
  const rawTasks = tasksRes?.items || tasksRes || [];
  const waveTasks = rawTasks
    .filter((t) => Number(t.waveId) === wId && t.status !== "Cancelled" && t.taskType !== "Review")
    .sort((a, b) => Number(a.taskId || a.id) - Number(b.taskId || b.id));
  const reviewTasks = rawTasks.filter((t) => Number(t.waveId) === wId && t.status !== "Cancelled" && t.taskType === "Review");

  if (waveTasks.length === 0) return;

  const totalBatchTarget = Number(waveTargetQty || 2000);
  const baseTaskTarget = Math.floor(totalBatchTarget / waveTasks.length);
  const remainder = totalBatchTarget % waveTasks.length;

  await Promise.all(
    waveTasks.map(async (t, taskIndex) => {
      const tId = Number(t.taskId || t.id);
      const newTaskTarget = taskIndex === 0 ? baseTaskTarget + remainder : baseTaskTarget;
      const currentTarget = Number(t.progress?.targetQty ?? t.targetQty ?? 0);

      if (currentTarget !== newTaskTarget) {
        await taskService.updateTask(tId, { targetQty: newTaskTarget }).catch((err) => console.warn(err));
      }

      const assignees = (t.assignees || []).filter((a) => String(a.role || "").toLowerCase() !== "taskmanager");
      if (assignees.length > 0 && typeof taskService.setAssignments === "function") {
        const baseUserTarget = Math.floor(newTaskTarget / assignees.length);
        const userRemainder = newTaskTarget % assignees.length;
        const assignmentsPayload = assignees.map((a, idx) => ({
          userId: Number(a.userId),
          targetQty: idx === 0 ? baseUserTarget + userRemainder : baseUserTarget,
        }));
        await taskService.setAssignments(tId, { assignments: assignmentsPayload }).catch((err) => console.warn(err));
      }

      const pairedRev = reviewTasks.find(
        (rt) => Number(rt.recordingTaskId) === tId || Number(rt.contributionTaskId) === tId
      );
      if (pairedRev) {
        const revTaskId = Number(pairedRev.taskId || pairedRev.id);
        await taskService.updateTask(revTaskId, { targetQty: newTaskTarget }).catch((err) => console.warn(err));
        const revAssignees = (pairedRev.assignees || []).filter(
          (a) => String(a.role || "").toLowerCase() !== "taskmanager"
        );
        if (revAssignees.length > 0) {
          const baseRevTarget = Math.floor(newTaskTarget / revAssignees.length);
          const revRemainder = newTaskTarget % revAssignees.length;
          const revAssignmentsPayload = revAssignees.map((a, idx) => ({
            userId: Number(a.userId),
            targetQty: idx === 0 ? baseRevTarget + revRemainder : baseRevTarget,
          }));
          await taskService.setAssignments(revTaskId, { assignments: revAssignmentsPayload }).catch((err) => console.warn(err));
        }
      }
    })
  );
}

function computeSpeakerFromDetail(people, detail) {
  if (!people?.length) return [];
  const items = detail?.items || [];
  const totalDone = detail?.summary?.progress?.done ?? 0;

  const doneByUser = new Map();
  let matchedDone = 0;

  for (const it of items) {
    const uid = it.assigneeUserId ?? it.speakerUserId ?? it.userId;
    if (uid == null) continue;
    const st = String(it.status || "").toLowerCase();
    const isDone = ["completed", "approved", "recorded", "done", "accepted"].includes(st);
    if (isDone) {
      doneByUser.set(uid, (doneByUser.get(uid) || 0) + 1);
      matchedDone += 1;
    }
  }

  if (matchedDone > 0) {
    return people.map((p) => ({
      ...p,
      done: doneByUser.get(p.userId) ?? 0,
    }));
  }

  if (totalDone === 0) return people;
  const totalTarget = people.reduce((s, p) => s + (p.targetQty || 0), 0);
  let remDone = totalDone;

  return people.map((p, idx) => {
    const isLast = idx === people.length - 1;
    const ratio = totalTarget > 0 ? (p.targetQty || 0) / totalTarget : 1 / people.length;
    const d = isLast ? remDone : Math.min(remDone, Math.round(totalDone * ratio));
    remDone = Math.max(0, remDone - d);
    return { ...p, done: d };
  });
}

function computeReviewerFromRecordings(reviewers, recordings, scriptIdsSet, waveId, fallbackDone = 0) {
  if (!reviewers?.length) return [];

  const reviewedByUser = new Map();
  const failedByUser = new Map();
  let matchedDone = 0;

  for (const r of recordings) {
    const matchScript = scriptIdsSet.size > 0 && r.scriptId != null && scriptIdsSet.has(r.scriptId);
    const matchWave = waveId != null && (r.waveId === waveId || r.taskWaveId === waveId);
    if (!matchScript && !matchWave) continue;

    const st = String(r.status || "").toLowerCase();
    const revId = r.reviewedByUserId ?? r.reviewerUserId ?? r.reviewerId ?? r.reviewedBy?.userId ?? r.updatedByUserId;
    if (st === "approved" || st === "rejected" || st === "completed" || st === "reviewed") {
      matchedDone += 1;
      if (revId != null) {
        reviewedByUser.set(revId, (reviewedByUser.get(revId) || 0) + 1);
        if (st === "rejected") {
          failedByUser.set(revId, (failedByUser.get(revId) || 0) + 1);
        }
      }
    }
  }

  const hasPerReviewerCount = reviewedByUser.size > 0;
  const totalDone = hasPerReviewerCount ? matchedDone : Math.max(matchedDone, fallbackDone);
  const totalTarget = reviewers.reduce((s, p) => s + (p.targetQty || 0), 0);
  let remDone = totalDone;

  return reviewers.map((p, idx) => {
    const isLast = idx === reviewers.length - 1;
    const ratio = totalTarget > 0 ? (p.targetQty || 0) / totalTarget : 1 / reviewers.length;
    const done = hasPerReviewerCount
      ? (reviewedByUser.get(p.userId) ?? 0)
      : (totalDone > 0 ? (isLast ? remDone : Math.min(remDone, Math.round(totalDone * ratio))) : 0);
    remDone = Math.max(0, remDone - done);

    return {
      ...p,
      done,
      failed: failedByUser.get(p.userId) ?? 0,
    };
  });
}

// Map TaskVideoDto từ BE (GET /api/tasks/{id}/videos) sang định dạng UI VIDEO_STATUS
function mapBackendVideoStatus(rawStatus) {
  const st = String(rawStatus || "");
  if (st === "Reviewed" || st === "Approved") return "Approved";
  if (st === "InReview" || st === "TranscriptApproved") return "InReview";
  return "ReadyForReview";
}

function normalizeTaskVideos(rawVideos = []) {
  return rawVideos
    .filter((v) => v.status !== "Reassigned" && v.status !== "Cancelled")
    .map((v, idx) => {
      const durationSec = Number(v.durationSec ?? v.duration ?? 0);
      const sentenceCount = Number(v.segmentCount ?? v.sentenceCount ?? v.scriptCount ?? (durationSec > 0 ? Math.round(durationSec / 13) : 0));
      const reviewerId = v.transcriptReviewerUserId ?? v.reviewerUserId ?? v.reviewerId ?? v.labelsReviewerUserId ?? null;
      const reviewerName = v.transcriptReviewerName ?? v.reviewerName ?? v.labelsReviewerName ?? null;
      return {
        ...v,
        sourceVideoId: Number(v.sourceVideoId ?? v.videoId ?? v.id ?? idx + 1),
        title: v.title || v.videoTitle || v.name || `Video #${v.sourceVideoId ?? v.videoId ?? v.id ?? idx + 1}`,
        durationSec,
        sentenceCount,
        reviewerId: reviewerId != null ? Number(reviewerId) : null,
        reviewerName,
        status: mapBackendVideoStatus(v.status),
      };
    });
}

function buildVideoReviewersFromVideos(videos, reviewersPool) {
  const map = new Map();
  for (const v of videos) {
    if (v.reviewerId == null) continue;
    const prev = map.get(v.reviewerId) || {
      userId: v.reviewerId,
      fullName: reviewersPool.find((u) => u.userId === v.reviewerId)?.fullName || v.reviewerName || `Reviewer #${v.reviewerId}`,
      targetQty: 0,
      done: 0,
    };
    prev.targetQty += 1;
    if (v.status === "Approved") prev.done += 1;
    map.set(v.reviewerId, prev);
  }
  return [...map.values()];
}

export default function TaskManagerReceivedTasks() {
  const [tasks, setTasks] = useState([]);
  const [speakersPool, setSpeakersPool] = useState([]);
  const [reviewersPool, setReviewersPool] = useState([]);
  const [topics, setTopics] = useState([]);
  const [statusFilter, setStatusFilter] = useState("all");
  const [typeFilter, setTypeFilter] = useState("all");
  const [query, setQuery] = useState("");
  const [openId, setOpenId] = useState(null);
  const [splitting, setSplitting] = useState(null);
  const [extending, setExtending] = useState(null);
  const [renaming, setRenaming] = useState(null);
  const [deletingTask, setDeletingTask] = useState(null);
  const [deletingLoading, setDeletingLoading] = useState(false);
  const [statusDialogTask, setStatusDialogTask] = useState(null);
  const [nextStatus, setNextStatus] = useState("Completed");
  const [statusUpdating, setStatusUpdating] = useState(false);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const loadedDetailsRef = useRef(new Set());

  const loadAll = useCallback(async () => {
    try {
      const [tasksRes, wavesRes, speakersRes, reviewersRes, assignableReviewersRes, topicsRes] = await Promise.all([
        taskService.getTasks({ page: 1, pageSize: 200 }),
        taskService.getWaves({ page: 1, pageSize: 200 }),
        adminService.getUsers({ role: "Speaker", status: "Active", page: 1, pageSize: 200 }),
        adminService.getUsers({ role: "Reviewer", status: "Active", page: 1, pageSize: 200 }),
        taskService.getAssignableUsers("Review").catch(() => []),
        adminService.getTopics().catch(() => []),
      ]);

      loadedDetailsRef.current.clear();

      const rawTasks = tasksRes?.items || tasksRes || [];
      const rawWaves = wavesRes?.items || wavesRes || [];
      const sortedWaves = [...rawWaves].sort((a, b) => Number(a.waveId || a.id) - Number(b.waveId || b.id));
      const waveNumberMap = new Map(sortedWaves.map((w, idx) => [Number(w.waveId || w.id), idx + 1]));
      const waveMap = new Map(sortedWaves.map((w) => [Number(w.waveId || w.id), w]));

      const activeSpeakers = (speakersRes?.items || speakersRes || []).map((u) => ({
        userId: Number(u.userId),
        fullName: u.fullName,
      }));
      const assignableRevMap = new Map(
        (Array.isArray(assignableReviewersRes) ? assignableReviewersRes : []).map((u) => [Number(u.userId), u])
      );
      const activeReviewers = (reviewersRes?.items || reviewersRes || []).map((u) => {
        const info = assignableRevMap.get(Number(u.userId));
        return {
          userId: Number(u.userId),
          fullName: u.fullName,
          otherLoad: Number(info?.activeVideoCount ?? info?.activeTaskCount ?? 0),
        };
      });
      const activeTopics = (Array.isArray(topicsRes) ? topicsRes : topicsRes?.items || []).filter((t) => t.isActive !== false);

      setSpeakersPool(activeSpeakers);
      setReviewersPool(activeReviewers);
      setTopics(activeTopics);

      const meId = getCurrentUserId();

      // Gom các task Review ghép cặp theo recordingTaskId / contributionTaskId (kèm fallback theo waveId + tên)
      const reviewTasksAll = rawTasks
        .filter((t) => t.taskType === "Review" && t.status !== "Cancelled")
        .sort((a, b) => Number(b.taskId) - Number(a.taskId));
      const pairedReviewByParentId = new Map();
      for (const rt of reviewTasksAll) {
        if (rt.recordingTaskId != null && !pairedReviewByParentId.has(Number(rt.recordingTaskId))) {
          pairedReviewByParentId.set(Number(rt.recordingTaskId), rt);
        }
        if (rt.contributionTaskId != null && !pairedReviewByParentId.has(Number(rt.contributionTaskId))) {
          pairedReviewByParentId.set(Number(rt.contributionTaskId), rt);
        }
      }

      const visibleTasks = rawTasks.filter(
        (t) =>
          t.taskType !== "Review" &&
          ((t.waveId != null && (t.waveName || waveMap.get(Number(t.waveId))?.waveName)) ||
            (t.waveId == null && (t.taskType === "Contribution" || t.taskType === "Video")))
      );
      const myTasks =
        meId != null
          ? visibleTasks.filter((t) => {
              const wave = t.waveId != null ? waveMap.get(Number(t.waveId)) : null;
              const tmAssignee = (t.assignees || []).find(
                (a) => String(a.role || "").toLowerCase() === "taskmanager"
              );
              const mgrId =
                t.managerId ??
                tmAssignee?.userId ??
                wave?.assignedToUserId ??
                wave?.managerId ??
                wave?.ownerUserId ??
                t.assignedToUserId;
              return mgrId == null || Number(mgrId) === meId;
            })
          : visibleTasks;

      const finalSource = myTasks.length > 0 ? myTasks : visibleTasks;

      // Nạp sẵn danh sách video cho các task Video qua GET /api/tasks/{id}/videos
      const videoTasks = finalSource.filter((t) => t.taskType === "Video");
      const videoEntries = await Promise.all(
        videoTasks.map(async (vt) => {
          try {
            const list = await taskService.getTaskVideos(vt.taskId);
            return [Number(vt.taskId), normalizeTaskVideos(Array.isArray(list) ? list : [])];
          } catch {
            return [Number(vt.taskId), []];
          }
        })
      );
      const videosByTaskId = new Map(videoEntries);

      const mapped = finalSource
        .map((t) => {
          const hasWave = t.waveId != null;
          const wId = hasWave ? Number(t.waveId) : null;
          const wave = hasWave ? waveMap.get(wId) || null : null;
          const isVideoTask = t.taskType === "Video";
          const taskTitle = t.description || t.waveName || `Task #${t.taskId}`;

          const pairedReviewTask = !isVideoTask
            ? (pairedReviewByParentId.get(Number(t.taskId)) ||
               reviewTasksAll.find(
                 (rt) =>
                   Number(rt.waveId ?? 0) === Number(wId ?? 0) &&
                   String(rt.description || "").trim() === `Duyệt · ${taskTitle}`.trim()
               ) ||
               null)
            : null;

          const rawPeople = (t.assignees || [])
            .filter((a) => String(a.role || "").toLowerCase() !== "taskmanager")
            .map((a) => ({
              userId: Number(a.userId),
              fullName: a.fullName,
              role: a.role,
              targetQty: a.targetQty ?? 0,
              done: a.done ?? 0,
              failed: a.failed ?? 0,
            }));

          const pairedReviewPeople = (pairedReviewTask?.assignees || [])
            .filter((a) => String(a.role || "").toLowerCase() !== "taskmanager")
            .map((a) => ({
              userId: Number(a.userId),
              fullName: a.fullName,
              targetQty: a.targetQty ?? 0,
              done: a.done ?? 0,
              failed: a.failed ?? 0,
            }));

          const rawReviewers = (t.reviewers || []).map((r) => ({
            userId: Number(r.userId),
            fullName: r.fullName,
            targetQty: r.targetQty ?? 0,
            done: r.done ?? 0,
            failed: r.failed ?? 0,
          }));

          const videos = isVideoTask
            ? (videosByTaskId.get(Number(t.taskId)) || normalizeTaskVideos(t.videos || t.sourceVideos || []))
            : [];

          const assignees = isVideoTask
            ? []
            : rawPeople.filter((p) => String(p.role || "").toLowerCase() !== "reviewer");

          const reviewers = isVideoTask
            ? (videos.length > 0 ? buildVideoReviewersFromVideos(videos, activeReviewers) : (rawReviewers.length > 0 ? rawReviewers : rawPeople))
            : (pairedReviewPeople.length > 0
                ? pairedReviewPeople
                : rawReviewers.length > 0
                  ? rawReviewers
                  : rawPeople.filter((p) => String(p.role || "").toLowerCase() === "reviewer"));

          const targetQty = isVideoTask
            ? (videos.length || t.progress?.targetQty || 0)
            : (t.progress?.targetQty ?? 0);
          const done = isVideoTask && videos.length > 0
            ? videos.filter((v) => v.status === "Approved").length
            : (t.progress?.done ?? 0);
          const rawSubmitted = isVideoTask && videos.length > 0
            ? videos.filter((v) => v.status === "Approved" || v.status === "InReview").length
            : (t.progress?.submitted ?? t.progress?.pending ?? t.progress?.recorded ?? done);
          const submitted = Math.max(done, Number(rawSubmitted) || 0);

          return {
            taskId: t.taskId,
            reviewTaskId: pairedReviewTask ? Number(pairedReviewTask.taskId) : null,
            taskName: taskTitle,
            taskType: t.taskType,
            batchId: wId,
            waveNumber: hasWave ? (waveNumberMap.get(wId) ?? null) : null,
            batchName: hasWave ? (t.waveName || wave?.waveName || null) : null,
            batchTargetQty: hasWave ? Number(wave?.targetQty ?? 2000) : 0,
            batchStartDate: hasWave ? (wave?.startDate || wave?.createdAt || "").slice(0, 10) : "",
            batchEndDate: hasWave ? (wave?.endDate || wave?.deadline || "").slice(0, 10) : "",
            domain: t.domain,
            status: t.status,
            isNew: isVideoTask
              ? (videos.length > 0 ? !videos.some((v) => v.reviewerId) : reviewers.length === 0) && t.status !== "Completed" && t.status !== "Cancelled"
              : assignees.length === 0 && reviewers.length === 0 && t.status !== "Completed" && t.status !== "Cancelled",
            assignedAt: (t.createdAt || "").slice(0, 10),
            startDate: (wave?.startDate || t.createdAt || "").slice(0, 10),
            deadline: (t.deadline || "").slice(0, 10),
            completedAt: t.completedAt ? t.completedAt.slice(0, 10) : null,
            progress: { targetQty, done, submitted },
            videos,
            assignees,
            reviewers,
          };
        })
        .sort((a, b) => {
          const wa = a.waveNumber ?? a.batchId ?? Number.MAX_SAFE_INTEGER;
          const wb = b.waveNumber ?? b.batchId ?? Number.MAX_SAFE_INTEGER;
          if (wa !== wb) return wa - wb;
          return Number(a.taskId) - Number(b.taskId);
        });

      setTasks(mapped);
    } catch (err) {
      toast.error(err?.response?.data?.title || "Không tải được danh sách nhiệm vụ.");
    }
  }, []);

  useEffect(() => {
    loadAll();
  }, [loadAll]);

  const handleExpandTask = useCallback(async (task) => {
    if (!task || loadedDetailsRef.current.has(task.taskId)) return;
    loadedDetailsRef.current.add(task.taskId);

    try {
      if (task.taskType === "Video") {
        const rawVideos = await taskService.getTaskVideos(task.taskId);
        const nextVideos = normalizeTaskVideos(Array.isArray(rawVideos) ? rawVideos : []);
        const nextReviewers = buildVideoReviewersFromVideos(nextVideos, reviewersPool);
        const doneCount = nextVideos.filter((v) => v.status === "Approved").length;
        const submittedCount = nextVideos.filter((v) => v.status === "Approved" || v.status === "InReview").length;
        setTasks((prev) =>
          prev.map((item) =>
            item.taskId === task.taskId
              ? {
                  ...item,
                  videos: nextVideos,
                  reviewers: nextReviewers,
                  progress: nextVideos.length > 0
                    ? { targetQty: nextVideos.length, done: doneCount, submitted: submittedCount }
                    : item.progress,
                }
              : item
          )
        );
        return;
      }

      const fetchRecordings =
        adminService.getRecordings || adminService.getAudioRecords || (() => Promise.resolve([]));

      const [detail, recordingsRes] = await Promise.all([
        taskService.getTaskById(task.taskId),
        task.reviewers?.length > 0
          ? fetchRecordings({ waveId: task.batchId || undefined, page: 1, pageSize: 2000 }).catch(() => [])
          : Promise.resolve([]),
      ]);

      const rawRecordings = recordingsRes?.items || recordingsRes || [];
      const itemsList = detail?.items || [];
      const scriptIdsSet = new Set(
        itemsList
          .map((it) => it.scriptId)
          .filter((id) => id != null)
      );

      const submittedFromItems = itemsList.filter((it) => {
        const st = String(it.status || "").toLowerCase();
        return ["completed", "approved", "recorded", "done", "accepted", "submitted", "pendingreview", "pending_review", "inreview", "in_review"].includes(st);
      }).length;

      setTasks((prev) =>
        prev.map((item) => {
          if (item.taskId !== task.taskId) return item;
          const summaryProg = detail?.summary?.progress || {};
          const nextDone = summaryProg.done ?? item.progress?.done ?? 0;
          const nextSubmitted = Math.max(
            nextDone,
            summaryProg.submitted ?? summaryProg.pending ?? submittedFromItems,
            item.progress?.submitted ?? 0
          );
          return {
            ...item,
            progress: {
              ...item.progress,
              done: nextDone,
              submitted: nextSubmitted,
            },
            assignees: computeSpeakerFromDetail(item.assignees, detail),
            reviewers: computeReviewerFromRecordings(
              item.reviewers,
              rawRecordings,
              scriptIdsSet,
              item.batchId,
              nextDone
            ),
          };
        })
      );
    } catch {
      loadedDetailsRef.current.delete(task.taskId);
    }
  }, [reviewersPool]);

  const filterBy = (setter) => (v) => {
    setter(v);
    setPage(1);
  };

  const withView = useMemo(
    () =>
      tasks.map((t) => {
        const base = statusOf(t);
        const unassigned = !t.assignees.length && !t.reviewers.length;
        const view = base !== "done" && base !== "cancelled" && unassigned ? "needsSplit" : base;
        return {
          ...t,
          baseStatus: base,
          view,
          needsSplit: isNeedsSplit(t),
        };
      }),
    [tasks]
  );
  const count = (key) => withView.filter((t) => t.view === key).length;

  const rows = withView.filter((t) => {
    if (statusFilter !== "all" && t.view !== statusFilter) return false;
    if (typeFilter !== "all" && t.taskType !== typeFilter) return false;
    const q = query.trim().toLowerCase();
    if (!q) return true;
    return [
      `t-${t.taskId}`,
      t.waveNumber != null ? `đợt ${t.waveNumber}` : "",
      t.taskName,
      t.batchName || "",
    ].some((v) => v.toLowerCase().includes(q));
  });
  const totalPages = Math.max(1, Math.ceil(rows.length / pageSize));
  const current = Math.min(page, totalPages);
  const pageRows = rows.slice((current - 1) * pageSize, current * pageSize);

  const statusOptions = [
    { value: "all", label: "Tất cả", count: withView.length },
    { value: "needsSplit", label: "Cần chia", dot: "#E0A43B", count: count("needsSplit") },
    { value: "inProgress", label: STATUS.inProgress.label, dot: STATUS.inProgress.dot, count: count("inProgress") },
    { value: "done", label: STATUS.done.label, dot: STATUS.done.dot, count: count("done") },
    { value: "cancelled", label: STATUS_DISPLAY.cancelled.label, dot: STATUS_DISPLAY.cancelled.dot, count: count("cancelled") },
  ];
  const typeOptions = [
    { value: "all", label: "Tất cả" },
    { value: "Recording", label: TYPE_LABEL.Recording, count: withView.filter((t) => t.taskType === "Recording").length },
    { value: "Contribution", label: TYPE_LABEL.Contribution, count: withView.filter((t) => t.taskType === "Contribution").length },
    { value: "Video", label: TYPE_LABEL.Video, count: withView.filter((t) => t.taskType === "Video").length },
  ];

  // Số video chưa duyệt xong mỗi reviewer đang giữ ở các task video khác
  const workloadExcept = (taskId) => {
    const load = Object.fromEntries(reviewersPool.map((u) => [u.userId, u.otherLoad || 0]));
    tasks
      .filter((t) => t.taskType === "Video" && t.taskId !== taskId)
      .flatMap((t) => t.videos || [])
      .filter((v) => v.reviewerId && v.status !== "Approved")
      .forEach((v) => {
        load[v.reviewerId] = (load[v.reviewerId] || 0) + 1;
      });
    return load;
  };

  // Nối API PUT /api/tasks/{id}/videos (cho Video) & tách 2 task Speaker / Review (cho Recording/Contribution)
  const handleSave = async (taskId, changes) => {
    try {
      const targetTask = tasks.find((t) => t.taskId === taskId);
      if (targetTask?.taskType === "Video") {
        // BE SetTaskVideos: gửi đủ toàn bộ video của task (video chưa giao thì reviewerId: null)
        const videoPayload = (changes.videos || []).map((v) => {
          const revId = v.reviewerId != null ? Number(v.reviewerId) : null;
          return {
            sourceVideoId: Number(v.sourceVideoId),
            reviewerId: revId,
            transcriptReviewerUserId: revId,
            labelsReviewerUserId: revId,
          };
        });
        await taskService.setTaskVideos(taskId, videoPayload);
      } else {
        const { assignees = [], reviewers = [] } = changes;
        const speakerAssignments = assignees.map((p) => ({
          userId: Number(p.userId),
          targetQty: Number(p.targetQty) > 0 ? Number(p.targetQty) : null,
        }));
        const reviewerAssignments = reviewers.map((p) => ({
          userId: Number(p.userId),
          targetQty: Number(p.targetQty) > 0 ? Number(p.targetQty) : null,
        }));

        // 1. Lưu quota cho Speaker trên task Recording / Contribution gốc
        await taskService.setAssignments(taskId, { assignments: speakerAssignments });

        // 2. Lưu quota cho Reviewer trên task Review ghép cặp (hoặc tạo mới task Review liên kết với task này)
        if (reviewerAssignments.length > 0) {
          let reviewTaskId = targetTask?.reviewTaskId;
          if (!reviewTaskId) {
            const createdReview = await taskService.createTask({
              taskType: "Review",
              targetQty: targetTask.progress.targetQty,
              domain: targetTask.domain,
              waveId: targetTask.batchId ?? null,
              deadline: `${targetTask.deadline}T23:59:59+07:00`,
              description: `Duyệt · ${targetTask.taskName}`,
              ...(targetTask.taskType === "Recording"
                ? { recordingTaskId: Number(taskId) }
                : { contributionTaskId: Number(taskId) }),
            });
            reviewTaskId = createdReview?.summary?.taskId ?? createdReview?.taskId;
          }
          if (reviewTaskId) {
            // Xóa phân công cũ trước để BE cho phép cập nhật lại targetQty của task Review
            await taskService.setAssignments(reviewTaskId, { assignments: [] }).catch(() => {});
            await taskService.updateTask(reviewTaskId, {
              targetQty: Number(targetTask.progress.targetQty),
            });
            await taskService.setAssignments(reviewTaskId, { assignments: reviewerAssignments });
          }
        }
      }
      setSplitting(null);
      await loadAll();
      toast.success("Đã chia việc cho đội thành công.");
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Chia việc thất bại.");
    }
  };

  // Nối API PATCH /api/tasks/{id} với { deadline }
  const handleExtend = async (ext) => {
    try {
      await taskService.updateTask(ext.taskId, { deadline: `${ext.deadline}T23:59:59+07:00` });
      setExtending(null);
      await loadAll();
      toast.success(`Đã gia hạn đến ${dmy(ext.deadline)}.`);
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Gia hạn thất bại.");
    }
  };

  const handleRenameTask = async (task, newName) => {
    const trimmedTitle = (newName || "").trim();
    if (!trimmedTitle) {
      toast.error("Tên nhiệm vụ không được để trống!");
      return false;
    }

    try {
      await taskService.updateTask(task.taskId, {
        description: trimmedTitle,
        title: trimmedTitle,
      });

      await loadAll();
      toast.success("Đã đổi tên task thành công!");
      return true;
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Đổi tên task thất bại!");
      return false;
    }
  };

  const handleConfirmDeleteTask = async () => {
    if (!deletingTask || deletingLoading) return;
    setDeletingLoading(true);
    try {
      if (deletingTask.batchId) {
        await taskService.deleteTaskFromWave(deletingTask.batchId, deletingTask.taskId);
        await rebalanceWaveTaskTargets(deletingTask.batchId, deletingTask.batchTargetQty || 2000);
      } else {
        await taskService.deleteTask(deletingTask.taskId);
      }
      setDeletingTask(null);
      await loadAll();
      toast.success("Đã xóa nhiệm vụ thành công!");
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Xóa nhiệm vụ thất bại!");
    } finally {
      setDeletingLoading(false);
    }
  };

  const openStatusDialog = (task) => {
    setStatusDialogTask(task);
    setNextStatus(task.baseStatus === "done" ? "InProgress" : "Completed");
  };

  const handleConfirmChangeStatus = async () => {
    if (!statusDialogTask || statusUpdating) return;
    if (statusDialogTask.baseStatus === "overdue") {
      toast.error("Nhiệm vụ đang trễ hạn. Vui lòng gia hạn sang Đang làm trước khi đổi trạng thái.");
      return;
    }
    if (statusDialogTask.baseStatus === "cancelled") {
      toast.error("Nhiệm vụ đã huỷ, không thể đổi trạng thái.");
      return;
    }

    setStatusUpdating(true);
    try {
      if (nextStatus === "Cancelled" && typeof taskService.cancelTask === "function") {
        await taskService.cancelTask(statusDialogTask.taskId);
      } else {
        await taskService.updateTask(statusDialogTask.taskId, { status: nextStatus });
      }
      setStatusDialogTask(null);
      await loadAll();
      const label =
        nextStatus === "Completed"
          ? "Hoàn thành"
          : nextStatus === "InProgress"
            ? "Đang làm"
            : "Đã huỷ";
      toast.success(`Đã cập nhật trạng thái sang "${label}".`);
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Cập nhật trạng thái thất bại!");
    } finally {
      setStatusUpdating(false);
    }
  };

  return (
    <div className="w-full h-full min-h-0 flex flex-col gap-3 text-left font-sans p-1">
      <style>{POP_CSS}</style>
      <div className={`${CARD} flex-1 min-h-0 flex flex-col overflow-hidden`}>
        <div className="shrink-0 px-4 py-3 flex flex-wrap items-center gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
          <FilterDropdown label="Trạng thái" value={statusFilter} options={statusOptions} onChange={filterBy(setStatusFilter)} accent={TASK_MANAGER_ACCENT} />
          <FilterDropdown label="Loại" value={typeFilter} options={typeOptions} onChange={filterBy(setTypeFilter)} accent={TASK_MANAGER_ACCENT} />
          <div className="flex-1" />
          <label className="relative block w-64 max-w-full">
            <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-[#9A9CA3]" />
            <input
              value={query}
              onChange={(e) => filterBy(setQuery)(e.target.value)}
              placeholder="Tìm nhiệm vụ hoặc đợt"
              className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.12)]"
            />
          </label>
        </div>

        <div className="flex-1 min-h-0 overflow-auto">
          {/* Trang đủ hàng thì bảng cao full khung -> các hàng giãn đều, giống trang Giao task của admin */}
          <table className={`w-full min-w-[1040px] table-fixed text-left border-collapse type-ui ${pageRows.length === pageSize ? "h-full" : ""}`}>
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label whitespace-nowrap text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800">
                <th scope="col" className="pl-4 pr-1 py-2 font-label w-[52px] text-center">STT</th>
                <th className="px-2 py-2 font-label w-[22%]">Nhiệm vụ</th>
                <th className="px-2 py-2 font-label w-[24%]">Đợt</th>
                <th className="px-2 py-2 font-label w-[15%]">Phân công</th>
                <th className="px-2 py-2 font-label w-[18%]">Tiến độ</th>
                <th className="px-2 py-2 font-label w-[16%]">Thời gian</th>
                <th className="pl-3 pr-2 py-2 font-label w-[124px]">Trạng thái</th>
                <th className="pr-4 py-2 w-[36px]" aria-label="Mở rộng" />
              </tr>
            </thead>
            <tbody>
              {pageRows.map((t, index) => {
                const open = openId === t.taskId;
                const { targetQty, done, submitted = done } = t.progress;
                const pending = Math.max(0, submitted - done);
                const pct = targetQty ? Math.min(100, Math.round((done / targetQty) * 100)) : 0;
                const isVideo = t.taskType === "Video";
                const unit = isVideo ? (targetQty >= 2 ? "videos" : "video") : "câu";
                const { Icon: TypeIcon, cls: typeCls } = TYPE_ICON[t.taskType] || TYPE_ICON.Recording;
                const needsSplit = t.needsSplit;
                const canChangeStatus = t.baseStatus === "inProgress" || t.baseStatus === "done";
                const st = STATUS_DISPLAY[t.view] || STATUS.inProgress;
                const faded = (t.view === "done" || t.view === "cancelled") && !open;
                const accent = open ? { boxShadow: `inset 3px 0 0 ${TASK_MANAGER_ACCENT}` } : undefined;
                const batchPeriod =
                  t.batchStartDate && t.batchEndDate
                    ? `${dmyFull(t.batchStartDate)} → ${dmyFull(t.batchEndDate)}`
                    : t.batchStartDate
                      ? dmyFull(t.batchStartDate)
                      : t.batchEndDate
                        ? dmyFull(t.batchEndDate)
                        : "";
                const batchQtyText = t.batchTargetQty > 0 ? ` · ${fmt(t.batchTargetQty)} câu` : "";
                const fullBatchTitle = `${t.waveNumber != null ? `Đợt ${t.waveNumber} · ` : ""}${t.batchName || ""}${batchQtyText}`;
                const onRow = () => {
                  const nextOpen = open ? null : t.taskId;
                  setOpenId(nextOpen);
                  if (nextOpen) handleExpandTask(t);
                };
                return (
                  <Fragment key={t.taskId}>
                    <tr
                      onClick={onRow}
                      aria-expanded={open}
                      style={accent}
                      className={`border-b border-[#EFEDE6] dark:border-gray-800 cursor-pointer transition-colors ${faded ? "opacity-60 hover:opacity-100" : ""} ${
                        open ? "bg-[#F7F5EF] dark:bg-[#25272E] border-b-0" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"
                      }`}
                    >
                      <td className="pl-4 pr-1 py-1.5 text-center type-meta text-[#9A9CA3] tabular-nums">{(current - 1) * pageSize + index + 1}</td>
                      <td className="px-2 py-1.5">
                        <div className="flex items-center gap-2.5 min-w-0">
                          <span className={`w-8 h-8 rounded-lg shrink-0 inline-flex items-center justify-center ${typeCls}`} aria-label={TYPE_LABEL[t.taskType]}>
                            <TypeIcon className="w-4 h-4" />
                          </span>
                          {/* Task mới: chấm xanh nhỏ thay nhãn to, tên không bị cắt */}
                          {t.isNew && (
                            <span className="w-1.5 h-1.5 rounded-full shrink-0" style={{ backgroundColor: TASK_MANAGER_ACCENT }} title="Mới giao" aria-label="Mới giao" />
                          )}
                          <p className="min-w-0 font-bold text-[#16171C] dark:text-gray-100 truncate" title={t.taskName}>
                            {t.taskName}
                          </p>
                        </div>
                      </td>
                      <td className="px-2 py-1.5">
                        {t.batchName ? (
                          <div className="min-w-0">
                            <p className="font-medium text-[#16171C] dark:text-gray-100 leading-snug break-words" title={fullBatchTitle}>
                              {t.waveNumber != null && (
                                <span className="font-semibold text-[#6E7078] dark:text-gray-400">
                                  Đợt {t.waveNumber} ·{" "}
                                </span>
                              )}
                              <span>{t.batchName}</span>
                              {t.batchTargetQty > 0 && (
                                <span className="text-[#6E7078] dark:text-gray-400 tabular-nums whitespace-nowrap">
                                  {" "}· {fmt(t.batchTargetQty)} câu
                                </span>
                              )}
                            </p>
                            {batchPeriod && (
                              <p className="mt-0.5 type-caption text-[#9A9CA3] tabular-nums">
                                {batchPeriod}
                              </p>
                            )}
                          </div>
                        ) : (
                          <span className="text-[#9A9CA3]">—</span>
                        )}
                      </td>
                      <td className="px-2 py-1.5">
                        <TeamCell t={t} />
                      </td>
                      <td className="px-2 py-1.5">
                        <div className="flex items-center gap-2.5">
                          <ProgressBar done={done} submitted={submitted} target={targetQty} />
                          <span className="w-10 text-right font-bold tabular-nums text-[#16171C] dark:text-gray-100" style={pct === 100 ? { color: "#1E7A4F" } : undefined}>
                            {pct}%
                          </span>
                        </div>
                        <p className="mt-0.5 type-caption text-[#9A9CA3] tabular-nums whitespace-nowrap truncate">
                          {fmt(done)} / {fmt(targetQty)} {unit}
                          {pending > 0 && <span className="text-[#0B4FB3] dark:text-[#9DBDF2]"> · {fmt(pending)} chờ duyệt</span>}
                          {isVideo && t.videos?.some((v) => !v.reviewerId) && (
                            <span className="text-[#A85E12]"> · {t.videos.filter((v) => !v.reviewerId).length} chưa giao</span>
                          )}
                        </p>
                      </td>
                      <td className="px-2 py-1.5 whitespace-nowrap">
                        <DeadlineCell t={t} status={t.baseStatus} />
                      </td>
                      <td className="pl-3 pr-2 py-1.5">
                        <span className={`inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full type-caption font-label whitespace-nowrap ${st.chip}`}>
                          {t.view === "done" ? <Check className="w-3 h-3" /> : <span className="w-1.5 h-1.5 rounded-full bg-current" />}
                          {st.label}
                        </span>
                      </td>
                      <td className="pr-4 py-1.5 text-[#9A9CA3]">
                        <ChevronDown className={`w-4 h-4 transition-transform duration-300 ${open ? "rotate-180" : ""}`} />
                      </td>
                    </tr>
                    <tr style={accent} className={`bg-[#F7F5EF] dark:bg-[#25272E] ${open ? "border-b border-[#EFEDE6] dark:border-gray-800" : ""}`}>
                      <td colSpan={8} className="p-0">
                        <div
                          inert={!open}
                          className={`grid transition-[grid-template-rows,opacity] duration-300 ease-[cubic-bezier(0.2,0.8,0.2,1)] motion-reduce:transition-none ${open ? "grid-rows-[1fr] opacity-100" : "grid-rows-[0fr] opacity-0"}`}
                        >
                          <div className="min-h-0 overflow-hidden">
                            <div className="pl-[102px] pr-4 pb-4 pt-0.5">
                              <div className="grid gap-3 lg:grid-cols-2">
                                {isVideo ? (
                                  <VideoSection videos={t.videos || []} reviewersPool={reviewersPool} />
                                ) : (
                                  <PeopleSection
                                    title={t.taskType === "Recording" ? "Speaker ghi âm" : "Speaker viết câu"}
                                    icon={Mic}
                                    iconColor={DONE}
                                    color={DONE}
                                    people={t.assignees}
                                    empty="Chưa chia cho speaker nào."
                                  />
                                )}
                                <PeopleSection
                                  title="Reviewer duyệt"
                                  icon={ShieldCheck}
                                  iconColor={REVIEW}
                                  color={REVIEW}
                                  people={t.reviewers}
                                  note={pending > 0 ? `${fmt(pending)} chờ duyệt` : null}
                                  empty="Chưa giao reviewer nào."
                                />
                              </div>
                              <div className="mt-3 flex flex-wrap items-center justify-end gap-2">
                                {t.baseStatus !== "cancelled" && (
                                  <button
                                    type="button"
                                    disabled={!canChangeStatus}
                                    title={
                                      t.baseStatus === "overdue"
                                        ? "Nhiệm vụ đang trễ hạn. Vui lòng gia hạn sang Đang làm trước khi đổi trạng thái."
                                        : undefined
                                    }
                                    onClick={(e) => {
                                      e.stopPropagation();
                                      if (!canChangeStatus) return;
                                      openStatusDialog(t);
                                    }}
                                    className={`${GHOST_BTN} ${!canChangeStatus ? "opacity-45 cursor-not-allowed hover:border-[#E5E2D8] hover:text-[#4A4C53]" : ""}`}
                                  >
                                    <RefreshCw className="w-4 h-4" /> Đổi trạng thái
                                  </button>
                                )}
                                <button
                                  type="button"
                                  onClick={(e) => {
                                    e.stopPropagation();
                                    setRenaming(t);
                                  }}
                                  className={GHOST_BTN}
                                >
                                  <PencilLine className="w-4 h-4" /> Đổi tên nhiệm vụ
                                </button>
                                {(t.baseStatus === "inProgress" || t.baseStatus === "overdue") && (
                                  <button
                                    type="button"
                                    onClick={(e) => {
                                      e.stopPropagation();
                                      if (isVideo && (!t.videos || t.videos.length === 0)) {
                                        handleExpandTask(t);
                                      }
                                      setSplitting(t);
                                    }}
                                    className={GHOST_BTN}
                                  >
                                    <Users className="w-4 h-4" /> {needsSplit ? "Chia việc" : "Chia lại"}
                                  </button>
                                )}
                                {(t.baseStatus === "inProgress" || t.baseStatus === "overdue") && (
                                  <button
                                    type="button"
                                    onClick={(e) => {
                                      e.stopPropagation();
                                      setExtending(t);
                                    }}
                                    className={GHOST_BTN}
                                  >
                                    <CalendarPlus className="w-4 h-4" /> Gia hạn
                                  </button>
                                )}
                                <button
                                  type="button"
                                  onClick={(e) => {
                                    e.stopPropagation();
                                    setDeletingTask(t);
                                  }}
                                  className="h-8 px-3 rounded-lg border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] type-button text-[#4A4C53] dark:text-gray-200 inline-flex items-center gap-1.5 hover:border-[#B42318] hover:text-[#B42318] active:border-[#B42318] active:text-[#B42318] cursor-pointer transition-colors"
                                >
                                  <Trash2 className="w-4 h-4" /> Xóa
                                </button>
                              </div>
                            </div>
                          </div>
                        </div>
                      </td>
                    </tr>
                  </Fragment>
                );
              })}
              {rows.length === 0 && (
                <tr>
                  <td colSpan={8} className="px-4 py-12 text-center type-ui text-[#9A9CA3]">
                    {tasks.length ? "Không có nhiệm vụ nào khớp bộ lọc." : "Admin chưa giao nhiệm vụ nào cho bạn."}
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>

        <div className="shrink-0 border-t border-[#F0EEE6] dark:border-gray-800 px-4 sm:px-5">
          <Pagination
            currentPage={current}
            totalPages={totalPages}
            onPageChange={(p) => {
              setPage(p);
              setOpenId(null);
            }}
            pageSize={pageSize}
            onPageSizeChange={(size) => {
              setPageSize(size);
              setPage(1);
            }}
            accent={TASK_MANAGER_ACCENT}
            variant="soft"
            compact
          />
        </div>
      </div>

      {renaming && (
        <RenameTaskDialog
          task={renaming}
          topics={topics}
          accent={TASK_MANAGER_ACCENT}
          onClose={() => setRenaming(null)}
          onConfirm={async (task, newName) => {
            const ok = await handleRenameTask(task, newName);
            if (ok !== false) {
              setRenaming(null);
            }
          }}
        />
      )}

      {splitting &&
        (splitting.taskType === "Video" ? (
          <VideoSplitDialog
            task={tasks.find((item) => item.taskId === splitting.taskId) || splitting}
            reviewersPool={reviewersPool}
            workload={workloadExcept(splitting.taskId)}
            onClose={() => setSplitting(null)}
            onSave={handleSave}
          />
        ) : (
          <SplitTaskDialog
            task={splitting}
            speakersPool={speakersPool}
            reviewersPool={reviewersPool}
            topics={topics}
            onClose={() => setSplitting(null)}
            onSave={handleSave}
          />
        ))}
      {extending && <ExtendDialog task={extending} onClose={() => setExtending(null)} onSave={handleExtend} />}

      {/* MODAL ĐỔI TRẠNG THÁI NHIỆM VỤ */}
      {statusDialogTask && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-[#16171C]/55 backdrop-blur-xs"
          onClick={() => !statusUpdating && setStatusDialogTask(null)}
        >
          <div
            className="border border-[#E5E2D8] dark:border-gray-800 bg-white dark:bg-[#1C1D22] rounded-[24px] w-full max-w-md shadow-[0_20px_50px_rgba(16,17,20,0.25)] overflow-hidden transition-colors animate-in fade-in zoom-in-95 duration-200"
            onClick={(e) => e.stopPropagation()}
          >
            <div style={{ backgroundColor: TASK_MANAGER_ACCENT }} className="h-1.5 w-full shrink-0" />
            <div className="p-6 space-y-4">
              <div className="flex items-start justify-between gap-3">
                <div>
                  <h3 className="type-section text-[#16171C] dark:text-gray-100">Đổi trạng thái nhiệm vụ</h3>
                  <p className="type-meta mt-0.5 text-[#6E7078] dark:text-gray-400 truncate max-w-[320px]">
                    {statusDialogTask.taskName || statusDialogTask.batchName}
                  </p>
                </div>
                <button
                  type="button"
                  onClick={() => setStatusDialogTask(null)}
                  disabled={statusUpdating}
                  aria-label="Đóng"
                  className="p-1 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer disabled:opacity-50"
                >
                  <X className="w-4 h-4" />
                </button>
              </div>

              <div className="space-y-2">
                {statusDialogTask.baseStatus === "inProgress" ? (
                  <>
                    <label
                      onClick={() => setNextStatus("Completed")}
                      className={`flex items-start gap-3 p-3 rounded-xl border cursor-pointer transition-colors ${
                        nextStatus === "Completed"
                          ? "border-[#15803D] bg-[#15803D]/[0.05]"
                          : "border-[#E5E2D8] dark:border-gray-700 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                      }`}
                    >
                      <input
                        type="radio"
                        name="tm-task-status"
                        checked={nextStatus === "Completed"}
                        onChange={() => setNextStatus("Completed")}
                        className="mt-1 accent-[#15803D]"
                      />
                      <div>
                        <p className="type-ui font-label text-[#16171C] dark:text-gray-100">Hoàn thành</p>
                        <p className="type-caption text-[#6E7078] dark:text-gray-400">
                          Chốt hoàn thành nhiệm vụ này. Có thể mở lại về Đang làm nếu cần.
                        </p>
                      </div>
                    </label>

                    <label
                      onClick={() => setNextStatus("Cancelled")}
                      className={`flex items-start gap-3 p-3 rounded-xl border cursor-pointer transition-colors ${
                        nextStatus === "Cancelled"
                          ? "border-[#B42318] bg-[#B42318]/[0.05]"
                          : "border-[#E5E2D8] dark:border-gray-700 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                      }`}
                    >
                      <input
                        type="radio"
                        name="tm-task-status"
                        checked={nextStatus === "Cancelled"}
                        onChange={() => setNextStatus("Cancelled")}
                        className="mt-1 accent-[#B42318]"
                      />
                      <div>
                        <p className="type-ui font-label text-[#B42318]">Đã huỷ</p>
                        <p className="type-caption text-[#6E7078] dark:text-gray-400">
                          Dừng vĩnh viễn nhiệm vụ này (không thể khôi phục sau khi huỷ).
                        </p>
                      </div>
                    </label>
                  </>
                ) : (
                  <label
                    onClick={() => setNextStatus("InProgress")}
                    className="flex items-start gap-3 p-3 rounded-xl border border-[#15803D] bg-[#15803D]/[0.05] cursor-pointer"
                  >
                    <input
                      type="radio"
                      name="tm-task-status"
                      checked={nextStatus === "InProgress"}
                      onChange={() => setNextStatus("InProgress")}
                      className="mt-1 accent-[#15803D]"
                    />
                    <div>
                      <p className="type-ui font-label text-[#16171C] dark:text-gray-100">Đang làm</p>
                      <p className="type-caption text-[#6E7078] dark:text-gray-400">
                        Mở lại nhiệm vụ từ trạng thái Hoàn thành về Đang làm.
                      </p>
                    </div>
                  </label>
                )}
              </div>

              <div className="flex gap-2.5 pt-1">
                <button
                  type="button"
                  onClick={() => setStatusDialogTask(null)}
                  disabled={statusUpdating}
                  className="flex-1 py-2.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E] cursor-pointer transition-colors disabled:opacity-50"
                >
                  Hủy
                </button>
                <button
                  type="button"
                  onClick={handleConfirmChangeStatus}
                  disabled={statusUpdating}
                  style={{ backgroundColor: nextStatus === "Cancelled" ? DANGER : TASK_MANAGER_ACCENT }}
                  className="flex-1 py-2.5 text-white rounded-xl type-button hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50"
                >
                  {statusUpdating ? "Đang cập nhật..." : "Xác nhận"}
                </button>
              </div>
            </div>
          </div>
        </div>
      )}

      {/* MODAL XÓA NHIỆM VỤ */}
      {deletingTask && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-[#16171C]/55 backdrop-blur-xs"
          onClick={() => !deletingLoading && setDeletingTask(null)}
        >
          <div
            className="border border-[#E5E2D8] dark:border-gray-800 bg-white dark:bg-[#1C1D22] rounded-[24px] w-full max-w-sm shadow-[0_20px_50px_rgba(16,17,20,0.25)] overflow-hidden transition-colors animate-in fade-in zoom-in-95 duration-200"
            onClick={(e) => e.stopPropagation()}
          >
            <div style={{ backgroundColor: DANGER }} className="h-1.5 w-full shrink-0" />
            <div className="p-6 text-center space-y-3.5">
              <div
                style={{ backgroundColor: "rgba(243, 114, 127, 0.15)", color: DANGER }}
                className="w-11 h-11 rounded-full flex items-center justify-center mx-auto"
              >
                <AlertTriangle className="w-5 h-5" />
              </div>
              <div>
                <h3 className="type-section text-[#16171C] dark:text-gray-100">Xác nhận xóa nhiệm vụ</h3>
                <p className="type-ui mt-1 break-words text-[#6E7078] dark:text-gray-400">
                  Bạn có chắc muốn xóa nhiệm vụ{" "}
                  <span className="font-bold text-[#16171C] dark:text-gray-200">
                    "{deletingTask.taskName || deletingTask.batchName}"
                  </span>
                  ?
                </p>
              </div>
              <div className="flex gap-2.5 pt-2">
                <button
                  type="button"
                  onClick={() => setDeletingTask(null)}
                  disabled={deletingLoading}
                  className="flex-1 py-2.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E] cursor-pointer transition-colors disabled:opacity-50"
                >
                  Hủy
                </button>
                <button
                  type="button"
                  onClick={handleConfirmDeleteTask}
                  disabled={deletingLoading}
                  style={{ backgroundColor: DANGER, boxShadow: `0 10px 24px ${DANGER}40` }}
                  className="flex-1 py-2.5 text-white rounded-xl type-button hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50"
                >
                  {deletingLoading ? "Đang xóa..." : "Xóa ngay"}
                </button>
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}