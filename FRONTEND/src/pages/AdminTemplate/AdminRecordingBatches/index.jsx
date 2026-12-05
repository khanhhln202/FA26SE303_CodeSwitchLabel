import { useCallback, useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { toast } from "sonner";
import { ChevronRight, Combine, FileUp, Info, Lock, Upload, X } from "lucide-react";
import { ADMIN_ACCENT, DANGER } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { isRecording, topicName } from "./batchHelpers";
import Pagination from "../../../components/Pagination/Pagination";

const STOCK_PARTS = [
  { key: "recorded", label: "Đã ghi xong", color: "#2E9E6B" },
  { key: "inTask", label: "Trong nhiệm vụ", color: "#7FA7E6" },
  { key: "locked", label: "Bị khoá", color: "#E0A23B" },
  { key: "available", label: "Sẵn sàng", color: "#C9CCD3" },
];

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT =
  "w-full h-10 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]";

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
const totalOf = (counts) => STOCK_PARTS.reduce((sum, p) => sum + (counts[p.key] || 0), 0);
const formatDate = (iso) => (iso ? new Date(iso).toLocaleDateString("vi-VN", { day: "2-digit", month: "2-digit", year: "numeric" }) : "—");
const batchStatus = (b) => {
  if (b.mergedInto) return { label: "Đã gộp", bg: "#F0EEE6", color: "#6E7078" };
  if (isRecording(b)) return { label: "Đang ghi âm", bg: "#15803D14", color: ADMIN_ACCENT };
  if (b.counts.recorded === 0) return { label: "Sẵn sàng", bg: "#E8F5EE", color: "#1F5C3F" };
  return { label: "Đã ghi âm xong", bg: "#F0EEE6", color: "#6E7078" };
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
      title="Nhập đợt câu mới"
      onClose={() => !submitting && onClose()}
      footer={
        <>
          <SecondaryBtn onClick={onClose} disabled={submitting}>Huỷ</SecondaryBtn>
          <PrimaryBtn onClick={submit} disabled={submitting}>
            <Upload className="w-4 h-4" /> {submitting ? "Đang tải lên..." : "Nhập câu"}
          </PrimaryBtn>
        </>
      }
    >
      <div className="space-y-3.5">
        <Field label="Tên đợt nhập" error={touched && !batchName.trim() ? "Nhập tên đợt, ví dụ: Đợt ghi âm tháng 12." : ""}>
          <input maxLength={200} value={batchName} onChange={(e) => setBatchName(e.target.value)} placeholder="Đợt ghi âm tháng 12" className={INPUT} />
        </Field>
        <Field label="File câu (.json hoặc .txt)" error={touched && !file ? "Chọn file JSON hoặc TXT." : ""}>
          <label className="flex items-center gap-2.5 px-3.5 py-3 rounded-xl border border-dashed border-[#D8D5CB] dark:border-gray-700 bg-[#F7F5EF] dark:bg-[#25272E] cursor-pointer hover:border-[#15803D]">
            <FileUp className="w-4 h-4 shrink-0" style={{ color: ADMIN_ACCENT }} />
            <span className={`type-ui truncate ${file ? "text-[#16171C] dark:text-gray-100" : "text-[#9A9CA3]"}`}>{file?.name || "Chọn file trên máy"}</span>
            <input type="file" accept=".json,.txt" className="hidden" onChange={(e) => setFile(e.target.files?.[0] || null)} />
          </label>
        </Field>
        <Field label="Chủ đề của đợt" error={touched && !domain ? "Chọn chủ đề cho đợt nhập." : ""}>
          <select value={domain} onChange={(e) => setDomain(e.target.value)} className={`${INPUT} cursor-pointer`}>
            <option value="">Chọn chủ đề</option>
            {topics.map((t) => (
              <option key={t.code} value={t.code}>
                {t.name}
              </option>
            ))}
          </select>
        </Field>
        <p className="-mt-2 type-caption text-[#9A9CA3]">Mỗi đợt chỉ một chủ đề; mọi câu trong file thuộc chủ đề này.</p>
        <p className="type-caption text-[#9A9CA3]">Câu nhập vào nằm trong kho ở trạng thái sẵn sàng, chưa thuộc nhiệm vụ nào.</p>
      </div>
    </Modal>
  );
}

