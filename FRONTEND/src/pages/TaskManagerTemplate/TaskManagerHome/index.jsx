import { useCallback, useEffect, useMemo, useState } from "react";
import { useNavigate } from "react-router-dom";
import { AlertTriangle, ArrowRight, CalendarClock, CheckCircle2, Layers, Loader2, RefreshCw, Users } from "lucide-react";
import { TASK_MANAGER_ACCENT } from "../../../constants/theme";
import { taskService } from "../../../services/taskService";
import { httpClient } from "../../../utils/setting";
import { TYPE_ICON, TYPE_LABEL } from "../../AdminTemplate/AdminAssignTasks/taskShared";

/*
 * Tổng quan Task Manager — vừa 1 màn hình laptop, trả lời "hôm nay cần làm gì":
 *  - 5 ô số liệu bấm được: đang chạy / cần chia / quá hạn / chờ duyệt / câu chờ duyệt văn bản
 *      (GET /api/tasks, GET /api/task-manager/overview, GET /api/task-manager/text-queue/stats)
 *  - Cần chú ý (có việc gấp) hoặc Sắp tới hạn (không có việc gấp)
 *  - Đợt phụ trách: chỉ đợt đã có nhiệm vụ; đợt chưa chia gom 1 dòng
 *  - Tải theo người: Speaker | Reviewer, ai còn nhiều việc nhất lên đầu
 */

const TASKS_PATH = "/task-manager/received-tasks";
const SOON_HOURS = 72; // sắp hết hạn = còn dưới 3 ngày
const MAX_ROWS = 5;
const MAX_WAVES = 4;
const MAX_PEOPLE = 4;

