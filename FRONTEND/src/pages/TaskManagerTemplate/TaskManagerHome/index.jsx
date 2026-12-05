import React, { useState, useEffect, useMemo } from "react";
import { 
  Layers, 
  ArrowRight,
  Loader2,
  Check
} from "lucide-react";
import { 
  TASK_MANAGER_ACCENT
} from "../../../constants/theme";
import { taskService } from "../../../services/taskService";
import { adminService } from "../../../services/adminService";
import Pagination from "../../../components/Pagination/Pagination";
import { DeadlineCell, ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { STATUS, TYPE_ICON, TYPE_LABEL, statusOf } from "../../AdminTemplate/AdminAssignTasks/taskShared";

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");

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

export default function TaskManagerHome({ onNavigateToManagement, navigate }) {
  const [isHovered, setIsHovered] = useState(false);
  const [loading, setLoading] = useState(true);
  const [tasks, setTasks] = useState([]);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [stats, setStats] = useState({
    recordingTasksCount: 0,
    contributionTasksCount: 0,
    videoTasksCount: 0,
  });

  const loadData = async () => {
    try {
      setLoading(true);
      const [tasksRes, wavesRes, reviewersRes] = await Promise.all([
        taskService.getTasks({ page: 1, pageSize: 200 }).catch(() => ({ items: [] })),
        taskService.getWaves({ page: 1, pageSize: 200 }).catch(() => ({ items: [] })),
        adminService.getUsers({ role: "Reviewer", status: "Active", page: 1, pageSize: 200 }).catch(() => ({ items: [] })),
      ]);

      const rawTasks = tasksRes?.items || tasksRes || [];
      const rawWaves = wavesRes?.items || wavesRes || [];
      const sortedWaves = [...rawWaves].sort((a, b) => Number(a.waveId || a.id) - Number(b.waveId || b.id));
      const waveNumberMap = new Map(sortedWaves.map((w, idx) => [Number(w.waveId || w.id), idx + 1]));
      const waveMap = new Map(sortedWaves.map((w) => [Number(w.waveId || w.id), w]));

      const activeReviewers = (reviewersRes?.items || reviewersRes || []).map((u) => ({
        userId: Number(u.userId),
        fullName: u.fullName,
      }));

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

      const recordingTasksCount = mapped.filter((t) => t.taskType === "Recording").length;
      const contributionTasksCount = mapped.filter((t) => t.taskType === "Contribution").length;
      const videoTasksCount = mapped.filter((t) => t.taskType === "Video").length;

      setStats({
        recordingTasksCount,
        contributionTasksCount,
        videoTasksCount,
      });

      setTasks(mapped);
    } catch (error) {
      console.error("Lỗi tải trang Overview/Home:", error);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    loadData();
  }, []);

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
        };
      }),
    [tasks]
  );

  const totalPages = Math.max(1, Math.ceil(withView.length / pageSize));
  const current = Math.min(page, totalPages);
  const pageRows = withView.slice((current - 1) * pageSize, current * pageSize);

  const handleNavigate = (e) => {
    if (e) e.preventDefault();
    if (typeof onNavigateToManagement === "function") {
      onNavigateToManagement("received-tasks");
    }
    if (typeof navigate === "function") {
      navigate("/task-manager/received-tasks");
      return;
    }
    window.dispatchEvent(new CustomEvent("navigate_task_tab", { detail: "received-tasks" }));
    window.dispatchEvent(new CustomEvent("change_tab", { detail: "received-tasks" }));
    if (window.location.pathname !== "/task-manager/received-tasks") {
      window.history.pushState({}, "", "/task-manager/received-tasks");
      window.dispatchEvent(new PopStateEvent("popstate"));
    }
  };

  const RecordingIcon = TYPE_ICON.Recording.Icon;
  const ContributionIcon = TYPE_ICON.Contribution.Icon;
  const VideoIcon = TYPE_ICON.Video.Icon;

  if (loading) {
    return (
      <div className="flex h-64 items-center justify-center">
        <Loader2 className="w-8 h-8 animate-spin text-[#16A34A]" />
      </div>
    );
  }

  return (
    <div className="w-full h-full flex flex-col gap-4 text-left font-sans p-1 overflow-y-auto transition-colors">

      {/* HÀNG THỐNG KÊ SỐ NHIỆM VỤ THEO TỪNG LOẠI */}
      <div className="grid grid-cols-1 md:grid-cols-3 gap-3.5 shrink-0">
        {/* Ô NHIỆM VỤ GHI ÂM */}
        <div className="bg-white dark:bg-[#1C1D22] p-4.5 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-3.5 transition-all hover:shadow-[0_4px_12px_rgba(16,17,20,0.06)]">
          <div className={`w-11 h-11 rounded-2xl shrink-0 flex items-center justify-center ${TYPE_ICON.Recording.cls}`}>
            <RecordingIcon className="w-5 h-5" />
          </div>
          <div>
            <p className="type-label text-[#6E7078] dark:text-gray-400">Nhiệm vụ ghi âm</p>
            <h3 className="type-stat text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {stats.recordingTasksCount} <span className="type-label font-normal text-[#6E7078] dark:text-gray-400">nhiệm vụ</span>
            </h3>
          </div>
        </div>

        {/* Ô NHIỆM VỤ CÂU ĐÓNG GÓP */}
        <div className="bg-white dark:bg-[#1C1D22] p-4.5 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-3.5 transition-all hover:shadow-[0_4px_12px_rgba(16,17,20,0.06)]">
          <div className={`w-11 h-11 rounded-2xl shrink-0 flex items-center justify-center ${TYPE_ICON.Contribution.cls}`}>
            <ContributionIcon className="w-5 h-5" />
          </div>
          <div>
            <p className="type-label text-[#6E7078] dark:text-gray-400">Nhiệm vụ câu đóng góp</p>
            <h3 className="type-stat text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {stats.contributionTasksCount} <span className="type-label font-normal text-[#6E7078] dark:text-gray-400">nhiệm vụ</span>
            </h3>
          </div>
        </div>

        {/* Ô NHIỆM VỤ VIDEO HỘI THOẠI */}
        <div className="bg-white dark:bg-[#1C1D22] p-4.5 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-3.5 transition-all hover:shadow-[0_4px_12px_rgba(16,17,20,0.06)]">
          <div className={`w-11 h-11 rounded-2xl shrink-0 flex items-center justify-center ${TYPE_ICON.Video.cls}`}>
            <VideoIcon className="w-5 h-5" />
          </div>
          <div>
            <p className="type-label text-[#6E7078] dark:text-gray-400">Nhiệm vụ video hội thoại</p>
            <h3 className="type-stat text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {stats.videoTasksCount} <span className="type-label font-normal text-[#6E7078] dark:text-gray-400">nhiệm vụ</span>
            </h3>
          </div>
        </div>
      </div>

      {/* Danh sách các nhiệm vụ được giao */}
      <div className="rounded-[24px] border border-[#E5E2D8] dark:border-gray-800 bg-white dark:bg-[#1C1D22] shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex-1 flex flex-col min-h-0 overflow-hidden">
        <div className="shrink-0 px-5 pt-5 pb-3.5 flex items-center justify-between">
          <h3 className="type-card-title text-[#16171C] dark:text-white flex items-center gap-2">
            <Layers style={{ color: TASK_MANAGER_ACCENT }} className="w-4 h-4" />
            Danh sách các nhiệm vụ được giao
          </h3>

          <a
            href="/task-manager/received-tasks"
            onClick={handleNavigate}
            onMouseEnter={() => setIsHovered(true)}
            onMouseLeave={() => setIsHovered(false)}
            className="inline-flex items-center gap-1.5 type-ui font-label transition-colors cursor-pointer shrink-0"
          >
            <span 
              className={isHovered ? "" : "text-[#6E7078] dark:text-gray-300"}
              style={{ color: isHovered ? TASK_MANAGER_ACCENT : undefined }}
            >
              Đi đến trang nhiệm vụ được giao
            </span>
            <ArrowRight 
              className={`w-3.5 h-3.5 ${isHovered ? "" : "text-[#6E7078] dark:text-gray-300"}`}
              style={{ color: isHovered ? TASK_MANAGER_ACCENT : undefined }}
            />
          </a>
        </div>

        <div className="flex-1 min-h-0 overflow-auto border-t border-[#E5E2D8] dark:border-gray-800">
          <table className={`w-full min-w-[1000px] table-fixed text-left border-collapse type-ui ${pageRows.length === pageSize ? "h-full" : ""}`}>
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label whitespace-nowrap text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800">
                <th scope="col" className="pl-4 pr-1 py-2 font-label w-[52px] text-center">STT</th>
                <th className="px-2 py-2 font-label w-[23%]">Nhiệm vụ</th>
                <th className="px-2 py-2 font-label w-[25%]">Đợt</th>
                <th className="px-2 py-2 font-label w-[15%]">Phân công</th>
                <th className="px-2 py-2 font-label w-[19%]">Tiến độ</th>
                <th className="px-2 py-2 font-label w-[16%]">Thời gian</th>
                <th className="pl-3 pr-4 py-2 font-label w-[128px]">Trạng thái</th>
              </tr>
            </thead>
            <tbody>
              {pageRows.length === 0 ? (
                <tr>
                  <td colSpan={7} className="px-4 py-12 text-center type-ui text-[#9A9CA3]">
                    Admin chưa giao nhiệm vụ nào cho bạn.
                  </td>
                </tr>
              ) : (
                pageRows.map((t, index) => {
                  const { targetQty, done, submitted = done } = t.progress;
                  const pending = Math.max(0, submitted - done);
                  const pct = targetQty ? Math.min(100, Math.round((done / targetQty) * 100)) : 0;
                  const isVideo = t.taskType === "Video";
                  const unit = isVideo ? (targetQty >= 2 ? "videos" : "video") : "câu";
                  const { Icon: TypeIcon, cls: typeCls } = TYPE_ICON[t.taskType] || TYPE_ICON.Recording;
                  const st = STATUS_DISPLAY[t.view] || STATUS.inProgress;
                  const faded = t.view === "done" || t.view === "cancelled";
                  const batchQtyText = t.batchTargetQty > 0 ? ` · ${fmt(t.batchTargetQty)} câu` : "";
                  const fullBatchTitle = `${t.waveNumber != null ? `Đợt ${t.waveNumber} · ` : ""}${t.batchName || ""}${batchQtyText}`;

                  return (
                    <tr
                      key={t.taskId}
                      className={`border-b border-[#EFEDE6] dark:border-gray-800 transition-colors hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50 ${faded ? "opacity-60 hover:opacity-100" : ""}`}
                    >
                      <td className="pl-4 pr-1 py-1.5 text-center type-meta text-[#9A9CA3] tabular-nums">
                        {(current - 1) * pageSize + index + 1}
                      </td>
                      <td className="px-2 py-1.5">
                        <div className="flex items-center gap-2.5 min-w-0">
                          <span className={`w-8 h-8 rounded-lg shrink-0 inline-flex items-center justify-center ${typeCls}`} aria-label={TYPE_LABEL[t.taskType]}>
                            <TypeIcon className="w-4 h-4" />
                          </span>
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
                      <td className="pl-3 pr-4 py-1.5">
                        <span className={`inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full type-caption font-label whitespace-nowrap ${st.chip}`}>
                          {t.view === "done" ? <Check className="w-3 h-3" /> : <span className="w-1.5 h-1.5 rounded-full bg-current" />}
                          {st.label}
                        </span>
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>

        <div className="shrink-0 border-t border-[#F0EEE6] dark:border-gray-800 px-4 sm:px-5">
          <Pagination
            currentPage={current}
            totalPages={totalPages}
            onPageChange={setPage}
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
    </div>
  );
}