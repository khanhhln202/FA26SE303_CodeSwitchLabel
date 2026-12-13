import { useCallback, useEffect, useRef, useState } from "react";
import AssignedTaskList from "./AssignedTaskList";
import { toast } from "sonner";
import { ArrowRight, Calendar, Check, ChevronDown, Clapperboard, MessageSquarePlus, Mic, Search, X } from "lucide-react";
import { ADMIN_ACCENT, DANGER } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { taskService } from "../../../services/taskService";
import { topicName } from "../AdminRecordingBatches/batchHelpers";

const TYPES = [
  { key: "Recording", label: "Ghi âm", icon: Mic, hint: "Lấy câu sẵn sàng từ kho hoặc kho tự do theo Domain để speaker ghi âm." },
  { key: "Contribution", label: "Câu đóng góp", icon: MessageSquarePlus, hint: "Speaker viết câu mới theo chủ đề, duyệt xong đưa vào kho." },
  { key: "Video", label: "Video hội thoại", icon: Clapperboard, hint: "Duyệt câu cắt từ video đang có." },
];

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT =
  "w-full h-10 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]";

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
const formatDMY = (iso) => (iso && iso.length >= 10 ? iso.slice(0, 10).split("-").reverse().join("/") : "");
const mmss = (sec = 0) => `${Math.floor(sec / 60)}:${String(Math.round(sec % 60)).padStart(2, "0")}`;

const todayISO = () => {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
};
const daysBetweenISO = (a, b) => Math.round((new Date(`${b}T00:00:00`) - new Date(`${a}T00:00:00`)) / 86400000);