const CARD =
  "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const MUTED = "text-[#6E7078] dark:text-gray-400"; // chữ phụ: đủ tương phản 4.5:1 trên nền trắng
const ZERO = "#8A8C93"; // số 0: nhạt hơn nhưng vẫn đọc được (chữ lớn)
const DANGER_TEXT = "#B42318";
const WARNING_TEXT = "#8B5E0F";

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
const pct = (done, target) => (target > 0 ? Math.min(100, Math.round((done / target) * 100)) : 0);
const hhmm = (d) => d.toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit" });
const dmy = (iso) => (iso ? new Date(iso).toLocaleDateString("vi-VN", { day: "2-digit", month: "2-digit" }) : "");
const leftText = (hours) => {
  if (hours == null) return "";
  const h = Math.abs(hours);
  const v = h >= 24 ? `${Math.floor(h / 24)} ngày` : `${Math.max(1, Math.floor(h))} giờ`;
  return hours < 0 ? `trễ ${v}` : `còn ${v}`;
};
const taskName = (t) => t.description || t.waveName || `Nhiệm vụ #${t.taskId}`;
// Người nhận thật (bỏ Task Manager được gắn vào task)
const workers = (t) => (t.assignees || []).filter((a) => String(a.role || "").toLowerCase() !== "taskmanager");
// Ai còn nhiều việc chưa xong nhất (và có trễ) lên đầu
const byLoad = (a, b) =>
  b.overdueTasks - a.overdueTasks || b.totalTarget - b.totalDone - (a.totalTarget - a.totalDone) || b.activeTasks - a.activeTasks;

function Bar({ value, className = "flex-1" }) {
  return (
    <div className={`${className} h-1.5 rounded-full bg-[#F0EEE6] dark:bg-gray-800 overflow-hidden`}>
      <div className="h-full rounded-full" style={{ width: `${value}%`, background: TASK_MANAGER_ACCENT }} />
    </div>
  );
}

// Ô số liệu bấm được: số 0 nhạt đi, số khác 0 mới có màu cảnh báo
function Stat({ label, value, hint, tone, onClick }) {
  const color = value === 0 ? ZERO : tone === "danger" ? DANGER_TEXT : tone === "warning" ? WARNING_TEXT : undefined;
  return (
    <button
      type="button"
      onClick={onClick}
      className={`${CARD} group px-3.5 py-2.5 text-left cursor-pointer transition-colors hover:border-[#15803D]/40 focus-visible:outline-2 focus-visible:outline-offset-2`}
      style={{ outlineColor: TASK_MANAGER_ACCENT }}
    >
      <div className="flex items-center justify-between gap-2">
        <span className={`type-label truncate ${MUTED}`}>{label}</span>
        <ArrowRight className="w-3.5 h-3.5 shrink-0 opacity-0 group-hover:opacity-100 transition-opacity" style={{ color: TASK_MANAGER_ACCENT }} />
      </div>
      <p className="type-stat leading-tight text-[#16171C] dark:text-gray-100" style={color ? { color } : undefined}>
        {fmt(value)}
      </p>
      <p className={`type-caption truncate ${MUTED}`} title={hint}>{hint}</p>
    </button>
  );
}

function CardTitle({ Icon, children, right }) {
  return (
    <div className="flex items-center justify-between gap-2 mb-1.5">
      <h3 className="type-card-title text-[#16171C] dark:text-white flex items-center gap-2">
        <Icon className="w-4 h-4" style={{ color: TASK_MANAGER_ACCENT }} />
        {children}
      </h3>
      {right}
    </div>
  );
}

function LinkBtn({ onClick, children }) {
  return (
    <button
      type="button"
      onClick={onClick}
      className="type-label flex items-center gap-1 cursor-pointer hover:underline whitespace-nowrap"
      style={{ color: TASK_MANAGER_ACCENT }}
    >
      {children} <ArrowRight className="w-3.5 h-3.5" />
    </button>
  );
}

const ISSUE_CHIP = {
  overdue: { label: "Quá hạn", cls: "bg-[#FDECEC] text-[#B42318] dark:bg-[#3A1A1A] dark:text-[#F59B9B]" },
  needsSplit: { label: "Cần chia", cls: "bg-[#FEF6E7] text-[#8B5E0F] dark:bg-[#332710] dark:text-[#F4C46A]" },
  soon: { label: "Sắp hạn", cls: "bg-[#F0EEE7] text-[#4A4C53] dark:bg-[#25272E] dark:text-gray-300" },
};

function TypeBadge({ type }) {
  const conf = TYPE_ICON[type];
  if (!conf) return null;
  const Icon = conf.Icon;
  return (
    <span className={`shrink-0 w-6 h-6 rounded-md flex items-center justify-center ${conf.cls}`} title={TYPE_LABEL[type]}>
      <Icon className="w-3.5 h-3.5" />
    </span>
  );
}

// Một cột người: Speaker hoặc Reviewer
function PeopleColumn({ title, people }) {
  return (
    <div className="min-w-0">
      <p className={`type-caption font-label mb-0.5 ${MUTED}`}>
        {title} · {people.length} người
      </p>
      {people.length === 0 ? (
        <p className={`py-2 type-meta ${MUTED}`}>Chưa giao việc cho ai.</p>
      ) : (
        <ul className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
          {people.slice(0, MAX_PEOPLE).map((p) => (
            <li key={p.userId} className="flex items-center gap-2.5 py-1.5 type-meta">
              <span className="w-[160px] shrink-0 truncate font-label text-[#16171C] dark:text-gray-100" title={p.fullName}>
                {p.fullName}
              </span>
              <span className={`shrink-0 w-[72px] ${MUTED}`}>{p.activeTasks} nhiệm vụ</span>
              <Bar value={Math.min(100, p.percent)} />
              <span className={`shrink-0 w-[76px] text-right tabular-nums ${MUTED}`}>
                {fmt(p.totalDone)}/{fmt(p.totalTarget)}
              </span>
              <span className="shrink-0 w-[44px] text-right">
                {p.overdueTasks > 0 && (
                  <span className="px-1.5 py-0.5 rounded-md type-caption font-label bg-[#FDECEC] text-[#B42318] dark:bg-[#3A1A1A] dark:text-[#F59B9B]">
                    {p.overdueTasks} trễ
                  </span>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}
      {people.length > MAX_PEOPLE && <p className={`mt-0.5 type-caption ${MUTED}`}>và {people.length - MAX_PEOPLE} người khác</p>}
    </div>
  );
}

export default function TaskManagerHome() {
  const navigate = useNavigate();
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [updatedAt, setUpdatedAt] = useState(null);
  const [tasks, setTasks] = useState([]);
  const [overview, setOverview] = useState(null);
  const [queue, setQueue] = useState(null);

  // Gọi 3 API song song rồi đổ vào state (setState chỉ chạy sau khi có dữ liệu)
  const fetchAll = useCallback(
    () =>
      Promise.all([
        taskService.getTasks({ page: 1, pageSize: 200 }).catch(() => ({ items: [] })),
        taskService.getOverview().catch(() => null),
        httpClient.get("/api/task-manager/text-queue/stats").then((r) => r.data).catch(() => null),
      ]).then(([tasksRes, ov, q]) => {
        setTasks(tasksRes?.items || tasksRes || []);
        setOverview(ov);
        setQueue(q);
        setUpdatedAt(new Date());
        setRefreshing(false);
        setLoading(false);
      }),
    []
  );

  useEffect(() => {
    fetchAll();
    // Tự làm mới mỗi 30 giây khi tab đang mở (không hiện vòng xoay)
    const refreshId = window.setInterval(() => {
      if (document.visibilityState === "visible") fetchAll();
    }, 30_000);
    return () => window.clearInterval(refreshId);
  }, [fetchAll]);

  const load = () => {
    setRefreshing(true);
    fetchAll();
  };

  // Nhiệm vụ đang chạy (bỏ task Review ghép cặp — tính chung với task gốc — và task đã xong/huỷ)
  const active = useMemo(
    () => tasks.filter((t) => t.taskType !== "Review" && t.status !== "Completed" && t.status !== "Cancelled"),
    [tasks]
  );

  const speakers = useMemo(() => (overview?.byAssignee || []).filter((p) => p.role === "Speaker").sort(byLoad), [overview]);
  const reviewers = useMemo(() => (overview?.byAssignee || []).filter((p) => p.role === "Reviewer").sort(byLoad), [overview]);

  const stats = useMemo(() => {
    const byType = { Recording: 0, Contribution: 0, Video: 0 };
    let pendingReview = 0;
    for (const t of active) {
      if (byType[t.taskType] != null) byType[t.taskType] += 1;
      pendingReview += Math.max(0, (t.progress?.submitted ?? 0) - (t.progress?.done ?? 0));
    }
    // Task video giao reviewer theo từng video nên không xét "cần chia"
    const needsSplit = active.filter((t) => t.taskType !== "Video" && workers(t).length === 0).length;
    const overdue = active.filter((t) => t.progress?.isOverdue).length;
    const soon = active.filter(
      (t) => !t.progress?.isOverdue && t.progress?.hoursRemaining != null && t.progress.hoursRemaining <= SOON_HOURS
    ).length;
    // Reviewer chậm nhất: còn nhiều bản phải duyệt nhất (reviewers đã sắp theo tải)
    const slowest = reviewers.find((r) => r.activeTasks > 0);
    return { byType, pendingReview, needsSplit, overdue, soon, slowest };
  }, [active, reviewers]);

  // Việc gấp: quá hạn → cần chia → sắp hạn mà chưa xong
  const issues = useMemo(() => {
    const list = [];
    for (const t of active) {
      const p = t.progress || {};
      if (p.isOverdue) list.push({ t, kind: "overdue", note: leftText(p.hoursRemaining), rank: 0 });
      else if (t.taskType !== "Video" && workers(t).length === 0) list.push({ t, kind: "needsSplit", note: "chưa có người nhận", rank: 1 });
      else if (p.hoursRemaining != null && p.hoursRemaining <= SOON_HOURS && (p.percent ?? 0) < 100)
        list.push({ t, kind: "soon", note: `${leftText(p.hoursRemaining)} · ${Math.round(p.percent ?? 0)}%`, rank: 2 });
    }
    list.sort((a, b) => a.rank - b.rank || (a.t.progress?.hoursRemaining ?? 0) - (b.t.progress?.hoursRemaining ?? 0));
    return list;
  }, [active]);

  // Không có việc gấp -> các nhiệm vụ gần hạn nhất
  const upcoming = useMemo(
    () => [...active].sort((a, b) => (a.progress?.hoursRemaining ?? Infinity) - (b.progress?.hoursRemaining ?? Infinity)),
    [active]
  );

  const openWaves = useMemo(
    () => (overview?.myWaves || []).filter((w) => w.waveStatus !== "Closed" && w.waveStatus !== "Completed"),
    [overview]
  );
  const wavesWithTasks = useMemo(
    () => openWaves.filter((w) => w.taskCount > 0).sort((a, b) => b.allocatedTaskQty - a.allocatedTaskQty),
    [openWaves]
  );
  const emptyWaves = openWaves.length - wavesWithTasks.length;

  if (loading) {
    return (
      <div className="flex h-64 items-center justify-center">
        <Loader2 className="w-8 h-8 animate-spin" style={{ color: TASK_MANAGER_ACCENT }} />
      </div>
    );
  }

  const goTasks = (status) => navigate(status ? `${TASKS_PATH}?status=${status}` : TASKS_PATH);
  const hasIssues = issues.length > 0;
  const rows = hasIssues ? issues : upcoming;

  return (
    <div className="w-full h-full min-h-0 flex flex-col gap-3 text-left font-sans p-1 overflow-y-auto">
      {/* Thời điểm cập nhật + làm mới */}
      <div className={`shrink-0 -mb-1 flex items-center justify-end gap-2 type-caption ${MUTED}`}>
        {updatedAt && <span>Cập nhật lúc {hhmm(updatedAt)}</span>}
        <button
          type="button"
          onClick={load}
          disabled={refreshing}
          className="flex items-center gap-1 px-2 py-0.5 rounded-md cursor-pointer hover:bg-[#F0EEE6] dark:hover:bg-[#25272E] disabled:opacity-60"
          style={{ color: TASK_MANAGER_ACCENT }}
        >
          <RefreshCw className={`w-3.5 h-3.5 ${refreshing ? "animate-spin" : ""}`} /> Làm mới
        </button>
      </div>

      {/* 5 ô số liệu — bấm để mở Điều phối nhiệm vụ với bộ lọc tương ứng */}
      <div className="shrink-0 grid grid-cols-2 md:grid-cols-3 xl:grid-cols-5 gap-3">
        <Stat
          label="Đang chạy"
          value={active.length}
          hint={`${stats.byType.Recording} ghi âm · ${stats.byType.Contribution} đóng góp · ${stats.byType.Video} video`}
          onClick={() => goTasks("inProgress")}
        />
        <Stat label="Cần chia" value={stats.needsSplit} hint="chưa có người nhận" tone="warning" onClick={() => goTasks("needsSplit")} />
        <Stat
          label="Quá hạn"
          value={stats.overdue}
          hint={stats.soon ? `${stats.soon} sắp hết hạn trong 3 ngày` : "không có nhiệm vụ sắp hết hạn"}
          tone="danger"
          onClick={() => goTasks("overdue")}
        />
        <Stat
          label="Chờ duyệt"
          value={stats.pendingReview}
          hint={
            stats.slowest
              ? `chậm nhất: ${stats.slowest.fullName} (${fmt(stats.slowest.totalDone)}/${fmt(stats.slowest.totalTarget)})`
              : "đã nộp, chưa chốt kết quả"
          }
          onClick={() => goTasks()}
        />
        <Stat
          label="Câu chờ duyệt văn bản"
          value={queue?.textQueued ?? 0}
          hint={queue ? `${fmt(queue.textClaimed)} đang được duyệt · ${fmt(queue.recordingQueued)} chờ ghi âm` : "không tải được hàng đợi"}
          onClick={() => goTasks()}
        />
      </div>

      {/* Cần chú ý / Sắp tới hạn + Đợt phụ trách */}
      <div className="shrink-0 grid grid-cols-1 xl:grid-cols-[minmax(0,1.15fr)_minmax(0,1fr)] gap-3">
        <section className={`${CARD} px-4 py-3`}>
          <CardTitle Icon={hasIssues ? AlertTriangle : CalendarClock} right={<LinkBtn onClick={() => goTasks()}>Điều phối nhiệm vụ</LinkBtn>}>
            {hasIssues ? `Cần chú ý · ${issues.length}` : "Sắp tới hạn"}
          </CardTitle>

          {!hasIssues && rows.length > 0 && (
            <p className="mb-0.5 flex items-center gap-1.5 type-meta" style={{ color: TASK_MANAGER_ACCENT }}>
              <CheckCircle2 className="w-3.5 h-3.5" /> Không có việc gấp
            </p>
          )}

          {rows.length === 0 ? (
            <p className={`py-4 text-center type-meta ${MUTED}`}>Chưa có nhiệm vụ nào đang chạy.</p>
          ) : (
            <ul className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
              {hasIssues
                ? issues.slice(0, MAX_ROWS).map(({ t, kind, note }) => (
                    <li key={t.taskId}>
                      <button
                        type="button"
                        onClick={() => goTasks(kind === "soon" ? "inProgress" : kind)}
                        className="w-full flex items-center gap-2.5 py-1.5 px-1 -mx-1 rounded-lg text-left cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"
                      >
                        <span className={`shrink-0 w-[70px] whitespace-nowrap text-center px-1.5 py-0.5 rounded-md type-caption font-label ${ISSUE_CHIP[kind].cls}`}>
                          {ISSUE_CHIP[kind].label}
                        </span>
                        <TypeBadge type={t.taskType} />
                        <span className="flex-1 min-w-0 truncate type-ui text-[#16171C] dark:text-gray-100">{taskName(t)}</span>
                        <span className={`shrink-0 type-meta ${MUTED}`}>{note}</span>
                      </button>
                    </li>
                  ))
                : upcoming.slice(0, MAX_ROWS).map((t) => {
                    const p = t.progress || {};
                    const percent = Math.min(100, Math.round(p.percent ?? 0));
                    return (
                      <li key={t.taskId}>
                        <button
                          type="button"
                          onClick={() => goTasks("inProgress")}
                          className="w-full flex items-center gap-2.5 py-1.5 px-1 -mx-1 rounded-lg text-left cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"
                        >
                          <TypeBadge type={t.taskType} />
                          <span className="flex-1 min-w-0 truncate type-ui text-[#16171C] dark:text-gray-100">{taskName(t)}</span>
                          <Bar value={percent} className="w-[72px] shrink-0" />
                          <span className={`shrink-0 w-[34px] text-right tabular-nums type-meta ${MUTED}`}>{percent}%</span>
                          <span className={`shrink-0 w-[118px] text-right type-meta ${MUTED}`}>
                            {dmy(t.deadline)} · {leftText(p.hoursRemaining)}
                          </span>
                        </button>
                      </li>
                    );
                  })}
            </ul>
          )}
          {rows.length > MAX_ROWS && <p className={`mt-0.5 type-caption ${MUTED}`}>và {rows.length - MAX_ROWS} nhiệm vụ khác</p>}
        </section>

        <section className={`${CARD} px-4 py-3 flex flex-col`}>
          <CardTitle Icon={Layers}>Đợt phụ trách</CardTitle>
          {wavesWithTasks.length === 0 ? (
            <p className={`py-3 type-meta ${MUTED}`}>Chưa đợt nào được chia thành nhiệm vụ.</p>
          ) : (
            <ul className="space-y-2">
              {wavesWithTasks.slice(0, MAX_WAVES).map((w) => (
                <li key={w.waveId}>
                  <div className="flex items-baseline justify-between gap-2 type-meta">
                    <span className="truncate font-label text-[#16171C] dark:text-gray-100" title={w.waveName}>{w.waveName}</span>
                    <span className={`shrink-0 tabular-nums ${MUTED}`}>
                      {fmt(w.allocatedTaskQty)}/{fmt(w.waveTargetQty)} câu đã chia
                    </span>
                  </div>
                  <div className="mt-1 flex items-center gap-2">
                    <Bar value={pct(w.allocatedTaskQty, w.waveTargetQty)} />
                    <span className={`shrink-0 whitespace-nowrap type-caption ${MUTED}`}>
                      {w.completedTaskCount}/{w.taskCount} nhiệm vụ xong
                    </span>
                  </div>
                </li>
              ))}
            </ul>
          )}
          {wavesWithTasks.length > MAX_WAVES && (
            <p className={`mt-1 type-caption ${MUTED}`}>và {wavesWithTasks.length - MAX_WAVES} đợt khác đang chạy</p>
          )}
          {emptyWaves > 0 && (
            <div className="mt-auto pt-2.5 flex items-center justify-between gap-2 border-t border-[#F0EEE6] dark:border-gray-800">
              <span className={`type-meta ${MUTED}`}>{emptyWaves} đợt chưa chia câu</span>
              <LinkBtn onClick={() => goTasks("needsSplit")}>Chia việc</LinkBtn>
            </div>
          )}
        </section>
      </div>

      {/* Tải theo người: Speaker | Reviewer */}
      <section className={`${CARD} shrink-0 px-4 py-3`}>
        <CardTitle Icon={Users}>Tải theo người</CardTitle>
        <div className="grid grid-cols-1 xl:grid-cols-2 gap-x-6 gap-y-3">
          <PeopleColumn title="Speaker" people={speakers} />
          <PeopleColumn title="Reviewer" people={reviewers} />
        </div>
      </section>
    </div>
  );
}
