import { useCallback, useEffect, useRef, useState } from "react";
import AssignedTaskList from "./AssignedTaskList";
import { toast } from "sonner";
import { ArrowRight, Calendar, Check, ChevronDown, Clapperboard, MessageSquarePlus, Mic, Search, X } from "lucide-react";
import { ADMIN_ACCENT, DANGER } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { taskService } from "../../../services/taskService";
import { topicName } from "../AdminRecordingBatches/batchHelpers";

const TYPES = [
  { key: "Recording", label: "Ghi âm", icon: Mic, hint: "Lấy câu sẵn sàng từ một đợt trong kho để speaker ghi âm." },
  { key: "Contribution", label: "Câu đóng góp", icon: MessageSquarePlus, hint: "Speaker viết câu mới theo chủ đề, có thể gắn đợt hoặc độc lập." },
  { key: "Video", label: "Video hội thoại", icon: Clapperboard, hint: "Duyệt câu cắt từ video đang có." },
];

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT =
  "w-full h-10 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#0052CC] focus:shadow-[0_0_0_4px_rgba(0,82,204,0.1)]";

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
const formatDMY = (iso) => (iso && iso.length >= 10 ? iso.slice(0, 10).split("-").reverse().join("/") : "");
const mmss = (sec = 0) => `${Math.floor(sec / 60)}:${String(Math.round(sec % 60)).padStart(2, "0")}`;

const todayISO = () => {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
};
const daysBetweenISO = (a, b) => Math.round((new Date(`${b}T00:00:00`) - new Date(`${a}T00:00:00`)) / 86400000);

const emptyForm = () => ({ managerId: "", startDate: todayISO(), endDate: "", batchId: "", topic: "", taskName: "", targetQty: "100", videoIds: [] });

// Chọn nhiều video: tìm theo tên, tick từng video hoặc "Chọn tất cả"
function VideoPicker({ videos, loading, value, onChange, error }) {
  const [query, setQuery] = useState("");
  const q = query.trim().toLowerCase();
  const assignable = videos.filter((v) => !q || (v.title || "").toLowerCase().includes(q));
  const allPicked = assignable.length > 0 && assignable.every((v) => value.includes(v.sourceVideoId));
  const toggle = (id) => onChange(value.includes(id) ? value.filter((x) => x !== id) : [...value, id]);
  const toggleAll = () =>
    onChange(allPicked ? value.filter((id) => !assignable.some((v) => v.sourceVideoId === id)) : [...new Set([...value, ...assignable.map((v) => v.sourceVideoId)])]);

  return (
    <div>
      <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">
        Chọn video <span className="font-regular text-[#9A9CA3]">(chọn nhiều)</span>
      </span>
      <div className={`mt-1 rounded-xl border overflow-hidden ${error ? "border-[#E24B4A]" : "border-[#E5E2D8] dark:border-gray-700"}`}>
        <div className="flex items-center gap-2 px-3 py-2 bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#E5E2D8] dark:border-gray-700">
          <Search className="w-4 h-4 text-[#9A9CA3] shrink-0" />
          <input
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder="Tìm theo tên video"
            className="flex-1 min-w-0 bg-transparent outline-none type-ui text-[#16171C] dark:text-white placeholder:text-[#9A9CA3]"
          />
          <span className="type-caption text-[#9A9CA3] whitespace-nowrap">
            Đã chọn {value.length} / {videos.length}
          </span>
          {assignable.length > 0 && (
            <button type="button" onClick={toggleAll} className="type-caption font-label hover:underline cursor-pointer whitespace-nowrap" style={{ color: ADMIN_ACCENT }}>
              {allPicked ? "Bỏ chọn tất cả" : "Chọn tất cả"}
            </button>
          )}
        </div>
        <div className="max-h-[208px] overflow-y-auto divide-y divide-[#F0EEE6] dark:divide-gray-800">
          {loading ? (
            <p className="px-3 py-4 text-center type-meta text-[#9A9CA3]">Đang tải danh sách video...</p>
          ) : (
            <>
              {assignable.map((v) => {
                const picked = value.includes(v.sourceVideoId);
                return (
                  <label
                    key={v.sourceVideoId}
                    className={`grid grid-cols-[16px_minmax(0,1fr)_48px] items-center gap-3 px-3 py-2 cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50 ${picked ? "bg-[#0052CC]/[0.04]" : ""}`}
                  >
                    <input type="checkbox" checked={picked} onChange={() => toggle(v.sourceVideoId)} className="w-4 h-4 accent-[#0052CC]" />
                    <span className="min-w-0">
                      <span className="block type-ui text-[#16171C] dark:text-gray-100 truncate">{v.title}</span>
                      <span className="block type-caption text-[#9A9CA3] truncate">{(v.youtubeUrl || "").replace(/^https?:\/\//, "")}</span>
                    </span>
                    <span className="type-meta tabular-nums text-right text-[#6E7078]">{mmss(v.durationSec)}</span>
                  </label>
                );
              })}
              {assignable.length === 0 && (
                <p className="px-3 py-4 text-center type-meta text-[#9A9CA3]">{q ? "Không có video nào khớp." : "Chưa có video nào sẵn sàng để giao."}</p>
              )}
            </>
          )}
        </div>
      </div>
      {error && (
        <span className="mt-1 block type-caption" style={{ color: DANGER }}>
          {error}
        </span>
      )}
    </div>
  );
}

// Đồng bộ chia đều tổng mục tiêu của đợt cho tất cả nhiệm vụ (cả Speaker lẫn Reviewer) thuộc đợt đó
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

      const taskTitle = String(t.description || t.waveName || "").trim();
      const pairedRev = reviewTasks.find(
        (rt) =>
          Number(rt.recordingTaskId) === tId ||
          Number(rt.contributionTaskId) === tId ||
          (taskTitle && String(rt.description || "").trim() === `Duyệt · ${taskTitle}`)
      );
      if (pairedRev) {
        const revTaskId = Number(pairedRev.taskId || pairedRev.id);
        const revAssignees = (pairedRev.assignees || []).filter(
          (a) => String(a.role || "").toLowerCase() !== "taskmanager"
        );
        if (revAssignees.length > 0 && typeof taskService.setAssignments === "function") {
          await taskService.setAssignments(revTaskId, { assignments: [] }).catch(() => {});
          await taskService.updateTask(revTaskId, { targetQty: newTaskTarget }).catch((err) => console.warn(err));
          const baseRevTarget = Math.floor(newTaskTarget / revAssignees.length);
          const revRemainder = newTaskTarget % revAssignees.length;
          const revAssignmentsPayload = revAssignees.map((a, idx) => ({
            userId: Number(a.userId),
            targetQty: idx === 0 ? baseRevTarget + revRemainder : baseRevTarget,
          }));
          await taskService.setAssignments(revTaskId, { assignments: revAssignmentsPayload }).catch((err) => console.warn(err));
        } else {
          await taskService.updateTask(revTaskId, { targetQty: newTaskTarget }).catch((err) => console.warn(err));
        }
      }
    })
  );
}