function MergeModal({ batches, onClose, onMerge }) {
  const [name, setName] = useState("");
  const [touched, setTouched] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const total = batches.reduce((sum, b) => sum + b.counts.available, 0);
  const nameError = !name.trim() ? "Đặt tên cho đợt mới." : "";

  const submit = async () => {
    setTouched(true);
    if (nameError || submitting) return;
    setSubmitting(true);
    try {
      await onMerge(name.trim());
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal
      title={`Gộp ${batches.length} đợt`}
      onClose={onClose}
      footer={
        <>
          <SecondaryBtn onClick={onClose} disabled={submitting}>Huỷ</SecondaryBtn>
          <PrimaryBtn onClick={submit} disabled={submitting}>
            <Combine className="w-4 h-4" /> {submitting ? "Đang gộp..." : "Gộp đợt"}
          </PrimaryBtn>
        </>
      }
    >
      <div className="space-y-1.5">
        {batches.map((b) => (
          <div key={b.batchId} className="flex items-center justify-between gap-3 px-3 py-2 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] type-ui">
            <span className="text-[#16171C] dark:text-gray-100 truncate">
              {b.batchName}
            </span>
            <span className="text-[#6E7078] dark:text-gray-400 tabular-nums shrink-0">{fmt(b.counts.available)} câu</span>
          </div>
        ))}
      </div>
      <p className="mt-3 type-ui text-[#16171C] dark:text-gray-100">Đợt mới có <b className="font-label tabular-nums">{fmt(total)}</b> câu sẵn sàng.</p>
      <div className="mt-3 space-y-3">
        <Field label="Tên đợt mới" error={touched ? nameError : ""}>
          <input maxLength={200} autoFocus value={name} onChange={(e) => setName(e.target.value)} placeholder="Đợt ghi âm tháng 1/2027" className={INPUT} />
        </Field>
      </div>
      <p className="mt-3 type-caption text-[#9A9CA3]">Chỉ câu sẵn sàng được chuyển sang đợt mới. Câu đã ghi âm vẫn ở đợt cũ để giữ lịch sử.</p>
    </Modal>
  );
}

export default function AdminRecordingBatches() {
  const [batches, setBatches] = useState([]);
  const [topics, setTopics] = useState([]);
  const [loading, setLoading] = useState(true);
  const [selected, setSelected] = useState(() => new Set());
  const [modal, setModal] = useState(null);
  const [activeImportJob, setActiveImportJob] = useState(null);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const navigate = useNavigate();

  const loadData = useCallback(async () => {
    try {
      const [firstPage, topicRes] = await Promise.all([
        adminService.getImportBatches({ page: 1, pageSize: 100 }),
        adminService.getTopics(),
      ]);
      const totalPages = Number(firstPage?.totalPages) || Math.ceil(Number(firstPage?.total || 0) / Number(firstPage?.pageSize || 100));
      const extraPages = await Promise.all(
        Array.from({ length: Math.max(0, totalPages - 1) }, (_, index) =>
          adminService.getImportBatches({ page: index + 2, pageSize: 100 })
        )
      );
      const rawBatches = [...(firstPage?.items || []), ...extraPages.flatMap((result) => result?.items || [])];
      const activeTopics = (Array.isArray(topicRes) ? topicRes : topicRes?.items || []).filter((t) => t.isActive !== false);
      setTopics(activeTopics);

      const mapped = rawBatches
        .sort((a, b) => new Date(b.createdAt) - new Date(a.createdAt))
        .map((batch) => ({
          batchId: batch.batchId,
          batchName: batch.batchName,
          fileName: batch.fileName,
          scriptCount: Number(batch.scriptCount || 0),
          domain: batch.domain,
          createdAt: batch.createdAt,
          mergedInto: batch.mergedInto,
          counts: {
            available: Number(batch.counts?.available || 0),
            inTask: Number(batch.counts?.inTask || 0),
            recorded: Number(batch.counts?.recorded || 0),
            locked: Number(batch.counts?.locked || 0),
          },
        }));
      setBatches(mapped);
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Không tải được danh sách đợt.");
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

  const totalPages = Math.max(1, Math.ceil(batches.length / pageSize));
  const current = Math.min(page, totalPages);
  const pageBatches = batches.slice((current - 1) * pageSize, current * pageSize);

  const toggle = (id) =>
    setSelected((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  const selectedBatches = batches.filter((b) => selected.has(b.batchId));
  const selectedDomain = selectedBatches[0]?.domain;
  const selectedAvailable = selectedBatches.reduce((sum, b) => sum + b.counts.available, 0);

  const openMerge = () => {
    if (selected.size >= 2) return setModal("merge");
    toast.info(selected.size === 0 ? "Tick chọn ít nhất 2 đợt trong bảng để gộp." : "Chọn thêm ít nhất 1 đợt nữa để gộp.");
  };

  const handleMerge = async (batchName) => {
    const batchIds = selectedBatches.map((b) => Number(b.batchId));
    if (batchIds.length < 2) {
      toast.info("Chọn ít nhất 2 đợt để gộp.");
      return false;
    }
    try {
      await adminService.mergeImportBatches({ batchIds, batchName });
      setSelected(new Set());
      setModal(null);
      setPage(1);
      await loadData();
      toast.success(`Đã gộp thành "${batchName}".`);
      return true;
    } catch (err) {
      toast.error(err?.response?.data?.detail || err?.response?.data?.title || err?.message || "Gộp đợt thất bại.");
      return false;
    }
  };

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-hidden">
      <div className={`${CARD} flex-1 min-h-[320px] flex flex-col overflow-hidden`}>
        {selected.size > 0 ? (
          <div className="shrink-0 min-h-[66px] px-4 py-3 flex flex-wrap items-center justify-between gap-3 border-b border-[#15803D]/25 bg-[#15803D]/[0.06]">
            <p className="type-ui text-[#0B3A80] dark:text-[#9DBDF2]" aria-live="polite">
              <b className="font-label">Đã chọn {selected.size} đợt</b>
              <span className="tabular-nums"> · {fmt(selectedAvailable)} câu sẵn sàng</span>
            </p>
            <div className="flex items-center gap-2">
              {selected.size < 2 && <span className="type-meta text-[#0B3A80] dark:text-[#9DBDF2]">Chọn thêm ít nhất 1 đợt để gộp</span>}
              <SecondaryBtn onClick={() => setSelected(new Set())}>Bỏ chọn</SecondaryBtn>
              <PrimaryBtn onClick={openMerge}>
                <Combine className="w-4 h-4" /> {selected.size >= 2 ? `Gộp ${selected.size} đợt` : "Gộp đợt"}
              </PrimaryBtn>
            </div>
          </div>
        ) : (
          <div className="shrink-0 min-h-[66px] px-4 py-3 flex flex-wrap items-center justify-between gap-3 border-b border-[#E5E2D8] dark:border-gray-800">
            <div className="min-w-0">
              <p className="type-label font-label text-[#16171C] dark:text-gray-200">Kho câu theo đợt nhập ({batches.length})</p>
              <div className="mt-1.5">
                <Legend />
              </div>
            </div>
            <div className="flex items-center gap-2">
              <span
                className="p-1.5 text-[#9A9CA3] cursor-help"
                title="Chỉ gộp được các đợt cùng chủ đề và không đang ghi âm. Câu bị speaker báo lỗi được khoá lại; reviewer duyệt xong thì câu trở về kho."
                aria-label="Quy tắc gộp đợt"
              >
                <Info className="w-4 h-4" />
              </span>
              <SecondaryBtn onClick={openMerge}>
                <Combine className="w-4 h-4" /> Gộp đợt
              </SecondaryBtn>
              <PrimaryBtn onClick={() => setModal("import")}>
                <Upload className="w-4 h-4" /> Nhập đợt mới
              </PrimaryBtn>
            </div>
          </div>
        )}

        <div className="flex-1 min-h-0 overflow-auto">
          <table className={`w-full min-w-[820px] text-left border-collapse type-ui ${pageBatches.length === pageSize ? "h-full" : ""}`}>
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 sticky top-0 z-10">
                <th className="pl-4 pr-1 py-2 w-[36px]" aria-label="Chọn" />
                <th className="px-3 py-2 font-label">Đợt nhập</th>
                <th className="px-3 py-2 font-label w-[130px]">Chủ đề</th>
                <th className="px-3 py-2 font-label w-[140px]">Trạng thái</th>
                <th className="px-3 py-2 font-label w-[32%]">Tồn kho</th>
                <th className="px-3 py-2 font-label text-right w-[100px] whitespace-nowrap">Sẵn sàng</th>
                <th className="px-3 py-2 font-label w-[110px] whitespace-nowrap">Ngày nhập</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
              {pageBatches.map((b) => {
                const otherDomain = selectedDomain && b.domain !== selectedDomain && !selected.has(b.batchId);
                const lockReason = isRecording(b)
                  ? "Đang ghi âm, không gộp được"
                  : b.counts.available === 0
                    ? "Hết câu sẵn sàng"
                    : otherDomain
                      ? `Khác chủ đề (${topicName(selectedDomain, topics)}), không gộp chung được`
                      : "";
                const status = batchStatus(b);
                return (
                  <tr
                    key={b.batchId}
                    onClick={() => navigate(`/admin/recording-batches/${b.batchId}`)}
                    title="Xem các câu của đợt"
                    className={`group transition-colors cursor-pointer ${selected.has(b.batchId) ? "bg-[#15803D]/[0.04]" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"}`}
                  >
                    <td className="pl-4 pr-1 py-1.5" onClick={(e) => e.stopPropagation()}>
                      <input
                        type="checkbox"
                        checked={selected.has(b.batchId)}
                        disabled={!!lockReason}
                        onChange={() => toggle(b.batchId)}
                        title={lockReason || "Chọn để gộp"}
                        aria-label={`Chọn ${b.batchName}`}
                        className="w-4 h-4 accent-[#15803D] cursor-pointer disabled:cursor-not-allowed disabled:opacity-40"
                      />
                    </td>
                    <td className="px-3 py-1.5 min-w-0">
                      <p className="font-bold text-[#16171C] dark:text-gray-100 truncate flex items-center gap-1">
                        <span className="truncate group-hover:underline">{b.batchName}</span>
                        <ChevronRight className="w-3.5 h-3.5 shrink-0 text-[#9A9CA3] opacity-0 group-hover:opacity-100 transition-opacity" />
                      </p>
                      <p className="type-caption text-[#9A9CA3] truncate">
                        {b.mergedInto
                          ? `Câu sẵn sàng đã gộp vào "${b.mergedInto}"`
                          : `${b.fileName} · ${fmt(b.scriptCount || totalOf(b.counts))} câu`}
                      </p>
                    </td>
                    <td className="px-3 py-1.5">
                      <DomainChip domain={b.domain} topics={topics} />
                    </td>
                    <td className="px-3 py-1.5">
                      <span className="inline-flex px-2 py-0.5 rounded-full type-caption font-label whitespace-nowrap" style={{ background: status.bg, color: status.color }}>
                        {status.label}
                      </span>
                    </td>
                    <td className="px-3 py-1.5">
                      <StockBar counts={b.counts} />
                      <p className="mt-1 type-caption text-[#9A9CA3] tabular-nums">
                        Đã ghi {fmt(b.counts.recorded)} · Trong nhiệm vụ {fmt(b.counts.inTask)}
                        {b.counts.locked > 0 && (
                          <span className="inline-flex items-center gap-0.5 ml-1 text-[#8B5E0F]">
                            · <Lock className="w-3 h-3" /> {fmt(b.counts.locked)} bị khoá
                          </span>
                        )}
                      </p>
                    </td>
                    <td className="px-3 py-1.5 text-right font-bold tabular-nums text-[#16171C] dark:text-gray-100">{fmt(b.counts.available)}</td>
                    <td className="px-4 py-1.5 whitespace-nowrap text-[#6E7078] dark:text-gray-400 tabular-nums">{formatDate(b.createdAt)}</td>
                  </tr>
                );
              })}
              {loading && (
                <tr><td colSpan={7} className="px-4 py-12 text-center type-ui text-[#9A9CA3]">Đang tải danh sách đợt...</td></tr>
              )}
              {!loading && batches.length === 0 && (
                <tr>
                  <td colSpan={7} className="px-4 py-12 text-center type-ui text-[#9A9CA3]">
                    Chưa có đợt nào.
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
      {modal === "merge" && <MergeModal batches={selectedBatches} onClose={() => setModal(null)} onMerge={handleMerge} />}
    </div>
  );
}
