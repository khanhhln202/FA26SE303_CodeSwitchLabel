import { useCallback, useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { toast } from "sonner";
import { ChevronRight, Combine, FileUp, History, Info, Lock, Trash2, Upload, X } from "lucide-react";
import { ADMIN_ACCENT, DANGER } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { taskService } from "../../../services/taskService";
import { isRecording, topicName } from "./batchHelpers";
import Pagination from "../../../components/Pagination/Pagination";
import ImportHistoryModal from "../../../components/ImportHistory/ImportHistoryModal";

const STOCK_PARTS = [
  { key: "recorded", label: "Đã ghi xong", color: "#2E9E6B" },
  { key: "inTask", label: "Trong nhiệm vụ", color: "#7FA7E6" },
  { key: "locked", label: "Bị khoá", color: "#E0A23B" },
  { key: "available", label: "Sẵn sàng", color: "#C9CCD3" },
];

const TYPE_META = {
  wave: { label: "Kho", bg: "#0052CC14", color: ADMIN_ACCENT },
  batch: { label: "Kho nhập", bg: "#F0EEE7", color: "#4A4C53" },
  free: { label: "Kho tự do", bg: "#E8F5EE", color: "#1F5C3F" },
};


const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT =
  "w-full h-10 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]";

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
const totalOf = (counts) => STOCK_PARTS.reduce((sum, p) => sum + (counts[p.key] || 0), 0);
const formatDate = (iso) => (iso ? new Date(iso).toLocaleDateString("vi-VN", { day: "2-digit", month: "2-digit", year: "numeric" }) : "—");

const sourceStatus = (item) => {
  if (item.type === "wave") {
    if (item.rawStatus === "InProgress") return { label: "Đang ghi âm", bg: "#0052CC14", color: ADMIN_ACCENT };
    if (item.rawStatus === "Completed") return { label: "Đã ghi âm xong", bg: "#F0EEE6", color: "#6E7078" };
    return { label: "Chưa giao", bg: "#E8F5EE", color: "#1F5C3F" };
  }
  if (item.type === "freeDomain") {
    if (isRecording(item)) return { label: "Đang ghi âm", bg: "#0052CC14", color: ADMIN_ACCENT };
    if (item.counts.available > 0) return { label: "Sẵn sàng", bg: "#E8F5EE", color: "#1F5C3F" };
    return { label: "Đã ghi âm xong", bg: "#F0EEE6", color: "#6E7078" };
  }
  if (item.mergedInto) return { label: "Đã gộp", bg: "#F0EEE6", color: "#6E7078" };
  if (isRecording(item)) return { label: "Đang ghi âm", bg: "#0052CC14", color: ADMIN_ACCENT };
  if (item.counts.recorded === 0) return { label: "Sẵn sàng", bg: "#E8F5EE", color: "#1F5C3F" };
  return { label: "Đã ghi âm xong", bg: "#F0EEE6", color: "#6E7078" };
};

const loadAllPages = async (fetchPage) => {
  const first = await fetchPage(1);
  const items = [...(first?.items || [])];
  const totalPages = Number(first?.totalPages) || 0;
  if (totalPages > 1) {
    const rest = await Promise.all(
      Array.from({ length: totalPages - 1 }, (_, index) => fetchPage(index + 2))
    );
    for (const result of rest) items.push(...(result?.items || []));
  }
  return items;
};

function StockBar({ counts }) {
  const total = totalOf(counts) || 1;
  return (
    <div className="h-2.5 w-full rounded-full overflow-hidden flex bg-[#F0EEE6] dark:bg-gray-800">
      {STOCK_PARTS.map((p) =>
        counts[p.key] ? (
          <div key={p.key} title={`${p.label}: ${fmt(counts[p.key])} câu`} style={{ width: `${(counts[p.key] / total) * 100}%`, background: p.color }} />
        ) : null
      )}
    </div>
  );
}

function Legend() {
  return (
    <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
      {STOCK_PARTS.map((p) => (
        <span key={p.key} className="inline-flex items-center gap-1.5 type-caption text-[#6E7078] dark:text-gray-400">
          <span className="w-2.5 h-2.5 rounded-sm" style={{ background: p.color }} />
          {p.label}
        </span>
      ))}
    </div>
  );
}

function Modal({ title, onClose, children, footer }) {
  useEffect(() => {
    const onKey = (e) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/40" onClick={onClose}>
      <div
        role="dialog"
        aria-modal="true"
        aria-label={title}
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-lg max-h-[90vh] flex flex-col bg-white dark:bg-[#1C1D22] rounded-2xl shadow-2xl"
      >
        <div className="flex items-center justify-between px-5 py-3.5 border-b border-[#E5E2D8] dark:border-gray-800">
          <h2 className="type-label font-label text-[#16171C] dark:text-gray-100">{title}</h2>
          <button type="button" onClick={onClose} aria-label="Đóng" className="p-1 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer">
            <X className="w-4 h-4" />
          </button>
        </div>
        <div className="px-5 py-4 overflow-y-auto">{children}</div>
        <div className="px-5 py-3 flex justify-end gap-2 border-t border-[#E5E2D8] dark:border-gray-800">{footer}</div>
      </div>
    </div>
  );
}

const SecondaryBtn = ({ children, className = "", ...props }) => (
  <button
    type="button"
    {...props}
    className={`h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 inline-flex items-center gap-1.5 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed ${className}`}
  >
    {children}
  </button>
);

const PrimaryBtn = ({ children, ...props }) => (
  <button
    type="button"
    {...props}
    style={{ backgroundColor: ADMIN_ACCENT }}
    className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
  >
    {children}
  </button>
);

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

function DomainChip({ domain, topics }) {
  if (!domain) return <span className="type-caption text-[#9A9CA3]">—</span>;
  return (
    <span className="inline-flex px-2 py-0.5 rounded-md type-caption font-label whitespace-nowrap bg-[#F0EEE7] text-[#4A4C53] dark:bg-[#25272E] dark:text-gray-300">
      {topicName(domain, topics)}
    </span>
  );
}

function TypeChip({ type }) {
  const meta = TYPE_META[type];
  return (
    <span
      className="inline-flex px-2 py-0.5 rounded-md type-caption font-label whitespace-nowrap"
      style={{ background: meta.bg, color: meta.color }}
      title={
        type === "wave"
          ? "Đợt ghi âm (wave)"
          : type === "batch"
            ? "Đợt nhập file — nguồn gốc câu"
            : "Kho câu đóng góp (Free Batch)"
      }
    >
      {meta.label}
    </span>
  );
}

function ImportBatchModal({ topics, onClose, onImported }) {
  const [batchName, setBatchName] = useState("");
  const [file, setFile] = useState(null);
  const [domain, setDomain] = useState("");
  const [touched, setTouched] = useState(false);
  const [submitting, setSubmitting] = useState(false);

  const submit = async () => {
    setTouched(true);
    if (!batchName.trim() || !domain || !file || submitting) return;
    const extension = file.name.split(".").pop()?.toLowerCase();
    if (!["json", "txt"].includes(extension)) {
      toast.error("Chỉ hỗ trợ file JSON hoặc TXT.");
      return;
    }
    if (file.size === 0 || file.size > 20 * 1024 * 1024) {
      toast.error("File phải có dữ liệu và không vượt quá 20 MB.");
      return;
    }
    setSubmitting(true);
    try {
      const result = await adminService.importWaveScripts(file, domain, batchName.trim(), batchName.trim());
      toast.success("Đã nhận file. Hệ thống đang nhập câu.");
      onImported?.(result.importJob);
      onClose();
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || err?.message || "Nhập file thất bại.");
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal
      title="Nhập kho câu mới"
      onClose={() => !submitting && onClose()}
      footer={
        <>
          <SecondaryBtn onClick={onClose} disabled={submitting}>Huỷ</SecondaryBtn>
          <PrimaryBtn onClick={submit} disabled={submitting}>
            <Upload className="w-4 h-4" /> {submitting ? "Đang tải lên..." : "Nhập kho"}
          </PrimaryBtn>
        </>
      }
    >
      <div className="space-y-3.5">
        <Field label="Tên kho" error={touched && !batchName.trim() ? "Nhập tên kho, ví dụ: Kho ghi âm tháng 12." : ""}>
          <input maxLength={200} value={batchName} onChange={(e) => setBatchName(e.target.value)} placeholder="Kho ghi âm tháng 12" className={INPUT} />
        </Field>
        <Field label="File câu (.json hoặc .txt)" error={touched && !file ? "Chọn file JSON hoặc TXT." : ""}>
          <label className="flex items-center gap-2.5 px-3.5 py-3 rounded-xl border border-dashed border-[#D8D5CB] dark:border-gray-700 bg-[#F7F5EF] dark:bg-[#25272E] cursor-pointer hover:border-[#15803D]">
            <FileUp className="w-4 h-4 shrink-0" style={{ color: ADMIN_ACCENT }} />
            <span className={`type-ui truncate ${file ? "text-[#16171C] dark:text-gray-100" : "text-[#9A9CA3]"}`}>{file?.name || "Chọn file trên máy"}</span>
            <input type="file" accept=".json,.txt" className="hidden" onChange={(e) => setFile(e.target.files?.[0] || null)} />
          </label>
        </Field>
        <Field label="Chủ đề của kho" error={touched && !domain ? "Chọn chủ đề cho kho." : ""}>
          <select value={domain} onChange={(e) => setDomain(e.target.value)} className={`${INPUT} cursor-pointer`}>
            <option value="">Chọn chủ đề</option>
            {topics.map((t) => (
              <option key={t.code} value={t.code}>
                {t.name}
              </option>
            ))}
          </select>
        </Field>
        <p className="-mt-2 type-caption text-[#9A9CA3]">Mỗi kho chỉ một chủ đề; mọi câu trong file thuộc chủ đề này.</p>
        <p className="type-caption text-[#9A9CA3]">Câu nhập vào nằm trong kho ở trạng thái sẵn sàng, chưa thuộc nhiệm vụ nào.</p>
      </div>
    </Modal>
  );
}

function MergeModal({ items, topics, managers, onClose, onMerge }) {
  const [name, setName] = useState("");
  const [touched, setTouched] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const waveSources = items.filter((item) => item.type === "wave");
  const sourceManagers = [...new Set(waveSources.map((item) => Number(item.assignedTo)).filter(Boolean))];
  const defaultManagerId = sourceManagers.length === 1 && waveSources.every((item) => Number(item.assignedTo) === sourceManagers[0])
    ? String(sourceManagers[0])
    : "";
  const needsManagerChoice = waveSources.length > 0 && !defaultManagerId;
  const [managerId, setManagerId] = useState(defaultManagerId);
  const total = items.reduce((sum, item) => sum + item.counts.available, 0);
  const domain = items[0]?.domain;
  const nameError = !name.trim() ? "Đặt tên cho kho mới." : "";
  const managerError = needsManagerChoice && !managerId ? "Chọn Task Manager nhận kho mới." : "";

  const submit = async () => {
    setTouched(true);
    if (nameError || managerError || submitting) return;
    setSubmitting(true);
    try {
      await onMerge(name.trim(), managerId || defaultManagerId || null);
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal
      title={`Gộp ${items.length} nguồn`}
      onClose={onClose}
      footer={
        <>
          <SecondaryBtn onClick={onClose} disabled={submitting}>Huỷ</SecondaryBtn>
          <PrimaryBtn onClick={submit} disabled={submitting}>
            <Combine className="w-4 h-4" /> {submitting ? "Đang gộp..." : "Gộp kho"}
          </PrimaryBtn>
        </>
      }
    >
      <div className="space-y-1.5">
        {items.map((item) => (
          <div key={item.key} className="flex items-center justify-between gap-3 px-3 py-2 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] type-ui">
            <div className="min-w-0 flex items-center gap-2">
              <TypeChip type={item.type} />
              <span className="text-[#16171C] dark:text-gray-100 truncate">{item.name}</span>
            </div>
            <span className="text-[#6E7078] dark:text-gray-400 tabular-nums shrink-0">{fmt(item.counts.available)} câu</span>
          </div>
        ))}
      </div>
      <p className="mt-3 type-ui text-[#16171C] dark:text-gray-100">
        Kho mới có tối đa <b className="font-label tabular-nums">{fmt(total)}</b> câu sẵn sàng.
      </p>
      <p className="mt-1 type-caption text-[#9A9CA3]">
        Chỉ câu sẵn sàng được chuyển. Nếu một câu nằm ở nhiều nguồn, hệ thống chỉ chuyển một lần.
      </p>
      <div className="mt-3 space-y-3">
        <Field label="Tên kho mới" error={touched ? nameError : ""}>
          <input maxLength={200} autoFocus value={name} onChange={(e) => setName(e.target.value)} placeholder="Kho ghi âm tháng 1/2027" className={INPUT} />
        </Field>
        {needsManagerChoice && (
          <Field label="Task Manager nhận kho mới" error={touched ? managerError : ""}>
            <select value={managerId} onChange={(e) => setManagerId(e.target.value)} className={`${INPUT} cursor-pointer`}>
              <option value="">Chọn Task Manager</option>
              {managers.map((manager) => (
                <option key={manager.userId} value={manager.userId}>{manager.fullName}</option>
              ))}
            </select>
          </Field>
        )}
        <Field label="Chủ đề">
          <div className="h-10 flex items-center">
            <DomainChip domain={domain} topics={topics} />
          </div>
        </Field>
      </div>
      <p className="mt-3 type-caption text-[#9A9CA3]">Câu đã ghi âm hoặc đang trong nhiệm vụ vẫn ở nguồn cũ để giữ lịch sử.</p>
    </Modal>
  );
}

// Xác nhận xoá đợt ghi âm: DELETE /api/waves/{id} (chỉ Admin).
// Nhiệm vụ trong đợt không bị xoá mà thành nhiệm vụ độc lập; câu trong đợt quay về kho chung.
function DeleteWaveModal({ item, onClose, onDeleted }) {
  const [submitting, setSubmitting] = useState(false);
  const handleDelete = async () => {
    setSubmitting(true);
    try {
      await taskService.deleteWave(item.id);
      toast.success(`Đã xoá kho "${item.name}".`);
      onDeleted();
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Không xoá được kho. Có thể đã có kho câu tạo từ kho này.");
      setSubmitting(false);
    }
  };
  return (
    <Modal
      title="Xoá kho"
      onClose={submitting ? () => {} : onClose}
      footer={
        <>
          <SecondaryBtn onClick={onClose} disabled={submitting}>Huỷ</SecondaryBtn>
          <button
            type="button"
            onClick={handleDelete}
            disabled={submitting}
            style={{ backgroundColor: "#B42318" }} // đỏ đậm: chữ trắng đủ tương phản (DANGER quá nhạt cho nền nút)
            className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 transition-all cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
          >
            <Trash2 className="w-4 h-4" /> {submitting ? "Đang xoá..." : "Xoá kho"}
          </button>
        </>
      }
    >
      <p className="type-ui text-[#16171C] dark:text-gray-100">
        Xoá kho <span className="font-bold">{item.name}</span>? Không hoàn tác được.
      </p>
      <ul className="mt-3 space-y-1.5 type-meta text-[#6E7078] dark:text-gray-400 list-disc pl-5">
        <li>Nhiệm vụ trong kho không bị xoá, chỉ tách ra thành nhiệm vụ độc lập.</li>
        <li>Câu trong kho quay về kho chung; bản ghi âm và lượt duyệt vẫn giữ nguyên.</li>
        {item.counts.inTask > 0 && (
          <li style={{ color: DANGER }}>Kho đang có {fmt(item.counts.inTask)} câu trong nhiệm vụ đang chạy.</li>
        )}
      </ul>
    </Modal>
  );
}

function FreeBatchDetailModal({ item, onClose }) {
  const [result, setResult] = useState(null);
  const [loading, setLoading] = useState(true);
  const [page, setPage] = useState(1);

  useEffect(() => {
    let cancelled = false;
    const req = item.type === "freeDomain"
      ? taskService.getDomainPoolScripts(item.domain, { page, pageSize: 10 })
      : taskService.getFreeBatchScripts(item.id, { page, pageSize: 10 });
    req
      .then((res) => {
        if (!cancelled) setResult(res);
      })
      .catch((err) => {
        if (!cancelled) {
          toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Không tải được chi tiết kho câu.");
        }
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [item.id, item.domain, item.type, page]);

  const scripts = result?.items || [];

  return (
    <Modal
      title={`Kho câu: ${item.name}`}
      onClose={onClose}
      footer={<SecondaryBtn onClick={onClose}>Đóng</SecondaryBtn>}
    >
      {loading ? (
        <p className="py-8 text-center type-ui text-[#9A9CA3]">Đang tải câu...</p>
      ) : scripts.length === 0 ? (
        <p className="py-8 text-center type-ui text-[#9A9CA3]">Kho câu chưa có câu nào.</p>
      ) : (
        <>
          <p className="mb-2 type-caption text-[#9A9CA3]">
            {fmt(totalOf(item.counts))} câu · {fmt(item.counts.available)} sẵn sàng
          </p>
          <div className="space-y-1.5">
            {scripts.map((s) => (
              <div key={s.scriptId} className="px-3 py-2 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E]">
                <p className="type-ui text-[#16171C] dark:text-gray-100">{s.csContent}</p>
                <p className="type-caption text-[#6E7078] dark:text-gray-400">{s.viContent}</p>
                <span className={`mt-1 inline-flex px-2 py-0.5 rounded-full type-caption font-label ${s.isAvailable ? "bg-[#E8F5EE] text-[#1F5C3F]" : "bg-[#F0EEE6] text-[#6E7078]"}`}>
                  {s.isAvailable ? "Sẵn sàng" : "Không sẵn sàng"}
                </span>
              </div>
            ))}
          </div>
          {result?.totalPages > 1 && (
            <Pagination
              currentPage={page}
              totalPages={result.totalPages}
              onPageChange={(nextPage) => {
                if (nextPage === page) return;
                setLoading(true);
                setPage(nextPage);
              }}
              pageSize={10}
              showPageSize={false}
              accent={ADMIN_ACCENT}
              variant="soft"
              compact
            />
          )}
        </>
      )}
    </Modal>
  );
}

export default function AdminRecordingBatches() {
  const [tab, setTab] = useState("waves");
  const [items, setItems] = useState([]);
  const [domainPools, setDomainPools] = useState([]);
  const [topics, setTopics] = useState([]);
  const [managers, setManagers] = useState([]);
  const [loading, setLoading] = useState(true);
  const [selected, setSelected] = useState(() => new Set());
  const [modal, setModal] = useState(null);
  const [freeDetail, setFreeDetail] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null); // kho đang chờ xác nhận xoá
  const [activeImportJob, setActiveImportJob] = useState(null);
  const [resultJobId, setResultJobId] = useState(null); // lần nhập vừa xong có câu bị bỏ qua hoặc bị lỗi
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const navigate = useNavigate();

  const loadData = useCallback(async () => {
    setLoading(true);
    let partialError = false;
    const safe = (promise) =>
      promise.catch(() => {
        partialError = true;
        return [];
      });

    try {
      const [waveRows, poolRows, topicRes, managersRes] = await Promise.all([
        safe(loadAllPages((pageNumber) => taskService.getAdminRecordingBatches({ page: pageNumber, pageSize: 100 }))),
        safe(taskService.getDomainPools()),
        safe(adminService.getTopics()),
        safe(adminService.getUsers({ role: "TaskManager", status: "Active", page: 1, pageSize: 100 })),
      ]);

      const activeTopics = (Array.isArray(topicRes) ? topicRes : topicRes?.items || []).filter((t) => t.isActive !== false);
      setTopics(activeTopics);
      setManagers(managersRes?.items || managersRes || []);

      const mappedWaves = waveRows.map((wave) => {
        const counts = {
          available: Number(wave.counts?.available || 0),
          inTask: Number(wave.counts?.inTask || 0),
          recorded: Number(wave.counts?.recorded || 0),
          locked: Number(wave.counts?.locked || 0),
        };
        const total = totalOf(counts);
        return {
          key: `wave-${wave.waveId}`,
          type: "wave",
          id: wave.waveId,
          name: wave.waveName,
          domain: wave.domain,
          createdAt: wave.createdAt,
          rawStatus: wave.status,
          assignedTo: wave.assignedTo,
          counts,
          subtitle: `${fmt(total)} câu trong kho`,
        };
      });

      const mappedDomainPools = (Array.isArray(poolRows) ? poolRows : []).map((pool) => {
        const counts = {
          available: Number(pool.availableCount || 0),
          inTask: Number(pool.inTaskCount || 0),
          recorded: Number(pool.recordedCount || 0),
          locked: Number(pool.lockedCount || 0),
        };
        const total = Number(pool.totalCount ?? totalOf(counts));
        return {
          key: `free-domain-${pool.domain}`,
          type: "freeDomain",
          id: pool.domain,
          name: `Kho tự do · ${pool.domainName || pool.domain}`,
          domain: pool.domain,
          createdAt: null,
          counts,
          subtitle: `${fmt(total)} câu đóng góp tự do`,
        };
      });

      setItems(mappedWaves.sort((a, b) => new Date(b.createdAt) - new Date(a.createdAt)));
      setDomainPools(mappedDomainPools);
      if (partialError) toast.error("Không tải được một phần danh sách. Vui lòng thử lại.");
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Không tải được danh sách kho.");
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    Promise.resolve().then(() => {
      if (!cancelled) loadData();
    });
    return () => {
      cancelled = true;
    };
  }, [loadData]);

  useEffect(() => {
    if (!activeImportJob?.jobId) return undefined;
    let cancelled = false;
    let checking = false;
    const timer = window.setInterval(async () => {
      if (checking) return;
      checking = true;
      try {
        const jobResponse = await adminService.getScriptImportJob(activeImportJob.jobId);
        const job = jobResponse?.job || jobResponse;
        if (!cancelled && job && ["Completed", "Failed"].includes(job.status)) {
          window.clearInterval(timer);
          setActiveImportJob(null);
          if (job.status === "Failed" || job.skipped > 0) setResultJobId(job.jobId);
          if (job.status === "Completed") {
            toast.success(`Đã nhập xong ${fmt(job.imported || job.processed || 0)} câu.`);
            setPage(1);
            await loadData();
          } else {
            toast.error(job.error || "Nhập file thất bại.");
          }
        }
      } catch {
        // Keep polling while the import job endpoint is temporarily unavailable.
      } finally {
        checking = false;
      }
    }, 2000);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [activeImportJob, loadData]);

  const visible = tab === "freeDomains" ? domainPools : items;
  const totalPages = Math.max(1, Math.ceil(visible.length / pageSize));
  const current = Math.min(page, totalPages);
  const pageItems = visible.slice((current - 1) * pageSize, current * pageSize);

  const toggle = (key) =>
    setSelected((prev) => {
      const next = new Set(prev);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });

  const selectedItems = items.filter((item) => selected.has(item.key));
  const selectedDomain = selectedItems[0]?.domain;
  const selectedAvailable = selectedItems.reduce((sum, item) => sum + item.counts.available, 0);

  const openMerge = () => {
    if (selectedItems.length >= 2) {
      const domains = new Set(selectedItems.map((item) => item.domain));
      if (domains.size > 1) {
        toast.error("Chỉ gộp được các nguồn cùng chủ đề.");
        return;
      }
      return setModal("merge");
    }
    toast.info(selectedItems.length === 0 ? "Tick chọn ít nhất 2 nguồn trong bảng để gộp." : "Chọn thêm ít nhất 1 nguồn nữa để gộp.");
  };

  const openDetail = (item) => {
    if (item.type === "wave") navigate(`/admin/recording-waves/${item.id}`);
    else if (item.type === "batch") navigate(`/admin/recording-batches/${item.id}`);
    else setFreeDetail(item);
  };

  const handleMerge = async (waveName, assignedToUserId) => {
    const waveIds = selectedItems.filter((item) => item.type === "wave").map((item) => Number(item.id));
    const batchIds = selectedItems.filter((item) => item.type === "batch").map((item) => Number(item.id));
    const freeBatchIds = selectedItems.filter((item) => item.type === "free").map((item) => Number(item.id));
    if (waveIds.length + batchIds.length + freeBatchIds.length < 2) {
      toast.info("Chọn ít nhất 2 nguồn để gộp.");
      return false;
    }
    if (!selectedDomain) {
      toast.error("Các nguồn được chọn chưa xác định chủ đề.");
      return false;
    }
    try {
      await taskService.mergeAdminRecordingBatches({
        waveName,
        domain: selectedDomain,
        waveIds,
        batchIds,
        freeBatchIds,
        ...(assignedToUserId ? { assignedToUserId: Number(assignedToUserId) } : {}),
      });
      setSelected(new Set());
      setModal(null);
      setPage(1);
      await loadData();
      toast.success(`Đã gộp thành "${waveName}".`);
      return true;
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || err?.message || "Gộp kho thất bại.");
      return false;
    }
  };

  const lockReason = (item) => {
    if (item.type === "freeDomain") return "Kho tự do theo chủ đề không hỗ trợ gộp";
    if (!item.domain) return "Chưa xác định chủ đề";
    if (selectedDomain && item.domain !== selectedDomain && !selected.has(item.key))
      return `Khác chủ đề (${topicName(selectedDomain, topics)}), không gộp chung được`;
    return "";
  };

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-hidden">
      <div className={`${CARD} flex-1 min-h-[320px] flex flex-col overflow-hidden`}>
        {selectedItems.length > 0 && tab === "waves" ? (
          <div className="shrink-0 min-h-[66px] px-4 py-3 flex flex-wrap items-center justify-between gap-3 border-b border-[#0052CC]/25 bg-[#0052CC]/[0.06]">
            <p className="type-ui text-[#0B3A80] dark:text-[#9DBDF2]" aria-live="polite">
              <b className="font-label">Đã chọn {selectedItems.length} nguồn</b>
              <span className="tabular-nums"> · {fmt(selectedAvailable)} câu sẵn sàng</span>
            </p>
            <div className="flex items-center gap-2">
              {selectedItems.length < 2 && <span className="type-meta text-[#0B3A80] dark:text-[#9DBDF2]">Chọn thêm ít nhất 1 nguồn để gộp</span>}
              <SecondaryBtn onClick={() => setSelected(new Set())}>Bỏ chọn</SecondaryBtn>
              <PrimaryBtn onClick={openMerge}>
                <Combine className="w-4 h-4" /> {selectedItems.length >= 2 ? `Gộp ${selectedItems.length} nguồn` : "Gộp kho"}
              </PrimaryBtn>
            </div>
          </div>
        ) : (
          <div className="shrink-0 min-h-[66px] px-4 py-3 flex flex-wrap items-center justify-between gap-3 border-b border-[#E5E2D8] dark:border-gray-800">
            <div className="min-w-0">
              <div className="flex flex-wrap items-center gap-2">
                <div className="inline-flex rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] p-1 border border-[#E5E2D8] dark:border-gray-700">
                  <button
                    type="button"
                    onClick={() => {
                      setTab("waves");
                      setPage(1);
                    }}
                    className={`px-3 py-1 rounded-lg type-button transition-colors cursor-pointer ${
                      tab === "waves"
                        ? "bg-white dark:bg-[#1C1D22] text-[#16171C] dark:text-white shadow-xs"
                        : "text-[#6E7078] dark:text-gray-400 hover:text-[#16171C] dark:hover:text-white"
                    }`}
                  >
                    Kho ({items.length})
                  </button>
                  <button
                    type="button"
                    onClick={() => {
                      setTab("freeDomains");
                      setSelected(new Set());
                      setPage(1);
                    }}
                    className={`px-3 py-1 rounded-lg type-button transition-colors cursor-pointer ${
                      tab === "freeDomains"
                        ? "bg-white dark:bg-[#1C1D22] text-[#16171C] dark:text-white shadow-xs"
                        : "text-[#6E7078] dark:text-gray-400 hover:text-[#16171C] dark:hover:text-white"
                    }`}
                  >
                    Kho tự do theo Domain ({domainPools.length})
                  </button>
                </div>
              </div>
              <div className="mt-2">
                <Legend />
              </div>
            </div>
            {tab === "waves" && (
              <div className="flex flex-wrap items-center gap-2">
                <span
                  className="p-1.5 text-[#9A9CA3] cursor-help"
                  title="Chỉ gộp được các nguồn cùng chủ đề. Kho đang có nhiệm vụ không gộp được; chỉ câu sẵn sàng được chuyển sang kho mới. Câu bị speaker báo lỗi được khoá lại; reviewer duyệt xong thì câu trở về kho."
                  aria-label="Quy tắc gộp kho"
                >
                  <Info className="w-4 h-4" />
                </span>
                <SecondaryBtn onClick={openMerge}>
                  <Combine className="w-4 h-4" /> Gộp kho
                </SecondaryBtn>
                <SecondaryBtn onClick={() => setModal("history")}>
                  <History className="w-4 h-4" /> Lịch sử nhập
                </SecondaryBtn>
                <PrimaryBtn onClick={() => setModal("import")}>
                  <Upload className="w-4 h-4" /> Nhập kho mới
                </PrimaryBtn>
              </div>
            )}
          </div>
        )}

        <div className="flex-1 min-h-0 overflow-auto">
          <table className={`w-full min-w-[980px] text-left border-collapse type-ui ${pageItems.length === pageSize ? "h-full" : ""}`}>
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 sticky top-0 z-10">
                <th className="pl-4 pr-1 py-2 w-[36px]" aria-label="Chọn" />
                <th className="px-3 py-2 font-label">Tên</th>
                <th className="px-3 py-2 font-label w-[130px]">Chủ đề</th>
                <th className="px-3 py-2 font-label w-[140px]">Trạng thái</th>
                <th className="px-3 py-2 font-label w-[30%]">Tồn kho</th>
                <th className="px-3 py-2 font-label text-right w-[100px] whitespace-nowrap">Sẵn sàng</th>
                <th className="px-3 py-2 font-label w-[110px] whitespace-nowrap">Ngày tạo</th>
                <th className="pr-4 py-2 w-[44px]" aria-label="Thao tác" />
              </tr>
            </thead>
            <tbody className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
              {pageItems.map((item) => {
                const reason = lockReason(item);
                const status = sourceStatus(item);
                return (
                  <tr
                    key={item.key}
                    onClick={() => openDetail(item)}
                    title={item.type === "free" ? "Xem các câu trong kho" : "Xem các câu của đợt"}
                    className={`group transition-colors cursor-pointer ${selected.has(item.key) ? "bg-[#0052CC]/[0.04]" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"}`}
                  >
                    <td className="pl-4 pr-1 py-1.5" onClick={(e) => e.stopPropagation()}>
                      <input
                        type="checkbox"
                        checked={selected.has(item.key)}
                        disabled={!!reason}
                        onChange={() => toggle(item.key)}
                        title={reason || "Chọn để gộp"}
                        aria-label={`Chọn ${item.name}`}
                        className="w-4 h-4 accent-[#0052CC] cursor-pointer disabled:cursor-not-allowed disabled:opacity-40"
                      />
                    </td>
                    <td className="px-3 py-1.5 min-w-0">
                      <p className="font-bold text-[#16171C] dark:text-gray-100 truncate flex items-center gap-1">
                        <span className="truncate group-hover:underline">{item.name}</span>
                        <ChevronRight className="w-3.5 h-3.5 shrink-0 text-[#9A9CA3] opacity-0 group-hover:opacity-100 transition-opacity" />
                      </p>
                      <p className="type-caption text-[#9A9CA3] truncate">{item.subtitle}</p>
                    </td>
                    <td className="px-3 py-1.5">
                      <DomainChip domain={item.domain} topics={topics} />
                    </td>
                    <td className="px-3 py-1.5">
                      <span className="inline-flex px-2 py-0.5 rounded-full type-caption font-label whitespace-nowrap" style={{ background: status.bg, color: status.color }}>
                        {status.label}
                      </span>
                    </td>
                    <td className="px-3 py-1.5">
                      <StockBar counts={item.counts} />
                      <p className="mt-1 type-caption text-[#9A9CA3] tabular-nums">
                        Đã ghi {fmt(item.counts.recorded)} · Trong nhiệm vụ {fmt(item.counts.inTask)}
                        {item.counts.locked > 0 && (
                          <span className="inline-flex items-center gap-0.5 ml-1 text-[#8B5E0F]">
                            · <Lock className="w-3 h-3" /> {fmt(item.counts.locked)} bị khoá
                          </span>
                        )}
                      </p>
                    </td>
                    <td className="px-3 py-1.5 text-right font-bold tabular-nums text-[#16171C] dark:text-gray-100">{fmt(item.counts.available)}</td>
                    <td className="px-4 py-1.5 whitespace-nowrap text-[#6E7078] dark:text-gray-400 tabular-nums">{formatDate(item.createdAt)}</td>
                    <td className="pr-4 py-1.5 text-right" onClick={(e) => e.stopPropagation()}>
                      {/* Chỉ kho Wave có API xoá */}
                      {item.type === "wave" && (
                        <button
                          type="button"
                          onClick={() => setDeleteTarget(item)}
                          title="Xoá kho"
                          aria-label={`Xoá kho ${item.name}`}
                          className="p-1.5 rounded-lg text-[#9A9CA3] hover:bg-[#FDECEC] hover:text-[#B42318] transition-colors cursor-pointer"
                        >
                          <Trash2 className="w-4 h-4" />
                        </button>
                      )}
                    </td>
                  </tr>
                );
              })}
              {loading && (
                <tr><td colSpan={8} className="px-4 py-12 text-center type-ui text-[#9A9CA3]">Đang tải danh sách kho...</td></tr>
              )}
              {!loading && visible.length === 0 && (
                <tr>
                  <td colSpan={8} className="px-4 py-12 text-center type-ui text-[#9A9CA3]">
                    {tab === "freeDomains" ? "Chưa có kho tự do nào." : "Chưa có kho câu nào."}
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
            onPageChange={setPage}
            pageSize={pageSize}
            onPageSizeChange={(size) => {
              setPageSize(size);
              setPage(1);
            }}
            accent={ADMIN_ACCENT}
            variant="soft"
            compact
          />
        </div>
      </div>

      {modal === "import" && <ImportBatchModal topics={topics} onClose={() => setModal(null)} onImported={setActiveImportJob} />}
      {modal === "history" && <ImportHistoryModal onClose={() => setModal(null)} />}
      {!modal && resultJobId != null && <ImportHistoryModal key={resultJobId} initialJobId={resultJobId} onClose={() => setResultJobId(null)} />}
      {modal === "merge" && <MergeModal items={selectedItems} topics={topics} managers={managers} onClose={() => setModal(null)} onMerge={handleMerge} />}
      {freeDetail && <FreeBatchDetailModal item={freeDetail} onClose={() => setFreeDetail(null)} />}
      {deleteTarget && (
        <DeleteWaveModal
          item={deleteTarget}
          onClose={() => setDeleteTarget(null)}
          onDeleted={() => {
            setDeleteTarget(null);
            setSelected((prev) => {
              const next = new Set(prev);
              next.delete(deleteTarget.key);
              return next;
            });
            loadData();
          }}
        />
      )}
    </div>
  );
}