function DateInputVN({ value, min, onChange, ariaLabel }) {
  const inputRef = useRef(null);
  const openPicker = () => {
    const el = inputRef.current;
    if (!el) return;
    if (typeof el.showPicker === "function") el.showPicker();
    else el.focus();
  };
  return (
    <div
      onClick={openPicker}
      className={`${INPUT} relative flex items-center justify-between gap-2 cursor-pointer tabular-nums`}
    >
      <span className={value ? "text-[#16171C] dark:text-white" : "text-[#9A9CA3]"}>
        {value ? formatDMY(value) : "dd/mm/yyyy"}
      </span>
      <Calendar className="w-4 h-4 shrink-0 text-[#9A9CA3]" aria-hidden="true" />
      <input
        ref={inputRef}
        type="date"
        aria-label={ariaLabel}
        min={min}
        value={value}
        onChange={onChange}
        className="absolute inset-0 w-full h-full opacity-0 cursor-pointer"
      />
    </div>
  );
}

function Field({ label, error, hint, children }) {
  return (
    <label className="block">
      <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">{label}</span>
      <div className="mt-1">{children}</div>
      {error ? (
        <span className="mt-1 block type-caption" style={{ color: DANGER }}>
          {error}
        </span>
      ) : (
        hint && <span className="mt-1 block type-caption text-[#9A9CA3]">{hint}</span>
      )}
    </label>
  );
}

function BatchDropdown({ value, options, topics, onChange, showCount = true, allowEmpty = false, emptyLabel = "Không gắn vào đợt nào" }) {
  const [open, setOpen] = useState(false);
  const ref = useRef(null);
  const selected = options.find((b) => String(b.batchId) === String(value));

  useEffect(() => {
    if (!open) return;
    const onDown = (e) => {
      if (ref.current && !ref.current.contains(e.target)) setOpen(false);
    };
    const onEsc = (e) => {
      if (e.key === "Escape") {
        e.stopPropagation();
        setOpen(false);
      }
    };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onEsc);
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onEsc);
    };
  }, [open]);

  const formatOption = (b) => {
    const label = b.waveNumber != null ? `Đợt ${b.waveNumber} · ${b.batchName}` : b.batchName;
    return showCount
      ? `${label} · ${topicName(b.domain, topics)} · ${fmt(b.counts.available)} câu sẵn sàng`
      : `${label} · ${topicName(b.domain, topics)}`;
  };

  return (
    <div ref={ref} className="relative">
      <button
        type="button"
        aria-haspopup="listbox"
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
        className={`${INPUT} flex items-center justify-between gap-2 text-left cursor-pointer`}
      >
        <span className={`truncate ${selected || allowEmpty ? "text-[#16171C] dark:text-white" : "text-[#9A9CA3]"}`}>
          {selected ? formatOption(selected) : allowEmpty ? emptyLabel : "Chọn đợt"}
        </span>
        <ChevronDown className={`w-4 h-4 shrink-0 text-[#9A9CA3] transition-transform duration-200 ${open ? "rotate-180" : ""}`} />
      </button>

      {open && (
        <ul
          role="listbox"
          className="dropdown-pop absolute z-40 left-0 right-0 top-11 max-h-60 overflow-y-auto p-1 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] shadow-[0_12px_32px_rgba(16,17,20,0.16)]"
        >
          {allowEmpty && (
            <li>
              <button
                type="button"
                role="option"
                aria-selected={!value}
                onClick={() => {
                  onChange("");
                  setOpen(false);
                }}
                className={`w-full flex items-center gap-2 px-2.5 py-2 rounded-lg type-ui text-left cursor-pointer ${
                  !value
                    ? "bg-[#0052CC]/[0.06] text-[#0B4FB3] dark:text-[#9DBDF2] font-label"
                    : "text-[#16171C] dark:text-gray-200 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                }`}
              >
                <span className="w-4 shrink-0">{!value && <Check className="w-4 h-4" />}</span>
                <span className="truncate">{emptyLabel}</span>
              </button>
            </li>
          )}
          {options.length === 0 && !allowEmpty ? (
            <li className="px-3 py-2.5 type-ui text-[#9A9CA3]">Không có đợt nào khả dụng.</li>
          ) : (
            options.map((b) => {
              const active = String(b.batchId) === String(value);
              return (
                <li key={b.batchId}>
                  <button
                    type="button"
                    role="option"
                    aria-selected={active}
                    onClick={() => {
                      onChange(String(b.batchId));
                      setOpen(false);
                    }}
                    className={`w-full flex items-center gap-2 px-2.5 py-2 rounded-lg type-ui text-left cursor-pointer ${
                      active
                        ? "bg-[#0052CC]/[0.06] text-[#0B4FB3] dark:text-[#9DBDF2] font-label"
                        : "text-[#16171C] dark:text-gray-200 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                    }`}
                  >
                    <span className="w-4 shrink-0">{active && <Check className="w-4 h-4" />}</span>
                    <span className="truncate">{formatOption(b)}</span>
                  </button>
                </li>
              );
            })
          )}
        </ul>
      )}
    </div>
  );
}