const emptyForm = () => ({ managerId: "", startDate: todayISO(), endDate: "", batchId: "", freeDomain: "", topic: "", taskName: "", targetQty: "100", videoIds: [] });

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
                    className={`grid grid-cols-[16px_minmax(0,1fr)_48px] items-center gap-3 px-3 py-2 cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50 ${picked ? "bg-[#15803D]/[0.04]" : ""}`}
                  >
                    <input type="checkbox" checked={picked} onChange={() => toggle(v.sourceVideoId)} className="w-4 h-4 accent-[#15803D]" />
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
    const label = b.waveNumber != null ? `Kho ${b.waveNumber} · ${b.batchName}` : b.batchName;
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
          {selected ? formatOption(selected) : allowEmpty ? emptyLabel : "Chọn kho"}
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
                    ? "bg-[#15803D]/[0.06] text-[#15803D] dark:text-[#86EFAC] font-label"
                    : "text-[#16171C] dark:text-gray-200 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                }`}
              >
                <span className="w-4 shrink-0">{!value && <Check className="w-4 h-4" />}</span>
                <span className="truncate">{emptyLabel}</span>
              </button>
            </li>
          )}
          {options.length === 0 && !allowEmpty ? (
            <li className="px-3 py-2.5 type-ui text-[#9A9CA3]">Không có kho nào khả dụng.</li>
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
                        ? "bg-[#15803D]/[0.06] text-[#15803D] dark:text-[#86EFAC] font-label"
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

function CreateTaskForm({ batches, domainPools = [], managers, topics, existingTasks, onCreate, onCancel }) {
  const [type, setType] = useState("Recording");
  const [recordingSource, setRecordingSource] = useState("wave");
  const [form, setForm] = useState(emptyForm);
  const [touched, setTouched] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [assignableVideos, setAssignableVideos] = useState([]);
  const [loadingVideos, setLoadingVideos] = useState(false);

  useEffect(() => {
    if (type !== "Video") return;
    let cancelled = false;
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

  const batchOptions = batches;

  const set = (key) => (e) => setForm((f) => ({ ...f, [key]: e.target.value }));
  const changeType = (key) => {
    if (key !== type) setLoadingVideos(key === "Video");
    setType(key);
    setRecordingSource("wave");
    setForm((f) => ({ ...f, batchId: "", freeDomain: "", targetQty: "100", videoIds: [] }));
    setTouched(false);
  };

  const batch = form.batchId ? batchOptions.find((b) => String(b.batchId) === form.batchId) : null;
  const selectedFreePool = type === "Recording" && recordingSource === "freeDomain"
    ? domainPools.find((p) => p.domain === form.freeDomain) || null
    : null;
  const today = todayISO();
  const parsedQty = Number(form.targetQty);

  const errors = {
    taskName: !form.taskName.trim() ? "Nhập tên nhiệm vụ." : "",
    managerId: !form.managerId ? "Chọn người quản lý." : "",
    startDate: !form.startDate ? "Chọn ngày bắt đầu." : form.startDate < today ? "Ngày bắt đầu phải từ hôm nay trở đi." : "",
    endDate: !form.endDate
      ? "Chọn ngày kết thúc."
      : form.startDate && form.endDate <= form.startDate
        ? "Ngày kết thúc phải sau ngày bắt đầu."
        : "",
    ...(type === "Video"
      ? {
          videoIds: form.videoIds.length === 0 ? "Chọn ít nhất 1 video." : "",
        }
      : type === "Recording"
        ? {
            ...(recordingSource === "wave"
              ? { batchId: !form.batchId ? "Chọn kho." : "" }
              : { freeDomain: !form.freeDomain ? "Chọn Domain kho tự do." : "" }),
            targetQty: !Number.isInteger(parsedQty) || parsedQty < 1 ? "Nhập chỉ tiêu." : "",
          }
        : {
            topic: !batch && !form.topic ? "Chọn chủ đề hoặc chọn kho." : "",
            targetQty: !Number.isInteger(parsedQty) || parsedQty < 1 ? "Nhập số câu cần đóng góp." : "",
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
          startDate: form.startDate || todayISO(),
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

      const isFreeDomainRecording = type === "Recording" && recordingSource === "freeDomain";
      const domain = isFreeDomainRecording
        ? form.freeDomain
        : batch
          ? batch.domain
          : form.topic;
      const waveId = isFreeDomainRecording
        ? null
        : batch
          ? Number(batch.batchId)
          : null;
      const taskTargetQty = Math.max(1, Math.floor(Number(form.targetQty) || 100));

      if (waveId) {
        await taskService.assignWave(waveId, managerIdNum);
      }

      const createdTask = await taskService.createTask({
        waveId,
        startDate: form.startDate || todayISO(),
        taskType: type,
        domain,
        description: taskName,
        targetQty: taskTargetQty,
        deadline: deadlineIso,
        managerId: managerIdNum,
        assignedToUserId: managerIdNum,
        ...(isFreeDomainRecording ? { freePoolOnly: true } : {}),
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

      if (type === "Recording" && waveId && createdTaskId) {
        let remaining = taskTargetQty;

        // 0. Thu thập toàn bộ scriptId đã nằm trong các task đang hoạt động thuộc đợt này để tránh bốc trùng
        const usedScriptIds = new Set();
        const priorWaveTasks = (existingTasks || []).filter(
          (t) =>
            Number(t.batchId ?? t.waveId) === Number(waveId) &&
            Number(t.taskId) !== Number(createdTaskId) &&
            t.taskType !== "Review" &&
            t.status !== "Cancelled"
        );
        if (priorWaveTasks.length > 0) {
          const priorDetails = await Promise.all(
            priorWaveTasks.map((pt) => taskService.getTaskById(pt.taskId).catch(() => null))
          );
          for (const pd of priorDetails) {
            for (const it of pd?.items || []) {
              const sid = Number(it.scriptId ?? it.id);
              if (Number.isFinite(sid) && sid > 0) usedScriptIds.add(sid);
            }
          }
        }

        // 1. Lấy toàn bộ danh sách câu thuộc đợt (đủ số trang) và lọc bỏ các câu đã thuộc task khác
        const firstWaveScriptsRes = await taskService
          .getAdminRecordingBatchScripts(waveId, { page: 1, pageSize: 500 })
          .catch(() => null);
        let rawWaveScripts = Array.isArray(firstWaveScriptsRes)
          ? firstWaveScriptsRes
          : firstWaveScriptsRes?.items || [];
        const totalWaveScripts = Number(
          firstWaveScriptsRes?.totalCount ?? firstWaveScriptsRes?.total ?? rawWaveScripts.length
        );
        const waveScriptsPageSize = Number(firstWaveScriptsRes?.pageSize || rawWaveScripts.length || 500);
        const totalWaveScriptPages =
          Number(firstWaveScriptsRes?.totalPages) || Math.ceil(totalWaveScripts / Math.max(1, waveScriptsPageSize));
        if (rawWaveScripts.length < totalWaveScripts && totalWaveScriptPages > 1) {
          const extraReqs = [];
          for (let p = 2; p <= totalWaveScriptPages; p += 1) {
            extraReqs.push(
              taskService.getAdminRecordingBatchScripts(waveId, { page: p, pageSize: 500 }).catch(() => null)
            );
          }
          const extraRes = await Promise.all(extraReqs);
          for (const res of extraRes) {
            const items = Array.isArray(res) ? res : res?.items || [];
            rawWaveScripts = rawWaveScripts.concat(items);
          }
        }

        const availableWaveScriptIds = rawWaveScripts
          .filter((s) => {
            const sid = Number(s.scriptId ?? s.id);
            if (!Number.isFinite(sid) || sid <= 0 || usedScriptIds.has(sid)) return false;
            if (s.taskId != null && Number(s.taskId) !== Number(createdTaskId)) return false;
            return String(s.inventoryStatus || s.status || "Available").toLowerCase() === "available";
          })
          .map((s) => Number(s.scriptId ?? s.id));

        if (availableWaveScriptIds.length > 0) {
          const pickedIds = availableWaveScriptIds.slice(0, remaining);
          for (let i = 0; i < pickedIds.length && remaining > 0; i += 1000) {
            const chunk = pickedIds.slice(i, i + 1000);
            const directRes = await taskService
              .addTaskItems(createdTaskId, { scriptIds: chunk })
              .catch(() => null);
            const directAdded = Number(directRes?.added ?? 0);
            if (directAdded > 0) {
              chunk.forEach((id) => usedScriptIds.add(id));
              remaining = Math.max(0, remaining - directAdded);
            }
          }
        }

        // 2. Nếu chưa đủ, kiểm tra các câu nhập riêng liên kết với đợt (nếu có)
        if (remaining > 0) {
          let storedLinks = {};
          try {
            storedLinks = JSON.parse(localStorage.getItem("csl_wave_import_links") || "{}");
          } catch {
            storedLinks = {};
          }
          const linkedBatchId = storedLinks[String(waveId)]?.importBatchId ?? batch?.importBatchId ?? null;
          if (linkedBatchId != null) {
            const batchDetail = await adminService.getImportBatchDetail(linkedBatchId).catch(() => null);
            const batchScriptIds = (
              Array.isArray(batchDetail?.scriptIds)
                ? batchDetail.scriptIds.map(Number)
                : Array.isArray(batchDetail?.scripts || batchDetail?.items)
                  ? (batchDetail.scripts || batchDetail.items).map((s) => Number(s.scriptId ?? s.id))
                  : []
            ).filter((id) => Number.isFinite(id) && id > 0 && !usedScriptIds.has(id));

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
        }

        if (remaining > 0) {
          try {
            while (remaining > 0) {
              const fillRes = await taskService.addTaskItems(createdTaskId, {
                autoFill: { count: Math.min(1000, remaining), domain },
              });
              const added = Number(fillRes?.added ?? 0);
              remaining = Math.max(0, remaining - added);
              if (added === 0) break;
            }
          } catch (err) {
            console.warn("Không thể tự lấy đủ câu từ kho:", err);
          }
        }

        if (remaining > 0) {
          toast.warning(`Đã tạo task, nhưng còn thiếu ${fmt(remaining)} câu chưa giao.`);
        } else {
          toast.success("Đã tạo và giao nhiệm vụ thành công.");
        }
      }

      await onCreate();
      setForm(emptyForm());
      setTouched(false);
      if (type !== "Recording" || !createdTaskId) toast.success("Đã tạo và giao nhiệm vụ thành công.");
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
                active ? "border-[#15803D] bg-[#15803D]/[0.05]" : "border-[#E5E2D8] dark:border-gray-700 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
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
            <div className="space-y-3">
              <div>
                <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">Nguồn lấy câu</span>
                <div className="mt-1 grid grid-cols-2 gap-2">
                  <button
                    type="button"
                    onClick={() => {
                      setRecordingSource("wave");
                      setForm((f) => ({ ...f, freeDomain: "" }));
                    }}
                    className={`px-3 py-2 rounded-xl border text-left type-ui transition-colors cursor-pointer ${
                      recordingSource === "wave"
                        ? "border-[#15803D] bg-[#15803D]/[0.05] text-[#15803D] font-label"
                        : "border-[#E5E2D8] dark:border-gray-700 text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                    }`}
                  >
                    Kho (Đợt / Wave)
                  </button>
                  <button
                    type="button"
                    onClick={() => {
                      setRecordingSource("freeDomain");
                      setForm((f) => ({ ...f, batchId: "" }));
                    }}
                    className={`px-3 py-2 rounded-xl border text-left type-ui transition-colors cursor-pointer ${
                      recordingSource === "freeDomain"
                        ? "border-[#15803D] bg-[#15803D]/[0.05] text-[#15803D] font-label"
                        : "border-[#E5E2D8] dark:border-gray-700 text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                    }`}
                  >
                    Kho tự do theo Domain
                  </button>
                </div>
              </div>

              {recordingSource === "wave" ? (
                <Field
                  label="Lấy câu từ kho"
                  error={show("batchId")}
                  hint="Ưu tiên câu trong kho; nếu thiếu, task tự lấy thêm câu dùng được ngoài kho."
                >
                  <BatchDropdown
                    value={form.batchId}
                    options={batchOptions}
                    topics={topics}
                    onChange={(val) => {
                      setForm((f) => ({ ...f, batchId: val }));
                    }}
                  />
                </Field>
              ) : (
                <Field
                  label="Chọn Domain kho tự do"
                  error={show("freeDomain")}
                  hint="Lấy câu từ kho đóng góp tự do đã duyệt thuộc Domain đã chọn."
                >
                  <select
                    value={form.freeDomain}
                    onChange={set("freeDomain")}
                    className={`${INPUT} cursor-pointer`}
                  >
                    <option value="">Chọn Domain</option>
                    {domainPools.map((p) => (
                      <option key={p.domain} value={p.domain}>
                        {p.domainName || p.domain} · {fmt(p.availableCount)} câu sẵn sàng
                      </option>
                    ))}
                  </select>
                </Field>
              )}
            </div>
          ) : (
            <div className="space-y-3">
              <Field
                label="Đưa câu đã duyệt vào kho (tuỳ chọn)"
                hint="Nếu chọn kho, câu đóng góp sau khi duyệt sẽ vào kho này; nếu để trống, câu duyệt xong sẽ vào Kho tự do theo Domain."
              >
                <BatchDropdown
                  value={form.batchId}
                  options={batchOptions}
                  topics={topics}
                  allowEmpty
                  emptyLabel="Vào Kho tự do theo Domain"
                  showCount={false}
                  onChange={(val) => {
                    const picked = batchOptions.find((b) => String(b.batchId) === String(val));
                    setForm((f) => ({
                      ...f,
                      batchId: val,
                      topic: picked ? picked.domain : f.topic,
                    }));
                  }}
                />
              </Field>
              <Field label="Chủ đề" error={show("topic")}>
                <select
                  value={batch ? batch.domain : form.topic}
                  disabled={!!batch}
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
            </div>
          )}
        </div>

        <div className={type === "Video" ? "sm:col-span-2" : ""}>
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

        {type === "Video" ? null : type === "Recording" ? (
          <Field
            label="Chỉ tiêu (câu)"
            error={show("targetQty")}
          >
            <input
              type="number"
              min={1}
              step={1}
              disabled={recordingSource === "wave" ? !batch : !selectedFreePool}
              value={form.targetQty}
              onChange={set("targetQty")}
              placeholder={recordingSource === "wave" ? (batch ? "100" : "Chọn kho trước") : (selectedFreePool ? "100" : "Chọn Domain trước")}
              className={`${INPUT} tabular-nums ${(recordingSource === "wave" ? !batch : !selectedFreePool) ? "opacity-60 cursor-not-allowed" : ""}`}
            />
          </Field>
        ) : (
          <Field label="Số câu cần đóng góp" error={show("targetQty")}>
            <input
              type="number"
              min={1}
              step={1}
              value={form.targetQty}
              onChange={set("targetQty")}
              placeholder="100"
              className={`${INPUT} tabular-nums`}
            />
          </Field>
        )}

        {period}
      </div>

      {type === "Recording" && (batch || selectedFreePool) && Number.isInteger(parsedQty) && parsedQty > 0 && (
        <p className="mt-4 px-3.5 py-2.5 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] type-ui text-[#16171C] dark:text-gray-100">
          Ghi âm <b className="font-label tabular-nums">{fmt(parsedQty)}</b> câu từ{" "}
          <b className="font-label">
            {batch ? batch.batchName : `Kho tự do (${selectedFreePool.domainName || selectedFreePool.domain})`}
          </b>
        </p>
      )}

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
  const [domainPools, setDomainPools] = useState([]);
  const [managers, setManagers] = useState([]);
  const [topics, setTopics] = useState([]);
  const loadedDetailsRef = useRef(new Set());

  const loadAll = useCallback(async () => {
    try {
      const [tasksRes, wavesRes, domainPoolsRes, managersRes, topicsRes] = await Promise.all([
        taskService.getTasks({ page: 1, pageSize: 200 }),
        taskService.getWaves({ page: 1, pageSize: 200 }),
        taskService.getDomainPools().catch(() => []),
        adminService.getUsers({ role: "TaskManager", status: "Active", page: 1, pageSize: 100 }),
        adminService.getTopics(),
      ]);

      setDomainPools(Array.isArray(domainPoolsRes) ? domainPoolsRes : []);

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
        const done = w.doneQty ?? w.completedQty ?? w.progress?.done ?? 0;
        const activeAllocatedInWave = rawTasks
          .filter((t) => Number(t.waveId) === wId && t.taskType !== "Review" && t.status !== "Cancelled")
          .reduce((sum, t) => sum + Number(t.progress?.targetQty ?? t.targetQty ?? 0), 0);
        const inTask = Math.max(w.assignedQty ?? w.inTaskQty ?? 0, activeAllocatedInWave);
        const available = Number(w.counts?.available ?? 0);
        return {
          batchId: wId,
          waveNumber: idx + 1,
          batchName: w.waveName,
          domain: w.domain,
          targetQty: 0,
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
    // eslint-disable-next-line react-hooks/set-state-in-effect -- Start the API refresh on mount or when its inputs change.
    loadAll();
    const refreshId = window.setInterval(() => {
      if (document.visibilityState === "visible") loadAll();
    }, 30_000);
    return () => window.clearInterval(refreshId);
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
            domainPools={domainPools}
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
