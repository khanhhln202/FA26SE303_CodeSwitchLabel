import { Fragment, useCallback, useEffect, useMemo, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { toast } from "sonner";
import { ArrowLeft, Check, ChevronDown, ChevronLeft, ChevronRight, ChevronUp, Download, Lock, Play, Plus, Search, X } from "lucide-react";
import { ADMIN_ACCENT } from "../../../constants/theme";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import { adminService } from "../../../services/adminService";
import { taskService } from "../../../services/taskService";
import { SENTENCE_STATUS, computeBatchCounts, isRecording, mapScriptStatusToView, topicName } from "../AdminRecordingBatches/batchHelpers";

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const PAGE_SIZE = 50;
const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");

const WAVE_BATCH_LINK_KEY = "csl_wave_import_links";
const readWaveBatchLinks = () => {
  try {
    return JSON.parse(localStorage.getItem(WAVE_BATCH_LINK_KEY) || "{}");
  } catch {
    return {};
  }
};

const GROUPS = [
  { key: "recorded", label: "Đã ghi xong", color: "#2E9E6B" },
  { key: "inTask", label: "Trong nhiệm vụ", color: "#7FA7E6" },
  { key: "locked", label: "Bị khoá", color: "#E0A23B" },
  { key: "available", label: "Sẵn sàng", color: "#C9CCD3" },
];

const CHIP = {
  waiting: "bg-[#0052CC]/[0.08] text-[#0B4FB3] dark:text-[#9DBDF2]",
  pendingReview: "bg-[#FFF1D6] text-[#8B5E0F] dark:bg-[#3A2E14] dark:text-[#F0C46A]",
  recorded: "bg-[#E3F4EA] text-[#1E7A4F] dark:bg-[#173326] dark:text-[#7FD3A6]",
  locked: "bg-[#FFF1D6] text-[#8B5E0F] dark:bg-[#3A2E14] dark:text-[#F0C46A]",
  available: "bg-[#F0EEE7] text-[#6E7078] dark:bg-[#25272E] dark:text-gray-400",
};
const TONE = { danger: "#C2412D", success: "#1E7A4F", warning: "#8B5E0F" };

function batchStatus(b) {
  if (b.rawStatus === "Completed") return { label: "Đã ghi âm xong", cls: CHIP.available };
  if (isRecording(b) || b.rawStatus === "InProgress") return { label: "Đang ghi âm", cls: CHIP.waiting };
  if (b.mergedInto) return { label: "Đã gộp", cls: CHIP.available };
  if (b.counts.recorded === 0) return { label: "Sẵn sàng", cls: CHIP.recorded };
  return { label: "Đã ghi âm xong", cls: CHIP.available };
}

const fakePlay = (e) => {
  e.stopPropagation();
  toast.info("Chưa có bản thu âm cho câu này.");
};

function PersonCell({ s }) {
  const muted = "block type-caption text-[#9A9CA3]";
  switch (s.status) {
    case "waiting":
      return (
        <span>
          {s.task || "Đang trong nhiệm vụ"}
          <span className={muted}>{s.speaker ? `${s.speaker} đã nhận` : "chưa có người nhận"}</span>
        </span>
      );
    case "pendingReview":
      return (
        <span>
          {s.speaker || "Speaker"} {s.task ? `· ${s.task}` : ""}
          <span className={muted}>{s.attempt > 1 ? `ghi lại lần ${s.attempt}` : "ghi lần 1"}</span>
        </span>
      );
    case "recorded":
      return (
        <span>
          {s.speaker || "Đã thu âm"}
          <span className={muted}>{s.reviewer ? `duyệt bởi ${s.reviewer}` : "đã duyệt đạt"}</span>
        </span>
      );
    case "locked":
      return (
        <span>
          Báo lỗi: {(s.reason || "không đạt").toLowerCase()}
          <span className={muted}>chờ reviewer duyệt</span>
        </span>
      );
    default:
      return <span className="text-[#9A9CA3]">—</span>;
  }
}

function Expanded({ s }) {
  const hasAudio = s.status === "recorded" || s.status === "pendingReview";
  return (
    <div className="pl-[64px] pr-4 pb-4 pt-1 grid gap-3 lg:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
      <div className="space-y-3">
        <div>
          <p className="type-caption font-label text-[#9A9CA3]">Tiếng Việt tương đương</p>
          <p className="mt-0.5 type-ui text-[#16171C] dark:text-gray-100">{s.vi}</p>
        </div>
        {hasAudio && (
          <button
            type="button"
            onClick={fakePlay}
            className="w-full max-w-[360px] flex items-center gap-2.5 px-3 py-2 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] cursor-pointer hover:border-[#0052CC]"
          >
            <span className="w-7 h-7 rounded-full flex items-center justify-center text-white shrink-0" style={{ backgroundColor: ADMIN_ACCENT }}>
              <Play className="w-3.5 h-3.5 ml-0.5" />
            </span>
            <span className="flex-1 h-1 rounded-full bg-[#E5E2D8] dark:bg-gray-700" />
            <span className="type-caption tabular-nums text-[#9A9CA3]">0:04</span>
          </button>
        )}
      </div>
      <div>
        <p className="type-caption font-label text-[#9A9CA3]">Lịch sử câu</p>
        <ol className="mt-1.5 border-l-2 border-[#E5E2D8] dark:border-gray-700 pl-3 space-y-1.5">
          {s.history.map((h, i) => (
            <li key={i} className="type-caption text-[#4A4C53] dark:text-gray-300" style={h.tone ? { color: TONE[h.tone] } : undefined}>
              {h.at && <span className="tabular-nums text-[#9A9CA3] mr-1.5">{h.at}</span>}
              {h.text}
            </li>
          ))}
        </ol>
      </div>
    </div>
  );
}

function AddScriptsFromRepoModal({ batch, topics, existingIds, onClose, onAdded }) {
  const [repoScripts, setRepoScripts] = useState([]);
  const [loadingRepo, setLoadingRepo] = useState(true);
  const [repoQuery, setRepoQuery] = useState("");
  const [selectedIds, setSelectedIds] = useState(() => new Set());
  const [adding, setAdding] = useState(false);

  useEffect(() => {
    let cancelled = false;
    async function loadRepoScripts() {
      setLoadingRepo(true);
      try {
        const res = await adminService.getTexts({
          domain: batch.domain,
          status: "Validated",
          page: 1,
          pageSize: 200,
        });
        if (cancelled) return;
        const list = res?.items || (Array.isArray(res) ? res : []);
        const filteredList = list.filter((item) => {
          const id = String(item.scriptId ?? item.id ?? "");
          return id && !existingIds.has(id);
        });
        setRepoScripts(filteredList);
      } catch (err) {
        if (!cancelled) {
          toast.error(err?.response?.data?.title || "Không tải được danh sách câu từ kho.");
        }
      } finally {
        if (!cancelled) setLoadingRepo(false);
      }
    }
    loadRepoScripts();
    return () => {
      cancelled = true;
    };
  }, [batch.domain, existingIds]);

  const visibleScripts = useMemo(() => {
    const q = repoQuery.trim().toLowerCase();
    if (!q) return repoScripts;
    return repoScripts.filter((item) => {
      const id = String(item.scriptId ?? item.id ?? "").toLowerCase();
      const cs = String(item.csContent || "").replace(/\[(vi|en)\]/g, "").toLowerCase();
      const vi = String(item.viPlain || item.viContent || "").replace(/\[(vi|en)\]/g, "").toLowerCase();
      return id.includes(q) || cs.includes(q) || vi.includes(q);
    });
  }, [repoScripts, repoQuery]);

  const toggleSelect = (id) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  };

  const allVisibleSelected =
    visibleScripts.length > 0 &&
    visibleScripts.every((item) => selectedIds.has(String(item.scriptId ?? item.id)));

  const toggleSelectAllVisible = () => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (allVisibleSelected) {
        visibleScripts.forEach((item) => next.delete(String(item.scriptId ?? item.id)));
      } else {
        visibleScripts.forEach((item) => next.add(String(item.scriptId ?? item.id)));
      }
      return next;
    });
  };

  const handleConfirmAdd = async () => {
    if (selectedIds.size === 0 || adding) return;
    setAdding(true);
    try {
      const recordingTask = await taskService.createWaveRecordingTask(batch.batchId, false);
      const targetTaskId = recordingTask?.summary?.taskId ?? recordingTask?.taskId ?? recordingTask?.id;
      if (!targetTaskId) {
        throw new Error("Không lấy được nhiệm vụ thu âm của đợt để thêm câu.");
      }

      const addRes = await taskService.addTaskItems(targetTaskId, {
        ids: Array.from(selectedIds),
      });

      const addedCount =
        addRes?.addedCount ??
        (Array.isArray(addRes?.added) ? addRes.added.length : addRes?.added) ??
        selectedIds.size;
      const skippedCount = Array.isArray(addRes?.skipped)
        ? addRes.skipped.length
        : (addRes?.skippedCount ?? 0);

      if (skippedCount > 0 && addedCount === 0) {
        const firstReason = addRes?.skipped?.[0]?.reason || "Các câu đã chọn không đủ điều kiện hoặc đã thuộc nhiệm vụ khác.";
        toast.warning(`Không thêm được câu nào (${skippedCount} câu bị bỏ qua: ${firstReason}).`);
      } else if (skippedCount > 0) {
        toast.success(`Đã thêm ${fmt(addedCount)} câu vào đợt (bỏ qua ${fmt(skippedCount)} câu không hợp lệ).`);
      } else {
        toast.success(`Đã thêm ${fmt(addedCount)} cặp câu từ kho vào đợt.`);
      }

      await onAdded?.();
      onClose();
    } catch (err) {
      toast.error(err?.response?.data?.title || err?.message || "Thêm câu từ kho thất bại.");
    } finally {
      setAdding(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/40" onClick={() => !adding && onClose()}>
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Thêm cặp câu từ kho dữ liệu văn bản"
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-3xl max-h-[88vh] flex flex-col bg-white dark:bg-[#1C1D22] rounded-2xl shadow-2xl border border-[#E5E2D8] dark:border-gray-800 overflow-hidden"
      >
        <div className="flex items-center justify-between px-5 py-3.5 border-b border-[#E5E2D8] dark:border-gray-800 shrink-0">
          <div>
            <h2 className="type-label font-label text-[#16171C] dark:text-gray-100">Thêm cặp câu từ kho vào đợt</h2>
            <p className="type-caption text-[#9A9CA3] mt-0.5">
              Chủ đề: <span className="font-label text-[#6E7078] dark:text-gray-300">{topicName(batch.domain, topics)}</span> · Chỉ hiển thị các câu đã trong trạng thái sẵn sàng
            </p>
          </div>
          <button
            type="button"
            onClick={onClose}
            disabled={adding}
            aria-label="Đóng"
            className="p-1.5 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer disabled:opacity-50"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <div className="px-5 py-3 border-b border-[#E5E2D8] dark:border-gray-800 flex flex-wrap items-center justify-between gap-2.5 shrink-0">
          <label className="relative flex-1 min-w-[220px]">
            <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-[#9A9CA3]" />
            <input
              value={repoQuery}
              onChange={(e) => setRepoQuery(e.target.value)}
              placeholder="Tìm câu trộn Anh–Việt hoặc tiếng Việt..."
              className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#9A9CA3] focus:border-[#0052CC]"
            />
          </label>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={toggleSelectAllVisible}
              disabled={visibleScripts.length === 0 || loadingRepo}
              className="h-9 px-3 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-[#F7F5EF] dark:bg-[#25272E] type-caption font-label text-[#16171C] dark:text-gray-200 hover:border-[#0052CC] cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            >
              {allVisibleSelected ? "Bỏ chọn tất cả" : `Chọn tất cả (${visibleScripts.length})`}
            </button>
          </div>
        </div>

        <div className="flex-1 min-h-0 overflow-auto divide-y divide-[#EFEDE6] dark:divide-gray-800">
          {loadingRepo ? (
            <div className="py-12 text-center type-ui text-[#9A9CA3]">Đang tải danh sách câu từ kho...</div>
          ) : visibleScripts.length === 0 ? (
            <div className="py-12 text-center type-ui text-[#9A9CA3]">
              Không tìm thấy cặp câu đã duyệt nào phù hợp trong kho.
            </div>
          ) : (
            visibleScripts.map((item) => {
              const id = String(item.scriptId ?? item.id);
              const checked = selectedIds.has(id);
              const viPlain = item.viPlain || item.viContent?.replace(/\[(vi|en)\]/g, "") || "";
              return (
                <label
                  key={id}
                  className={`flex items-start gap-3 px-5 py-3 cursor-pointer transition-colors ${
                    checked ? "bg-[#0052CC]/[0.05]" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"
                  }`}
                >
                  <input
                    type="checkbox"
                    checked={checked}
                    onChange={() => toggleSelect(id)}
                    className="mt-1 w-4 h-4 accent-[#0052CC] cursor-pointer shrink-0"
                  />
                  <div className="min-w-0 flex-1">
                    <p className="type-ui text-[#16171C] dark:text-gray-100">
                      <CodeSwitchText transcript={item.csContent} accent={ADMIN_ACCENT} />
                    </p>
                    {viPlain && (
                      <p className="mt-0.5 type-caption text-[#6E7078] dark:text-gray-400">{viPlain}</p>
                    )}
                  </div>
                </label>
              );
            })
          )}
        </div>

        <div className="px-5 py-3 border-t border-[#E5E2D8] dark:border-gray-800 flex items-center justify-between gap-3 shrink-0 bg-white dark:bg-[#1C1D22]">
          <span className="type-meta text-[#6E7078] dark:text-gray-400 tabular-nums">
            Đã chọn <b className="font-label text-[#16171C] dark:text-white">{fmt(selectedIds.size)}</b> cặp câu
          </span>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={onClose}
              disabled={adding}
              className="h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer disabled:opacity-50"
            >
              Huỷ
            </button>
            <button
              type="button"
              onClick={handleConfirmAdd}
              disabled={selectedIds.size === 0 || adding}
              style={{ backgroundColor: ADMIN_ACCENT }}
              className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
            >
              <Check className="w-4 h-4" />
              {adding ? "Đang thêm..." : `Thêm vào đợt (${fmt(selectedIds.size)})`}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}

export default function AdminRecordingBatchDetail() {
  const { batchId } = useParams();
  const [batch, setBatch] = useState(null);
  const [sentences, setSentences] = useState([]);
  const [topics, setTopics] = useState([]);
  const [loading, setLoading] = useState(true);
  const [isAddFromRepoOpen, setIsAddFromRepoOpen] = useState(false);

  const [group, setGroup] = useState("all");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [openId, setOpenId] = useState(null);

  const loadBatchDetail = useCallback(async (isCancelled = () => false) => {
    setLoading(true);
    try {
      const [waveRes, wavesListRes, importBatchesRes, topicsRes, tasksRes] = await Promise.all([
        taskService.getWaveById(batchId),
        taskService.getWaves({ page: 1, pageSize: 200 }).catch(() => ({ items: [] })),
        adminService.getImportBatches({ page: 1, pageSize: 200 }).catch(() => ({ items: [] })),
        adminService.getTopics(),
        taskService.getTasks({ page: 1, pageSize: 200 }).catch(() => ({ items: [] })),
      ]);
      if (isCancelled()) return;
      const w = waveRes?.summary || waveRes;
      const rawWavesList = wavesListRes?.items || wavesListRes || [];
      const sortedWaves = [...rawWavesList].sort((a, b) => Number(a.waveId || a.id) - Number(b.waveId || b.id));
      const foundIdx = sortedWaves.findIndex((item) => Number(item.waveId ?? item.id) === Number(w.waveId ?? batchId));
      const waveNumber = foundIdx >= 0 ? foundIdx + 1 : w.waveId;

      const rawImportBatches = importBatchesRes?.items || importBatchesRes || [];
      const activeTopics = (Array.isArray(topicsRes) ? topicsRes : topicsRes?.items || []).filter((t) => t.isActive !== false);
      setTopics(activeTopics);

      // Lấy các task thuộc đợt này để đồng bộ trạng thái & Người / nhiệm vụ
      const rawTasks = tasksRes?.items || tasksRes || [];
      const waveTasks = rawTasks.filter(
        (t) => Number(t.waveId) === Number(w.waveId ?? batchId) && t.status !== "Cancelled" && t.taskType !== "Review"
      );
      const taskDetails = await Promise.all(
        waveTasks.map((t) => taskService.getTaskById(t.taskId).catch(() => null))
      );
      if (isCancelled()) return;

      const taskNameById = new Map();
      const scriptTaskInfoMap = new Map();
      const extraTaskScriptIds = [];
      for (let i = 0; i < waveTasks.length; i += 1) {
        const wt = waveTasks[i];
        const detail = taskDetails[i];
        const resolvedTaskName =
          wt.description ||
          wt.title ||
          wt.taskName ||
          detail?.summary?.description ||
          detail?.summary?.title ||
          `Task T-${wt.taskId}`;
        taskNameById.set(Number(wt.taskId), resolvedTaskName);

        const taskItems = detail?.items || [];
        const assignees = (wt.assignees || []).filter((a) => String(a.role || "").toLowerCase() !== "taskmanager");
        const fallbackSpeaker = assignees.length === 1 ? assignees[0].fullName : null;

        for (const it of taskItems) {
          const rawItemScriptId = it.scriptId ?? it.itemId ?? it.id;
          if (rawItemScriptId == null) continue;
          const sidKey = String(rawItemScriptId);
          extraTaskScriptIds.push(sidKey);
          scriptTaskInfoMap.set(sidKey, {
            taskId: wt.taskId,
            taskName: resolvedTaskName,
            speakerName: it.assigneeName || it.speakerName || fallbackSpeaker || null,
            itemStatus: String(it.status || ""),
            csContent: it.csContent || "",
            viContent: it.viPlain || it.viContent || "",
          });
        }
      }

      const storedLinks = readWaveBatchLinks();
      const link = storedLinks[String(w.waveId)] || storedLinks[String(batchId)] || null;

      const matchedImport =
        (link?.importBatchId != null
          ? rawImportBatches.find((ib) => Number(ib.batchId ?? ib.id) === Number(link.importBatchId))
          : null) ||
        rawImportBatches.find((ib) => ib.waveId != null && Number(ib.waveId) === Number(w.waveId)) ||
        rawImportBatches.find((ib) => ib.batchName && w.waveName && ib.batchName.trim().toLowerCase() === w.waveName.trim().toLowerCase());

      const resolvedImportBatchId = link?.importBatchId ?? matchedImport?.batchId ?? matchedImport?.id ?? null;

      let rawScripts = [];

      if (resolvedImportBatchId != null) {
        const batchDetail = await adminService.getImportBatchDetail(resolvedImportBatchId).catch(() => null);
        if (isCancelled()) return;
        if (batchDetail) {
          const directScripts = batchDetail.scripts || batchDetail.items;
          if (Array.isArray(directScripts) && directScripts.length > 0) {
            rawScripts = directScripts;
          } else if (Array.isArray(batchDetail.scriptIds) && batchDetail.scriptIds.length > 0) {
            const targetIds = new Set(batchDetail.scriptIds.map(String));
            const foundById = new Map();
            let p = 1;
            while (foundById.size < targetIds.size && p <= 50) {
              const res = await adminService.getTexts({ domain: w.domain, page: p, pageSize: 200 }).catch(() => null);
              if (isCancelled()) return;
              const list = res?.items || (Array.isArray(res) ? res : []);
              for (const item of list) {
                const idKey = String(item.scriptId ?? item.id ?? "");
                if (targetIds.has(idKey)) foundById.set(idKey, item);
              }
              const totalItems = res?.totalCount ?? res?.total ?? 0;
              if (list.length < 200 || (totalItems > 0 && p * 200 >= totalItems)) break;
              p += 1;
            }
            rawScripts = batchDetail.scriptIds
              .map((id) => foundById.get(String(id)))
              .filter(Boolean);
          }
        }
      }

      // Bổ sung các câu được thêm từ kho vào task của đợt nếu chưa nằm trong importBatch
      const existingScriptSet = new Set(rawScripts.map((s) => String(s.scriptId ?? s.id)));
      const missingTaskIds = extraTaskScriptIds.filter((sid) => !existingScriptSet.has(sid));
      if (missingTaskIds.length > 0) {
        const missingSet = new Set(missingTaskIds);
        const foundExtra = new Map();
        let p = 1;
        while (foundExtra.size < missingSet.size && p <= 50) {
          const res = await adminService.getTexts({ domain: w.domain, page: p, pageSize: 200 }).catch(() => null);
          if (isCancelled()) return;
          const list = res?.items || (Array.isArray(res) ? res : []);
          for (const item of list) {
            const idKey = String(item.scriptId ?? item.id ?? "");
            if (missingSet.has(idKey)) foundExtra.set(idKey, item);
          }
          const totalItems = res?.totalCount ?? res?.total ?? 0;
          if (list.length < 200 || (totalItems > 0 && p * 200 >= totalItems)) break;
          p += 1;
        }
        for (const sid of missingTaskIds) {
          const fromRepo = foundExtra.get(sid);
          if (fromRepo) {
            rawScripts.push(fromRepo);
          } else {
            const fallbackInfo = scriptTaskInfoMap.get(sid);
            if (fallbackInfo?.csContent) {
              rawScripts.push({
                scriptId: sid,
                csContent: fallbackInfo.csContent,
                viContent: fallbackInfo.viContent,
                status: "InTask",
                taskId: fallbackInfo.taskId,
              });
            }
          }
        }
      }

      const primaryWaveTask = waveTasks[0] || null;
      const primaryTaskAssignees = (primaryWaveTask?.assignees || []).filter(
        (a) => String(a.role || "").toLowerCase() !== "taskmanager"
      );
      const primaryFallbackSpeaker = primaryTaskAssignees.length === 1 ? primaryTaskAssignees[0].fullName : null;

      const mapped = rawScripts.map((item) => {
        const scriptKey = String(item.scriptId ?? item.id);
        const taskInfo = scriptTaskInfoMap.get(scriptKey);
        const effectiveTaskId = item.taskId || taskInfo?.taskId || primaryWaveTask?.taskId || null;
        const effectiveTaskName =
          taskInfo?.taskName ||
          (effectiveTaskId != null ? taskNameById.get(Number(effectiveTaskId)) : null) ||
          (effectiveTaskId != null ? `Task T-${effectiveTaskId}` : null);
        let viewStatus = mapScriptStatusToView(item.status);
        if (viewStatus === "available" && effectiveTaskId) {
          const itSt = (taskInfo?.itemStatus || "").toLowerCase();
          if (["completed", "approved", "recorded", "done"].includes(itSt)) viewStatus = "recorded";
          else if (["submitted", "pendingreview", "inreview"].includes(itSt)) viewStatus = "pendingReview";
          else viewStatus = "waiting";
        }
        const createdDate = item.createdAt ? item.createdAt.slice(5, 10).split("-").reverse().join("/") : "";
        return {
          id: scriptKey,
          tagged: item.csContent,
          vi: item.viPlain || item.viContent?.replace(/\[(vi|en)\]/g, "") || "",
          status: viewStatus,
          task: effectiveTaskName,
          speaker: item.speakerName || taskInfo?.speakerName || primaryFallbackSpeaker || null,
          reviewer: item.reviewerName || null,
          reason: item.errorReason || null,
          history: [{ at: createdDate, text: "Nhập vào kho" }],
        };
      });

      const target = w.targetQty ?? mapped.length;
      const done = w.doneQty ?? w.completedQty ?? w.progress?.done ?? 0;
      const inTask = w.assignedQty ?? w.inTaskQty ?? (w.status === "InProgress" ? Math.max(0, target - done) : 0);
      const available = Math.max(0, target - done - inTask);

      let computed;
      if (resolvedImportBatchId != null && rawScripts.length > 0) {
        const batchCounts = computeBatchCounts(rawScripts, target);
        const taskAssignedTotal = waveTasks.reduce(
          (sum, t) => sum + Number(t.progress?.targetQty ?? t.targetQty ?? 0),
          0
        );
        const effectiveInTask = Math.max(batchCounts.inTask, inTask, Math.max(0, taskAssignedTotal - done));
        const effectiveRecorded = Math.max(batchCounts.recorded, done);
        const remainingNeed = Math.max(0, target - effectiveRecorded - effectiveInTask - batchCounts.locked);

        let effectiveAvailable = 0;
        if (remainingNeed > 0) {
          const poolRes = w.domain
            ? await taskService.getAvailableScriptsCount(w.domain).catch(() => null)
            : null;
          if (isCancelled()) return;
          const poolAvailable = Number(poolRes?.count ?? poolRes?.available ?? 0);
          effectiveAvailable = Math.min(remainingNeed, Math.max(batchCounts.available, poolAvailable));
        }

        computed = {
          recorded: effectiveRecorded,
          inTask: effectiveInTask,
          locked: batchCounts.locked,
          available: effectiveAvailable,
        };
      } else {
        computed = { recorded: done, inTask, locked: 0, available };
      }

      setSentences(mapped);
      setBatch({
        batchId: w.waveId,
        waveNumber,
        batchName: w.waveName,
        targetQty: target,
        domain: w.domain,
        rawStatus: w.status,
        createdAt: w.startDate || w.createdAt || new Date().toISOString(),
        counts: computed,
      });
    } catch (err) {
      if (!isCancelled()) {
        toast.error(err?.response?.data?.title || "Không tải được chi tiết đợt.");
        setBatch(null);
      }
    } finally {
      if (!isCancelled()) setLoading(false);
    }
  }, [batchId]);

  useEffect(() => {
    let cancelled = false;
    loadBatchDetail(() => cancelled);
    return () => {
      cancelled = true;
    };
  }, [loadBatchDetail]);

  const existingScriptIds = useMemo(
    () => new Set(sentences.map((s) => String(s.id))),
    [sentences]
  );

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return sentences.filter((s) => {
      if (group !== "all" && SENTENCE_STATUS[s.status].group !== group) return false;
      if (!q) return true;
      return [String(s.id), s.tagged.replace(/\[(vi|en)\]/g, ""), s.vi, s.speaker || "", s.task || ""].some((v) => v.toLowerCase().includes(q));
    });
  }, [sentences, group, query]);

  if (loading) {
    return <div className="p-6 type-ui text-[#6E7078]">Đang tải dữ liệu đợt...</div>;
  }

  if (!batch) {
    return (
      <div className="p-6 type-ui text-[#6E7078]">
        Không tìm thấy đợt này.{" "}
        <Link to="/admin/recording-batches" className="underline" style={{ color: ADMIN_ACCENT }}>
          Về kho câu
        </Link>
      </div>
    );
  }

  const total = batch.counts.recorded + batch.counts.inTask + batch.counts.locked + batch.counts.available;
  const pages = Math.max(1, Math.ceil(filtered.length / PAGE_SIZE));
  const current = Math.min(page, pages);
  const rows = filtered.slice((current - 1) * PAGE_SIZE, current * PAGE_SIZE);
  const status = batchStatus(batch);

  const chooseGroup = (key) => {
    setGroup((g) => (g === key ? "all" : key));
    setPage(1);
    setOpenId(null);
  };

  const handleExportCsv = () => {
    const header = "scriptId,csContent,viContent,status\n";
    const body = filtered
      .map((s) => [s.id, `"${s.tagged.replace(/"/g, '""')}"`, `"${s.vi.replace(/"/g, '""')}"`, SENTENCE_STATUS[s.status]?.label || s.status].join(","))
      .join("\n");
    const blob = new Blob(["\uFEFF" + header + body], { type: "text/csv;charset=utf-8;" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = `${batch.batchName || `batch-${batch.batchId}`}.csv`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const tabCls = (active) =>
    `h-8 px-3 rounded-lg inline-flex items-center gap-1.5 type-meta whitespace-nowrap cursor-pointer transition-colors ${
      active ? "bg-[#0052CC]/[0.08] text-[#0B4FB3] dark:text-[#9DBDF2] font-label" : "text-[#6E7078] dark:text-gray-400 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
    }`;

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-auto">
      <div className="shrink-0 flex flex-wrap items-end justify-between gap-3 px-1">
        <div className="min-w-0">
          <Link to="/admin/recording-batches" className="inline-flex items-center gap-1 type-meta text-[#6E7078] dark:text-gray-400 hover:underline">
            <ArrowLeft className="w-3.5 h-3.5" /> Kho câu theo đợt nhập
          </Link>
          <div className="mt-1 flex items-center gap-2 flex-wrap">
            <h1 className="type-section text-[#16171C] dark:text-gray-100">{batch.batchName}</h1>
            <span className={`px-2 py-0.5 rounded-md type-caption font-label ${status.cls}`}>{status.label}</span>
          </div>
          <p className="mt-0.5 type-caption text-[#9A9CA3]">
            Đợt {batch.waveNumber} · {fmt(batch.targetQty)} câu · {topicName(batch.domain, topics)} · nhập {batch.createdAt.slice(0, 10).split("-").reverse().join("/")}
          </p>
        </div>
        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={() => setIsAddFromRepoOpen(true)}
            style={{ backgroundColor: ADMIN_ACCENT }}
            className="h-9 px-4 rounded-xl text-white type-button hover:opacity-90 active:scale-[0.99] inline-flex items-center gap-1.5 cursor-pointer transition-all"
          >
            <Plus className="w-4 h-4" /> Thêm câu từ kho
          </button>
          <button
            type="button"
            onClick={handleExportCsv}
            className="h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 inline-flex items-center gap-1.5 cursor-pointer"
          >
            <Download className="w-4 h-4" /> Xuất CSV
          </button>
        </div>
      </div>

      <div className={`${CARD} shrink-0 px-4 py-3`}>
        <div className="flex h-2.5 rounded-full overflow-hidden gap-[2px]" role="group" aria-label="Lọc theo phần tồn kho">
          {GROUPS.filter((g) => batch.counts[g.key] > 0).map((g) => (
            <button
              key={g.key}
              type="button"
              onClick={() => chooseGroup(g.key)}
              title={`${g.label}: ${fmt(batch.counts[g.key])} câu`}
              aria-label={`Lọc ${g.label}`}
              className="h-full cursor-pointer transition-opacity min-w-[4px]"
              style={{ flex: batch.counts[g.key], backgroundColor: g.color, opacity: group === "all" || group === g.key ? 1 : 0.3 }}
            />
          ))}
        </div>
        <div className="mt-2.5 flex flex-wrap gap-1" role="tablist">
          <button type="button" role="tab" aria-selected={group === "all"} onClick={() => chooseGroup("all")} className={tabCls(group === "all")}>
            Tất cả <span className="tabular-nums">{fmt(total)}</span>
          </button>
          {GROUPS.map((g) => (
            <button key={g.key} type="button" role="tab" aria-selected={group === g.key} onClick={() => chooseGroup(g.key)} className={tabCls(group === g.key)}>
              <span className="w-2 h-2 rounded-full" style={{ backgroundColor: g.color }} />
              {g.label} <span className="tabular-nums">{fmt(batch.counts[g.key])}</span>
            </button>
          ))}
        </div>
      </div>

      <div className={`${CARD} flex-1 min-h-[360px] flex flex-col overflow-hidden`}>
        <div className="shrink-0 px-4 py-3 border-b border-[#E5E2D8] dark:border-gray-800">
          <label className="relative block max-w-md">
            <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-[#9A9CA3]" />
            <input
              value={query}
              onChange={(e) => {
                setQuery(e.target.value);
                setPage(1);
              }}
              placeholder="Tìm câu, mã câu, speaker hoặc nhiệm vụ"
              className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#9A9CA3] focus:border-[#0052CC] focus:shadow-[0_0_0_4px_rgba(0,82,204,0.1)]"
            />
          </label>
        </div>

        <div className="flex-1 min-h-0 overflow-auto">
          <table className="w-full min-w-[860px] text-left border-collapse type-ui">
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 sticky top-0 z-10">
                <th className="pl-4 pr-2 py-2 w-[64px] text-center">STT</th>
                <th className="px-2 py-2">Nội dung câu</th>
                <th className="px-2 py-2 w-[140px]">Trạng thái</th>
                <th className="px-2 py-2 w-[200px]">Người / nhiệm vụ</th>
                <th className="pr-4 py-2 w-[48px]" aria-label="Thao tác" />
              </tr>
            </thead>
            <tbody>
              {rows.map((s, index) => {
                const open = openId === s.id;
                const playable = s.status === "recorded";
                return (
                  <Fragment key={s.id}>
                    <tr
                      onClick={() => setOpenId(open ? null : s.id)}
                      aria-expanded={open}
                      className={`border-b border-[#EFEDE6] dark:border-gray-800 cursor-pointer transition-colors ${
                        open ? "bg-[#F7F5EF] dark:bg-[#25272E] border-b-0" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"
                      }`}
                    >
                      <td className="pl-4 pr-2 py-2.5 text-center tabular-nums text-[#9A9CA3] type-meta">
                        {(current - 1) * PAGE_SIZE + index + 1}
                      </td>
                      <td className="px-2 py-2.5 text-[#16171C] dark:text-gray-100">
                        <CodeSwitchText transcript={s.tagged} accent={ADMIN_ACCENT} />
                      </td>
                      <td className="px-2 py-2.5">
                        <span className={`inline-flex items-center gap-1 px-2 py-0.5 rounded-md type-caption font-label whitespace-nowrap ${CHIP[s.status]}`}>
                          {s.status === "locked" && <Lock className="w-3 h-3" />}
                          {SENTENCE_STATUS[s.status].label}
                        </span>
                      </td>
                      <td className="px-2 py-2.5 type-meta text-[#4A4C53] dark:text-gray-300">
                        <PersonCell s={s} />
                      </td>
                      <td className="pr-4 py-2.5 text-right">
                        {playable && !open ? (
                          <button
                            type="button"
                            onClick={fakePlay}
                            aria-label="Nghe bản ghi"
                            className="w-7 h-7 rounded-full border border-[#E5E2D8] dark:border-gray-700 inline-flex items-center justify-center text-[#6E7078] hover:border-[#0052CC] hover:text-[#0052CC] cursor-pointer"
                          >
                            <Play className="w-3 h-3 ml-0.5" />
                          </button>
                        ) : open ? (
                          <ChevronUp className="w-4 h-4 inline text-[#9A9CA3]" />
                        ) : (
                          <ChevronDown className="w-4 h-4 inline text-[#9A9CA3]" />
                        )}
                      </td>
                    </tr>
                    {open && (
                      <tr className="bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#EFEDE6] dark:border-gray-800">
                        <td colSpan={5}>
                          <Expanded s={s} />
                        </td>
                      </tr>
                    )}
                  </Fragment>
                );
              })}
              {rows.length === 0 && (
                <tr>
                  <td colSpan={5} className="px-4 py-10 text-center type-ui text-[#9A9CA3]">
                    Không có câu nào khớp bộ lọc.
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>

        <div className="shrink-0 px-4 py-2.5 flex items-center justify-between border-t border-[#E5E2D8] dark:border-gray-800 type-meta text-[#6E7078] dark:text-gray-400">
          <span className="tabular-nums">
            {filtered.length === 0 ? "0" : `${fmt((current - 1) * PAGE_SIZE + 1)}–${fmt(Math.min(current * PAGE_SIZE, filtered.length))}`} / {fmt(filtered.length)} câu
          </span>
          <div className="flex items-center gap-1">
            <button
              type="button"
              disabled={current <= 1}
              onClick={() => setPage(current - 1)}
              aria-label="Trang trước"
              className="w-8 h-8 rounded-lg inline-flex items-center justify-center hover:bg-[#F7F5EF] dark:hover:bg-[#25272E] disabled:opacity-40 cursor-pointer disabled:cursor-default"
            >
              <ChevronLeft className="w-4 h-4" />
            </button>
            <span className="tabular-nums px-1">
              Trang {current} / {pages}
            </span>
            <button
              type="button"
              disabled={current >= pages}
              onClick={() => setPage(current + 1)}
              aria-label="Trang sau"
              className="w-8 h-8 rounded-lg inline-flex items-center justify-center hover:bg-[#F7F5EF] dark:hover:bg-[#25272E] disabled:opacity-40 cursor-pointer disabled:cursor-default"
            >
              <ChevronRight className="w-4 h-4" />
            </button>
          </div>
        </div>
      </div>

      {isAddFromRepoOpen && (
        <AddScriptsFromRepoModal
          batch={batch}
          topics={topics}
          existingIds={existingScriptIds}
          onClose={() => setIsAddFromRepoOpen(false)}
          onAdded={() => loadBatchDetail()}
        />
      )}
    </div>
  );
}