function CreateTaskForm({ batches, managers, topics, existingTasks, onCreate, onCancel }) {
  const [type, setType] = useState("Recording");
  const [form, setForm] = useState(emptyForm);
  const [touched, setTouched] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [assignableVideos, setAssignableVideos] = useState([]);
  const [loadingVideos, setLoadingVideos] = useState(false);

  useEffect(() => {
    if (type !== "Video") return;
    let cancelled = false;
    setLoadingVideos(true);
    taskService
      .getAssignableVideos()
      .then((res) => {
        if (cancelled) return;
        const list = Array.isArray(res) ? res : res?.items || [];
        setAssignableVideos(list);
      })
      .catch(() => {
        if (!cancelled) setAssignableVideos([]);
      })
      .finally(() => {
        if (!cancelled) setLoadingVideos(false);
      });
    return () => {
      cancelled = true;
    };
  }, [type]);

  const recordingWaveIds = new Set(
    existingTasks
      .filter((t) => t.batchId != null && t.status !== "Cancelled" && (t.taskType === "Recording" || t.status === "InProgress"))
      .map((t) => Number(t.batchId))
  );
  const batchOptions = batches.filter((b) => !recordingWaveIds.has(Number(b.batchId)) && b.counts.inTask === 0);
  const activeBatchOptions = type === "Contribution" ? batches : batchOptions;

  const set = (key) => (e) => setForm((f) => ({ ...f, [key]: e.target.value }));
  const changeType = (key) => {
    setType(key);
    setForm((f) => ({ ...f, batchId: "", videoIds: [] }));
    setTouched(false);
  };

  const batch = activeBatchOptions.find((b) => String(b.batchId) === form.batchId);
  const today = todayISO();
  const isStandaloneContribution = type === "Contribution" && !batch;
  const parsedQty = Number(form.targetQty);
  const effectiveTopic = batch?.domain || form.topic;

  const errors = {
    taskName: !form.taskName.trim() ? "Nhập tên nhiệm vụ." : "",
    managerId: !form.managerId ? "Chọn người quản lý." : "",
    startDate: !form.startDate ? "Chọn ngày bắt đầu." : form.startDate < today ? "Ngày bắt đầu phải từ hôm nay trở đi." : "",
    endDate: !form.endDate
      ? "Chọn ngày kết thúc."
      : form.startDate && form.endDate <= form.startDate
        ? "Ngày kết thúc phải sau ngày bắt đầu."
        : batch?.endDate && form.endDate > batch.endDate
          ? `Hạn kết thúc không được vượt quá ngày kết thúc của đợt (${formatDMY(batch.endDate)}).`
          : "",
    ...(type === "Video"
      ? {
          videoIds: form.videoIds.length === 0 ? "Chọn ít nhất 1 video." : "",
        }
      : type === "Recording"
        ? {
            batchId: !form.batchId ? "Chọn đợt câu." : "",
          }
        : {
            topic: !effectiveTopic ? "Chọn chủ đề." : "",
            targetQty: isStandaloneContribution && (!Number.isInteger(parsedQty) || parsedQty < 1) ? "Nhập số câu hợp lệ (≥ 1)." : "",
          }),
  };
  const show = (key) => (touched ? errors[key] : "");

  const submit = async (e) => {
    e.preventDefault();
    setTouched(true);
    if (Object.values(errors).some(Boolean) || submitting) return;

    setSubmitting(true);
    try {
      const taskName = form.taskName.trim();
      const deadlineIso = `${form.endDate}T23:59:59+07:00`;
      const managerIdNum = Number(form.managerId);

      if (type === "Video") {
        const defaultDomain = topics[0]?.code || "DailyLife";
        const selectedVideoIds = form.videoIds.map((id) => Number(id));
        const created = await taskService.createTask({
          waveId: null,
          taskType: "Video",
          domain: defaultDomain,
          description: taskName,
          targetQty: selectedVideoIds.length,
          deadline: deadlineIso,
          managerId: managerIdNum,
          assignedToUserId: managerIdNum,
          videoIds: selectedVideoIds,
        });
        const newTaskId = created?.summary?.taskId ?? created?.taskId;
        if (newTaskId) {
          await taskService.setTaskVideos(
            newTaskId,
            selectedVideoIds.map((sourceVideoId) => ({ sourceVideoId }))
          );
        }
        await onCreate();
        setForm(emptyForm());
        setTouched(false);
        toast.success("Đã tạo và giao nhiệm vụ video thành công.");
        return;
      }

      const domain = type === "Recording" ? batch.domain : effectiveTopic;

      let waveId = null;
      let waveTotalTarget = 2000;
      let initialTaskTarget = Math.max(1, Math.floor(Number(form.targetQty) || 100));

      if (type === "Recording") {
        waveId = Number(batch.batchId);
        waveTotalTarget = Number(batch.targetQty || 2000);
        const existingInWave = existingTasks.filter((t) => Number(t.batchId) === waveId && t.status !== "Cancelled");
        const newCount = existingInWave.length + 1;
        initialTaskTarget = Math.max(1, Math.floor(waveTotalTarget / newCount));
        await taskService.assignWave(waveId, managerIdNum);
      } else if (batch) {
        waveId = Number(batch.batchId);
        waveTotalTarget = Number(batch.targetQty || 2000);
        const existingInWave = existingTasks.filter((t) => Number(t.batchId) === waveId && t.status !== "Cancelled");
        const newCount = existingInWave.length + 1;
        initialTaskTarget = Math.max(1, Math.floor(waveTotalTarget / newCount));
        await taskService.assignWave(waveId, managerIdNum);
      }

      const createdTask = await taskService.createTask({
        waveId,
        taskType: type,
        domain,
        description: taskName,
        targetQty: initialTaskTarget,
        deadline: deadlineIso,
        managerId: managerIdNum,
        assignedToUserId: managerIdNum,
      });

      const createdTaskId = createdTask?.summary?.taskId ?? createdTask?.taskId;

      // Xóa phân công Reviewer tự động sinh từ BE trên task mới (cả trong chính task vừa tạo lẫn task Review ghép cặp)
      if (createdTaskId && typeof taskService.setAssignments === "function") {
        // 1. Giữ lại mỗi TaskManager nếu BE tự nhét Reviewer vào assignees của task chính
        const createdDetail = await taskService.getTaskById(createdTaskId).catch(() => null);
        const rawCreatedAssignees = createdDetail?.summary?.assignees || createdDetail?.assignees || createdTask?.summary?.assignees || createdTask?.assignees || [];
        const hasAutoReviewerOnMain = rawCreatedAssignees.some(
          (a) => String(a.role || "").toLowerCase() === "reviewer"
        );
        if (hasAutoReviewerOnMain) {
          const nonReviewerAssignees = rawCreatedAssignees
            .filter((a) => String(a.role || "").toLowerCase() !== "reviewer")
            .map((a) => ({
              userId: Number(a.userId),
              targetQty: a.targetQty ?? null,
            }));
          await taskService.setAssignments(Number(createdTaskId), { assignments: nonReviewerAssignees }).catch(() => {});
        }

        // 2. Xóa phân công trên task Review ghép cặp tự động sinh ra cho task mới này
        const afterCreateRes = await taskService.getTasks({ page: 1, pageSize: 500 }).catch(() => ({ items: [] }));
        const allTasksAfterCreate = afterCreateRes?.items || afterCreateRes || [];
        const autoReviewTasks = allTasksAfterCreate.filter((rt) => {
          if (rt.taskType !== "Review" || rt.status === "Cancelled") return false;
          const matchParentId =
            Number(rt.recordingTaskId) === Number(createdTaskId) ||
            Number(rt.contributionTaskId) === Number(createdTaskId);
          const matchWaveAndDesc =
            waveId != null &&
            Number(rt.waveId) === Number(waveId) &&
            (String(rt.description || "").includes(taskName) || Number(rt.taskId) > Number(createdTaskId));
          return matchParentId || matchWaveAndDesc;
        });

        await Promise.all(
          autoReviewTasks.map((rt) =>
            taskService.setAssignments(Number(rt.taskId || rt.id), { assignments: [] }).catch(() => {})
          )
        );
      }

      if (type === "Recording" && createdTaskId) {
        let remaining = initialTaskTarget;

        // 1. Ưu tiên nạp các câu nhập riêng của đợt trước (nếu có)
        let storedLinks = {};
        try {
          storedLinks = JSON.parse(localStorage.getItem("csl_wave_import_links") || "{}");
        } catch {
          storedLinks = {};
        }
        const linkedBatchId = storedLinks[String(waveId)]?.importBatchId ?? batch?.importBatchId ?? null;
        if (linkedBatchId != null) {
          const batchDetail = await adminService.getImportBatchDetail(linkedBatchId).catch(() => null);
          const batchScriptIds = Array.isArray(batchDetail?.scriptIds)
            ? batchDetail.scriptIds.map(Number).filter((id) => Number.isFinite(id) && id > 0)
            : Array.isArray(batchDetail?.scripts || batchDetail?.items)
              ? (batchDetail.scripts || batchDetail.items)
                  .map((s) => Number(s.scriptId ?? s.id))
                  .filter((id) => Number.isFinite(id) && id > 0)
              : [];

          if (batchScriptIds.length > 0) {
            const firstIds = batchScriptIds.slice(0, remaining);
            const directRes = await taskService
              .addTaskItems(createdTaskId, { scriptIds: firstIds })
              .catch(() => null);
            const directAdded = Number(directRes?.added ?? 0);
            if (directAdded > 0) {
              remaining = Math.max(0, remaining - directAdded);
            }
          }
        }

        // 2. Tự động bốc phần còn thiếu từ kho chung AdminTextData
        while (remaining > 0) {
          const batchCount = Math.min(1000, remaining);
          const fillRes = await taskService.addTaskItems(createdTaskId, {
            autoFill: true,
            count: batchCount,
            domain,
          });
          const addedCount = Number(fillRes?.added ?? 0);
          if (addedCount <= 0) break;
          remaining -= addedCount;
        }
      }

      if (waveId) {
        await rebalanceWaveTaskTargets(waveId, waveTotalTarget);
      }

      await onCreate();
      setForm(emptyForm());
      setTouched(false);
      toast.success("Đã tạo và giao nhiệm vụ thành công.");
    } catch (err) {
      toast.error(err?.response?.data?.title || err?.message || "Tạo nhiệm vụ thất bại.");
    } finally {
      setSubmitting(false);
    }
  };

  const span = form.startDate && form.endDate && form.endDate > form.startDate ? daysBetweenISO(form.startDate, form.endDate) : null;
  const periodError = show("startDate") || show("endDate");
  const period = (
    <div className="sm:col-span-2">
      <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">Thời gian thực hiện</span>
      <div className="mt-1 grid grid-cols-[minmax(0,1fr)_auto_minmax(0,1fr)] items-center gap-2">
        <DateInputVN ariaLabel="Ngày bắt đầu" min={today} value={form.startDate} onChange={set("startDate")} />
        <ArrowRight className="w-4 h-4 text-[#9A9CA3]" aria-hidden="true" />
        <DateInputVN ariaLabel="Ngày kết thúc" min={form.startDate || today} value={form.endDate} onChange={set("endDate")} />
      </div>
      {periodError ? (
        <span className="mt-1 block type-caption" style={{ color: DANGER }}>
          {periodError}
        </span>
      ) : (
        <span className="mt-1 block type-caption text-[#9A9CA3]">
          {span ? `Kéo dài ${span} ngày.` : "Bắt đầu mặc định là hôm nay; chọn ngày kết thúc."}
        </span>
      )}
    </div>
  );

  return (
    <form onSubmit={submit} noValidate className={`${CARD} w-full max-w-2xl max-h-[90vh] overflow-y-auto px-5 py-4`} onClick={(e) => e.stopPropagation()}>
      <div className="flex items-center justify-between">
        <p id="create-task-title" className="type-label font-label text-[#16171C] dark:text-gray-200">Tạo nhiệm vụ mới</p>
        <button type="button" onClick={onCancel} aria-label="Đóng" className="p-1 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer">
          <X className="w-4 h-4" />
        </button>
      </div>

      <div role="radiogroup" aria-label="Loại task" className="mt-3 grid grid-cols-1 sm:grid-cols-3 gap-2">
        {TYPES.map((t) => {
          const active = type === t.key;
          const Icon = t.icon;
          return (
            <button
              key={t.key}
              type="button"
              role="radio"
              aria-checked={active}
              onClick={() => changeType(t.key)}
              className={`text-left px-3.5 py-3 rounded-xl border transition-colors cursor-pointer ${
                active ? "border-[#0052CC] bg-[#0052CC]/[0.05]" : "border-[#E5E2D8] dark:border-gray-700 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
              }`}
            >
              <span className="flex items-center gap-2 type-ui font-label" style={{ color: active ? ADMIN_ACCENT : undefined }}>
                <Icon className="w-4 h-4" /> {t.label}
              </span>
              <span className="mt-0.5 block type-caption text-[#9A9CA3]">{t.hint}</span>
            </button>
          );
        })}
      </div>

      <div className="mt-4 grid grid-cols-1 sm:grid-cols-2 gap-3">
        <div className="sm:col-span-2">
          <Field label="Tên nhiệm vụ" error={show("taskName")}>
            <input
              maxLength={200}
              value={form.taskName}
              onChange={set("taskName")}
              placeholder={
                type === "Recording"
                  ? "Ghi âm câu công nghệ tháng 12"
                  : type === "Video"
                    ? "Duyệt video hội thoại tháng 12"
                    : "Câu về đời sống văn phòng"
              }
              className={INPUT}
            />
          </Field>
        </div>

        <div className="sm:col-span-2">
          {type === "Video" ? (
            <VideoPicker
              videos={assignableVideos}
              loading={loadingVideos}
              value={form.videoIds}
              onChange={(ids) => setForm((f) => ({ ...f, videoIds: ids }))}
              error={show("videoIds")}
            />
          ) : type === "Recording" ? (
            <Field
              label="Lấy câu từ đợt"
              error={show("batchId")}
              hint="Chọn đợt trong kho để lấy câu cho nhiệm vụ ghi âm."
            >
              <BatchDropdown
                value={form.batchId}
                options={batchOptions}
                topics={topics}
                onChange={(val) => setForm((f) => ({ ...f, batchId: val }))}
              />
            </Field>
          ) : (
            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
              <Field
                label="Chủ đề"
                error={show("topic")}
                hint={batch ? "Tự động lấy theo chủ đề của đợt đã chọn." : undefined}
              >
                <select
                  disabled={Boolean(batch)}
                  value={batch ? (batch.domain || "") : form.topic}
                  onChange={set("topic")}
                  className={`${INPUT} ${batch ? "opacity-60 cursor-not-allowed" : "cursor-pointer"}`}
                >
                  <option value="">Chọn chủ đề</option>
                  {topics.map((t) => (
                    <option key={t.code} value={t.code}>
                      {t.name}
                    </option>
                  ))}
                </select>
              </Field>
              <Field
                label="Số câu cần đóng góp"
                error={show("targetQty")}
                hint={
                  batch
                    ? `Tự động chia theo chỉ tiêu của đợt (${fmt(batch.targetQty)} câu).`
                    : "Nhập tổng số câu cần speaker đóng góp."
                }
              >
                <input
                  type="number"
                  min={1}
                  step={1}
                  disabled={Boolean(batch)}
                  value={batch ? String(batch.targetQty ?? 2000) : form.targetQty}
                  onChange={set("targetQty")}
                  placeholder="100"
                  className={`${INPUT} tabular-nums ${batch ? "opacity-60 cursor-not-allowed" : ""}`}
                />
              </Field>
              <div className="sm:col-span-2">
                <Field
                  label="Gắn vào đợt (tùy chọn)"
                  hint="Để trống nếu đóng góp câu độc lập không gắn vào đợt nào."
                >
                  <BatchDropdown
                    value={form.batchId}
                    options={batches}
                    topics={topics}
                    showCount={false}
                    allowEmpty
                    emptyLabel="Không gắn vào đợt nào"
                    onChange={(val) => {
                      const picked = batches.find((b) => String(b.batchId) === String(val));
                      setForm((f) => ({
                        ...f,
                        batchId: val,
                        topic: picked?.domain ? picked.domain : f.topic,
                      }));
                    }}
                  />
                </Field>
              </div>
            </div>
          )}
        </div>

        <div className="sm:col-span-2">
          <Field label="Giao cho" error={show("managerId")}>
            <select value={form.managerId} onChange={set("managerId")} className={`${INPUT} cursor-pointer`}>
              <option value="">Chọn quản lý</option>
              {managers.map((m) => (
                <option key={m.userId} value={m.userId}>
                  {m.fullName}
                </option>
              ))}
            </select>
          </Field>
        </div>

        {period}
      </div>

      <div className="mt-4 flex justify-end gap-2">
        <button
          type="button"
          onClick={onCancel}
          disabled={submitting}
          className="h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer disabled:opacity-50"
        >
          Huỷ
        </button>
        <button
          type="submit"
          disabled={submitting}
          style={{ backgroundColor: ADMIN_ACCENT }}
          className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50"
        >
          <Check className="w-4 h-4" /> {submitting ? "Đang giao..." : "Tạo và giao"}
        </button>
      </div>
    </form>
  );
}

// Tính tiến độ đã hoàn thành thực sự của từng Speaker từ TaskDetailDto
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

// Tính tiến độ đã hoàn thành thực sự của từng Reviewer từ GET /api/recordings + fallback từ detail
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

// Gom danh sách Reviewer duyệt video từ TaskVideoDto (GET /api/tasks/{id}/videos)
function buildVideoReviewersFromTaskVideos(videos, existingReviewers = []) {
  if (!videos?.length) return existingReviewers;

  const byUser = new Map();
  for (const r of existingReviewers) {
    if (r.userId != null) {
      byUser.set(Number(r.userId), {
        userId: Number(r.userId),
        fullName: r.fullName,
        targetQty: 0,
        done: 0,
      });
    }
  }

  let hasAssigned = false;
  for (const v of videos) {
    if (v.status === "Reassigned" || v.status === "Cancelled") continue;
    const revId = v.transcriptReviewerUserId ?? v.reviewerUserId ?? v.labelsReviewerUserId;
    const revName = v.transcriptReviewerName || v.reviewerName || v.labelsReviewerName;
    if (revId != null) {
      hasAssigned = true;
      const uid = Number(revId);
      const entry = byUser.get(uid) || {
        userId: uid,
        fullName: revName || `Reviewer #${uid}`,
        targetQty: 0,
        done: 0,
      };
      entry.targetQty += 1;
      if (v.status === "Reviewed" || v.status === "Approved") {
        entry.done += 1;
      }
      byUser.set(uid, entry);
    }
  }

  return hasAssigned ? Array.from(byUser.values()) : existingReviewers;
}

export default function AdminAssignTasks() {
  const [creating, setCreating] = useState(false);
  const [tasks, setTasks] = useState([]);
  const [batches, setBatches] = useState([]);
  const [managers, setManagers] = useState([]);
  const [topics, setTopics] = useState([]);
  const loadedDetailsRef = useRef(new Set());

  const loadAll = useCallback(async (allowAutoSync = true) => {
    try {
      const [tasksRes, wavesRes, managersRes, topicsRes] = await Promise.all([
        taskService.getTasks({ page: 1, pageSize: 200 }),
        taskService.getWaves({ page: 1, pageSize: 200 }),
        adminService.getUsers({ role: "TaskManager", status: "Active", page: 1, pageSize: 100 }),
        adminService.getTopics(),
      ]);

      loadedDetailsRef.current.clear();

      const rawTasks = tasksRes?.items || tasksRes || [];
      const rawWaves = wavesRes?.items || wavesRes || [];
      const sortedWaves = [...rawWaves].sort((a, b) => Number(a.waveId || a.id) - Number(b.waveId || b.id));
      const waveNumberMap = new Map(sortedWaves.map((w, idx) => [Number(w.waveId || w.id), idx + 1]));
      const waveMap = new Map(sortedWaves.map((w) => [Number(w.waveId || w.id), w]));

      const activeManagers = managersRes?.items || managersRes || [];
      const managerMap = new Map(activeManagers.map((m) => [m.userId, m.fullName]));
      const activeTopics = (Array.isArray(topicsRes) ? topicsRes : topicsRes?.items || []).filter((t) => t.isActive !== false);

      setManagers(activeManagers);
      setTopics(activeTopics);

      const waveBatches = sortedWaves.map((w, idx) => {
        const wId = Number(w.waveId || w.id);
        const target = w.targetQty ?? 0;
        const done = w.doneQty ?? w.completedQty ?? w.progress?.done ?? 0;
        const inTask = w.assignedQty ?? w.inTaskQty ?? (w.status === "InProgress" ? Math.max(0, target - done) : 0);
        const available = Math.max(0, target - done - inTask);
        return {
          batchId: wId,
          waveNumber: idx + 1,
          batchName: w.waveName,
          domain: w.domain,
          targetQty: target,
          startDate: (w.startDate || "").slice(0, 10),
          endDate: (w.endDate || "").slice(0, 10),
          counts: { recorded: done, inTask, locked: 0, available },
        };
      });
      setBatches(waveBatches);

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

      const videoTasks = visibleTasks.filter((t) => t.taskType === "Video");
      const videoEntries = await Promise.all(
        videoTasks.map(async (vt) => {
          try {
            const list = await taskService.getTaskVideos(vt.taskId);
            const arr = Array.isArray(list) ? list : list?.items || [];
            return [Number(vt.taskId), arr.filter((v) => v.status !== "Reassigned" && v.status !== "Cancelled")];
          } catch {
            return [Number(vt.taskId), []];
          }
        })
      );
      const videosByTaskId = new Map(videoEntries);

      const mappedTasks = visibleTasks
        .map((t) => {
          const hasWave = t.waveId != null;
          const wId = hasWave ? Number(t.waveId) : null;
          const wave = hasWave ? waveMap.get(wId) || null : null;
          const managerId =
            t.managerId ??
            wave?.assignedToUserId ??
            wave?.managerId ??
            wave?.ownerUserId ??
            t.assignedToUserId ??
            t.assignedByUserId ??
            t.createdBy;
          const managerName =
            t.managerName ||
            wave?.assignedToFullName ||
            wave?.assignedToName ||
            wave?.managerName ||
            wave?.ownerName ||
            wave?.assignedTo?.fullName ||
            t.assignedToFullName ||
            t.assignedToName ||
            (managerId != null ? managerMap.get(Number(managerId)) : null) ||
            activeManagers[0]?.fullName ||
            "Chưa gán";

          const isVideoTask = t.taskType === "Video";
          const taskTitle = t.description || t.waveName || null;

          const pairedReviewTask = !isVideoTask
            ? (pairedReviewByParentId.get(Number(t.taskId)) ||
               reviewTasksAll.find(
                 (rt) =>
                   Number(rt.waveId ?? 0) === Number(wId ?? 0) &&
                   String(rt.description || "").trim() === `Duyệt · ${taskTitle || ""}`.trim()
               ) ||
               null)
            : null;

          const people = (t.assignees || [])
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

          const taskVideos = isVideoTask ? (videosByTaskId.get(Number(t.taskId)) || t.videos || []) : [];

          const assignees = isVideoTask
            ? []
            : people.filter((p) => String(p.role || "").toLowerCase() !== "reviewer");

          const reviewers = isVideoTask
            ? buildVideoReviewersFromTaskVideos(taskVideos, people)
            : (pairedReviewPeople.length > 0
                ? pairedReviewPeople
                : rawReviewers.length > 0
                  ? rawReviewers
                  : people.filter((p) => String(p.role || "").toLowerCase() === "reviewer"));

          return {
            taskId: t.taskId,
            reviewTaskId: pairedReviewTask ? Number(pairedReviewTask.taskId) : null,
            reviewTargetQty: pairedReviewTask ? Number(pairedReviewTask.progress?.targetQty ?? pairedReviewTask.targetQty ?? 0) : null,
            taskType: t.taskType,
            batchId: wId,
            waveNumber: hasWave ? (waveNumberMap.get(wId) ?? null) : null,
            batchName: hasWave ? (t.waveName || wave?.waveName || null) : null,
            batchTargetQty: hasWave ? Number(wave?.targetQty ?? 2000) : 0,
            batchStartDate: hasWave ? (wave?.startDate || wave?.createdAt || "").slice(0, 10) : "",
            batchEndDate: hasWave ? (wave?.endDate || wave?.deadline || "").slice(0, 10) : "",
            domain: t.domain,
            taskName: taskTitle,
            managerName,
            status: t.status,
            startDate: (wave?.startDate || t.createdAt || "").slice(0, 10),
            deadline: (t.deadline || "").slice(0, 10),
            createdAt: t.createdAt,
            progress: {
              targetQty: isVideoTask ? (taskVideos.length || t.progress?.targetQty || 0) : (t.progress?.targetQty ?? 0),
              done: t.progress?.done ?? 0,
              submitted: t.progress?.submitted ?? t.progress?.done ?? 0,
            },
            assignees,
            reviewers,
            videos: taskVideos,
          };
        })
        .sort((a, b) => {
          const wa = a.waveNumber ?? a.batchId ?? Number.MAX_SAFE_INTEGER;
          const wb = b.waveNumber ?? b.batchId ?? Number.MAX_SAFE_INTEGER;
          if (wa !== wb) return wa - wb;
          return Number(a.taskId) - Number(b.taskId);
        });

      // Tự động đồng bộ lại nếu chỉ tiêu đợt đã được chỉnh sửa hoặc task Review chưa chia đều khớp với task cha
      if (allowAutoSync) {
        const wavesToRebalance = [];
        for (const w of sortedWaves) {
          const wId = Number(w.waveId || w.id);
          const waveTarget = Number(w.targetQty || 0);
          const activeWaveTasks = mappedTasks.filter((t) => Number(t.batchId) === wId && t.status !== "Cancelled");
          if (activeWaveTasks.length > 0 && waveTarget > 0) {
            const sumTaskTargets = activeWaveTasks.reduce((acc, t) => acc + Number(t.progress?.targetQty || 0), 0);
            const hasOutOfSyncReview = activeWaveTasks.some(
              (t) =>
                (t.reviewers?.length > 0 &&
                  t.reviewers.reduce((s, r) => s + Number(r.targetQty || 0), 0) !== Number(t.progress?.targetQty || 0)) ||
                (t.reviewTargetQty != null && t.reviewTargetQty !== Number(t.progress?.targetQty || 0))
            );
            if (sumTaskTargets !== waveTarget || hasOutOfSyncReview) {
              wavesToRebalance.push({ waveId: wId, waveTarget });
            }
          }
        }

        if (wavesToRebalance.length > 0) {
          await Promise.all(
            wavesToRebalance.map(({ waveId, waveTarget }) => rebalanceWaveTaskTargets(waveId, waveTarget))
          );
          await loadAll(false);
          return;
        }
      }

      setTasks(mappedTasks);
    } catch (err) {
      toast.error(err?.response?.data?.title || "Không tải được danh sách nhiệm vụ.");
    }
  }, []);

  // Khi bấm mở rộng 1 dòng, gọi GET /api/tasks/{id}, GET /api/tasks/{id}/videos (nếu là Video) và GET /api/recordings
  const handleExpandTask = useCallback(async (task) => {
    if (!task || loadedDetailsRef.current.has(task.taskId)) return;
    loadedDetailsRef.current.add(task.taskId);

    try {
      const fetchRecordings =
        adminService.getRecordings || adminService.getAudioRecords || (() => Promise.resolve([]));

      const isVideoTask = task.taskType === "Video";

      const [detail, recordingsRes, taskVideosRes] = await Promise.all([
        taskService.getTaskById(task.taskId),
        !isVideoTask && task.reviewers?.length > 0
          ? fetchRecordings({ waveId: task.batchId || undefined, page: 1, pageSize: 2000 }).catch(() => [])
          : Promise.resolve([]),
        isVideoTask
          ? taskService.getTaskVideos(task.taskId).catch(() => [])
          : Promise.resolve(null),
      ]);

      const rawRecordings = recordingsRes?.items || recordingsRes || [];
      const scriptIdsSet = new Set(
        (detail?.items || [])
          .map((it) => it.scriptId)
          .filter((id) => id != null)
      );

      setTasks((prev) =>
        prev.map((item) => {
          if (item.taskId !== task.taskId) return item;
          const fallbackDone = detail?.summary?.progress?.done ?? item.progress?.done ?? 0;

          if (item.taskType === "Video") {
            const videoList = Array.isArray(taskVideosRes) ? taskVideosRes : taskVideosRes?.items || [];
            const activeVideos = videoList.filter((v) => v.status !== "Reassigned" && v.status !== "Cancelled");
            return {
              ...item,
              videos: activeVideos,
              assignees: [],
              reviewers: buildVideoReviewersFromTaskVideos(activeVideos, item.reviewers),
            };
          }

          return {
            ...item,
            assignees: computeSpeakerFromDetail(item.assignees, detail),
            reviewers: item.reviewers?.length > 0
              ? computeReviewerFromRecordings(
                  item.reviewers,
                  rawRecordings,
                  scriptIdsSet,
                  item.batchId,
                  fallbackDone
                )
              : item.reviewers,
          };
        })
      );
    } catch {
      loadedDetailsRef.current.delete(task.taskId);
    }
  }, []);

  useEffect(() => {
    loadAll();
  }, [loadAll]);

  useEffect(() => {
    if (!creating) return;
    const esc = (e) => e.key === "Escape" && setCreating(false);
    document.addEventListener("keydown", esc);
    return () => document.removeEventListener("keydown", esc);
  }, [creating]);

  const handleExtend = async (taskId, deadline) => {
    try {
      await taskService.updateTask(taskId, { deadline: `${deadline}T23:59:59+07:00` });
      await loadAll();
      const [y, m, d] = deadline.split("-");
      toast.success(`Đã gia hạn task đến ${d}/${m}/${y}.`);
    } catch (err) {
      toast.error(err?.response?.data?.title || "Gia hạn task thất bại.");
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
      toast.error(err?.response?.data?.title || "Đổi tên task thất bại!");
      return false;
    }
  };

  const handleChangeStatus = async (task, targetStatus) => {
    if (!task) return false;
    if (task.view === "overdue") {
      toast.error("Nhiệm vụ đang trễ hạn. Vui lòng gia hạn sang Đang làm trước khi đổi trạng thái.");
      return false;
    }
    if (task.view === "cancelled") {
      toast.error("Nhiệm vụ đã huỷ, không thể đổi trạng thái.");
      return false;
    }

    try {
      if (targetStatus === "Cancelled") {
        await taskService.cancelTask(task.taskId);
      } else {
        await taskService.updateTask(task.taskId, { status: targetStatus });
      }
      await loadAll();
      const label =
        targetStatus === "Completed"
          ? "Hoàn thành"
          : targetStatus === "InProgress"
            ? "Đang làm"
            : "Đã huỷ";
      toast.success(`Đã cập nhật trạng thái sang "${label}".`);
      return true;
    } catch (err) {
      toast.error(err?.response?.data?.title || "Cập nhật trạng thái thất bại!");
      return false;
    }
  };

  const handleDeleteTask = async (task) => {
    try {
      if (task.batchId) {
        await taskService.deleteTaskFromWave(task.batchId, task.taskId);
        await rebalanceWaveTaskTargets(task.batchId, task.batchTargetQty || 2000);
      } else {
        await taskService.deleteTask(task.taskId);
      }
      await loadAll();
      toast.success("Đã xóa nhiệm vụ thành công!");
    } catch (err) {
      toast.error(err?.response?.data?.title || "Xóa nhiệm vụ thất bại!");
    }
  };

  const handleCreate = async () => {
    await loadAll();
    setCreating(false);
  };

  return (
    <div className="w-full h-full min-h-0 flex flex-col gap-3 text-left font-sans p-1">
      <AssignedTaskList
        tasks={tasks}
        topics={topics}
        onCreate={() => setCreating(true)}
        onExtend={handleExtend}
        onExpand={handleExpandTask}
        onRenameTask={handleRenameTask}
        onDeleteTask={handleDeleteTask}
        onChangeStatus={handleChangeStatus}
      />

      {creating && (
        <div
          role="dialog"
          aria-modal="true"
          aria-labelledby="create-task-title"
          className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/40"
          onClick={() => setCreating(false)}
        >
          <CreateTaskForm
            batches={batches}
            managers={managers}
            topics={topics}
            existingTasks={tasks}
            onCreate={handleCreate}
            onCancel={() => setCreating(false)}
          />
        </div>
      )}
    </div>
  );
}
