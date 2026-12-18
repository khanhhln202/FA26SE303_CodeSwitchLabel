import { useEffect, useMemo, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { ChevronRight, Combine, FileUp, History, Info, Loader2, Lock, Upload, X } from "lucide-react";
import { ADMIN_ACCENT, DANGER } from "../../../constants/theme";
import { getTopicsApi } from "../../../services/configApi";
import { WAREHOUSE_KEYS, apiMessage, warehouseService } from "../../../services/warehouseService";
import Pagination from "../../../components/Pagination/Pagination";
import ImportHistoryModal from "../../../components/ImportHistory/ImportHistoryModal";
import { STOCK_PARTS, fmt, formatDate, isRecording, toPoolRow, toWaveRow, topicName, totalOf, waveStatus } from "./warehouseHelpers";

/**
 * Kho câu của Task Manager: kho tự do theo chủ đề và các đợt mình phụ trách, chung 1 danh sách.
 * Nối API thật (bản mẫu: AdminRecordingBatchesSample).
 */

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT =
  "w-full h-10 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]";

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

// Kho tự do: chỉ có 2 phần - câu sẵn sàng tạo đợt và câu đóng góp đang chờ duyệt
const PENDING_COLOR = "#B7ABEA";
function FreeStockBar({ available, pending }) {
  const total = available + pending || 1;
  return (
    <div className="h-2.5 w-full rounded-full overflow-hidden flex bg-[#F0EEE6] dark:bg-gray-800">
      {available > 0 && <div title={`Sẵn sàng: ${fmt(available)} câu`} style={{ width: `${(available / total) * 100}%`, background: "#C9CCD3" }} />}
      {pending > 0 && <div title={`Chờ duyệt: ${fmt(pending)} câu`} style={{ width: `${(pending / total) * 100}%`, background: PENDING_COLOR }} />}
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
      <span className="inline-flex items-center gap-1.5 type-caption text-[#6E7078] dark:text-gray-400">
        <span className="w-2.5 h-2.5 rounded-sm" style={{ background: PENDING_COLOR }} />
        Chờ duyệt (kho tự do)
      </span>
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

function Field({ label, error, children }) {
  return (
    <label className="block">
      <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">{label}</span>
      <div className="mt-1">{children}</div>
      {error && (
        <span className="mt-1 block type-caption" style={{ color: DANGER }}>
          {error}
        </span>
      )}
    </label>
  );
}

// Mỗi đợt nhập đúng 1 chủ đề
function DomainChip({ domain, topics }) {
  if (!domain) return <span className="type-caption text-[#9A9CA3]">—</span>;
  return (
    <span className="inline-flex px-2 py-0.5 rounded-md type-caption font-label whitespace-nowrap bg-[#F0EEE7] text-[#4A4C53] dark:bg-[#25272E] dark:text-gray-300">
      {topicName(domain, topics)}
    </span>
  );
}

// Backend nhận file tối đa 20 MB
const MAX_FILE_SIZE = 20 * 1024 * 1024;

function ImportBatchModal({ topics, pending, onClose, onImport }) {
  const [batchName, setBatchName] = useState("");
  const [file, setFile] = useState(null);
  const [domain, setDomain] = useState("");
  const [touched, setTouched] = useState(false);

  // Mỗi đợt đúng 1 chủ đề, bắt buộc với mọi loại file
  const tooBig = file && file.size > MAX_FILE_SIZE;
  const submit = () => {
    setTouched(true);
    if (!batchName.trim() || !file || tooBig || !domain || pending) return;
    onImport({ file, waveName: batchName.trim(), domain });
  };

  return (
    <Modal
      title="Nhập đợt câu mới"
      onClose={onClose}
      footer={
        <>
          <SecondaryBtn onClick={onClose}>Huỷ</SecondaryBtn>
          <PrimaryBtn onClick={submit} disabled={pending}>
            {pending ? <Loader2 className="w-4 h-4 animate-spin" /> : <Upload className="w-4 h-4" />} {pending ? "Đang gửi..." : "Nhập câu"}
          </PrimaryBtn>
        </>
      }
    >
      <div className="space-y-3.5">
        <Field label="Tên đợt nhập" error={touched && !batchName.trim() ? "Nhập tên đợt, ví dụ: Đợt ghi âm tháng 12." : ""}>
          <input maxLength={255} value={batchName} onChange={(e) => setBatchName(e.target.value)} placeholder="Đợt ghi âm tháng 12" className={INPUT} />
        </Field>
        <Field label="File câu (.json hoặc .txt)" error={tooBig ? "File tối đa 20 MB." : touched && !file ? "Chọn file JSON hoặc TXT." : ""}>
          <label className="flex items-center gap-2.5 px-3.5 py-3 rounded-xl border border-dashed border-[#D8D5CB] dark:border-gray-700 bg-[#F7F5EF] dark:bg-[#25272E] cursor-pointer hover:border-[#15803D]">
            <FileUp className="w-4 h-4 shrink-0" style={{ color: ADMIN_ACCENT }} />
            <span className={`type-ui truncate ${file ? "text-[#16171C] dark:text-gray-100" : "text-[#9A9CA3]"}`}>{file ? file.name : "Chọn file trên máy"}</span>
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
        {!(touched && !domain) && <p className="-mt-2.5 type-caption text-[#9A9CA3]">Mỗi đợt chỉ một chủ đề; mọi câu trong file thuộc chủ đề này.</p>}
        <p className="type-caption text-[#9A9CA3]">Câu nhập vào phải chờ duyệt; duyệt xong mới sẵn sàng để ghi âm.</p>
      </div>
    </Modal>
  );
}

// Gộp câu sẵn sàng của nhiều đợt thành một đợt mới; câu đã ghi âm ở lại đợt cũ để giữ lịch sử
const todayDM = () => {
  const d = new Date();
  return `${String(d.getDate()).padStart(2, "0")}/${String(d.getMonth() + 1).padStart(2, "0")}`;
};

// Chỉ chọn 1 kho tự do = "Tạo đợt từ kho tự do": lấy N câu sẵn sàng (mặc định tất cả) sang đợt mới, kho tự do vẫn mở nhận câu
function MergeModal({ batches, topics, pending, onClose, onMerge }) {
  const freeOnly = batches.length === 1 && batches[0].kind === "free";
  const total = batches.reduce((sum, b) => sum + b.counts.available, 0);
  const [name, setName] = useState(freeOnly ? `Đợt tự do · ${topicName(batches[0].domain, topics)} · ${todayDM()}` : "");
  const [qty, setQty] = useState(String(total));
  const [touched, setTouched] = useState(false);
  const qtyNum = Number(qty);
  const nameError = touched && !name.trim() ? "Đặt tên cho đợt mới." : "";
  const qtyError =
    touched && freeOnly && (!Number.isInteger(qtyNum) || qtyNum < 1 || qtyNum > total) ? `Nhập từ 1 đến ${fmt(total)} câu.` : "";

  const submit = () => {
    setTouched(true);
    if (!name.trim() || pending) return;
    if (freeOnly && (!Number.isInteger(qtyNum) || qtyNum < 1 || qtyNum > total)) return;
    onMerge(name.trim(), freeOnly ? qtyNum : total);
  };

  return (
    <Modal
      title={freeOnly ? "Tạo đợt từ kho tự do" : `Gộp ${batches.length} kho`}
      onClose={onClose}
      footer={
        <>
          <SecondaryBtn onClick={onClose}>Huỷ</SecondaryBtn>
          <PrimaryBtn onClick={submit} disabled={pending}>
            {pending ? <Loader2 className="w-4 h-4 animate-spin" /> : <Combine className="w-4 h-4" />} {freeOnly ? "Tạo đợt" : "Gộp đợt"}
          </PrimaryBtn>
        </>
      }
    >
      <div className="space-y-1.5">
        {batches.map((b) => (
          <div key={b.batchId} className="flex items-center justify-between gap-3 px-3 py-2 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] type-ui">
            <span className="text-[#16171C] dark:text-gray-100 truncate">{b.batchName}</span>
            <span className="text-[#6E7078] dark:text-gray-400 tabular-nums shrink-0">{fmt(b.counts.available)} câu</span>
          </div>
        ))}
      </div>
      {freeOnly ? (
        <div className="mt-3">
          <Field label={`Số câu lấy sang đợt mới (tối đa ${fmt(total)})`} error={qtyError}>
            <input type="number" min={1} max={total} step={1} value={qty} onChange={(e) => setQty(e.target.value)} className={`${INPUT} tabular-nums`} />
          </Field>
        </div>
      ) : (
        <p className="mt-3 type-ui text-[#16171C] dark:text-gray-100">
          Đợt mới có <b className="font-label tabular-nums">{fmt(total)}</b> câu sẵn sàng.
        </p>
      )}
      <div className="mt-3">
        <Field label="Tên đợt mới" error={nameError}>
          <input autoFocus maxLength={255} value={name} onChange={(e) => setName(e.target.value)} placeholder="Đợt ghi âm tháng 1/2027" className={INPUT} />
        </Field>
      </div>
      <p className="mt-3 type-caption text-[#9A9CA3]">
        {freeOnly
          ? "Câu được chốt lúc bấm Tạo đợt. Kho tự do vẫn mở: câu đóng góp mới tiếp tục vào kho, lần sau tạo đợt tiếp."
          : "Chỉ câu sẵn sàng được chuyển sang đợt mới. Câu đã ghi âm vẫn ở đợt cũ để giữ lịch sử; nhiệm vụ của đợt cũ chuyển theo sang đợt mới."}
      </p>
    </Modal>
  );
}

const isJobRunning = (job) => !job || ["Queued", "Processing"].includes(job.status);

export default function TaskManagerWarehouse() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [selected, setSelected] = useState(() => new Set());
  const [modal, setModal] = useState(null); // "import" | "history" | "merge" | null
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [importJobId, setImportJobId] = useState(null);

  const wavesQuery = useQuery({ queryKey: WAREHOUSE_KEYS.waves, queryFn: warehouseService.getAllWaves });
  const poolsQuery = useQuery({ queryKey: WAREHOUSE_KEYS.pools, queryFn: warehouseService.getDomainPools });
  const topicsQuery = useQuery({ queryKey: WAREHOUSE_KEYS.topics, queryFn: getTopicsApi });
  const topics = useMemo(() => (topicsQuery.data || []).filter((t) => t.isActive !== false), [topicsQuery.data]);

  const rows = useMemo(() => {
    const waves = wavesQuery.data || [];
    const nameById = new Map(waves.map((w) => [w.waveId, w.waveName]));
    return [...(poolsQuery.data || []).map(toPoolRow), ...waves.map((w) => toWaveRow(w, nameById))];
  }, [wavesQuery.data, poolsQuery.data]);

  const loading = wavesQuery.isPending || poolsQuery.isPending;
  // 1 trong 2 API lỗi thì vẫn hiện phần tải được, kèm dòng báo lỗi
  const failed = [wavesQuery.error && "các đợt", poolsQuery.error && "kho tự do"].filter(Boolean);
  const reload = () => queryClient.invalidateQueries({ queryKey: WAREHOUSE_KEYS.all });

  // Câu được nhập nền: hỏi lại tới khi xong rồi tải lại kho
  const { data: importDetail } = useQuery({
    queryKey: ["manager-import-job", importJobId],
    queryFn: () => warehouseService.getImportJob(importJobId),
    enabled: importJobId != null,
    refetchInterval: ({ state }) => (isJobRunning(state.data?.job) ? 3000 : false),
  });
  const importJob = importJobId != null ? importDetail?.job : null;
  const importing = importJobId != null && isJobRunning(importJob);
  const finishedStatus = importJob && !isJobRunning(importJob) ? importJob.status : null;
  useEffect(() => {
    if (!finishedStatus) return;
    queryClient.invalidateQueries({ queryKey: WAREHOUSE_KEYS.all });
    if (finishedStatus === "Failed") toast.error(importJob.error || "Nhập câu thất bại.");
    else toast.success(`Đã nhập ${fmt(importJob.imported)} câu${importJob.skipped ? `, bỏ qua ${fmt(importJob.skipped)} câu` : ""}.`);
    // Chỉ báo 1 lần khi job đổi sang trạng thái kết thúc
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [importJobId, finishedStatus]);

  // Có câu bị bỏ qua hoặc tệp bị lỗi thì mở bảng kết quả để xem lý do
  const showResult = finishedStatus === "Failed" || (finishedStatus && importJob.skipped > 0);

  const importMutation = useMutation({
    mutationFn: warehouseService.importWave,
    onSuccess: (res) => {
      setModal(null);
      setPage(1);
      setImportJobId(res?.importJob?.jobId ?? null);
      reload();
      toast.info("Đã nhận file, hệ thống đang nhập câu vào đợt.");
    },
    onError: (err) => toast.error(apiMessage(err, "Không nhập được file câu.")),
  });

  const totalPages = Math.max(1, Math.ceil(rows.length / pageSize));
  const current = Math.min(page, totalPages);
  const pageBatches = rows.slice((current - 1) * pageSize, current * pageSize);

  const toggle = (id) =>
    setSelected((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  const selectedBatches = rows.filter((b) => selected.has(b.batchId));
  const selectedDomain = selectedBatches[0]?.domain;
  const selectedAvailable = selectedBatches.reduce((sum, b) => sum + b.counts.available, 0);
  // Chọn đúng 1 kho tự do là đủ để tạo đợt mới từ kho đó
  const freeOnly = selectedBatches.length === 1 && selectedBatches[0].kind === "free";
  const canMerge = selected.size >= 2 || freeOnly;
  const unit = "kho";

  // Nút gộp luôn bấm được (không disable); chưa đủ điều kiện thì nói rõ cần làm gì
  const openMerge = () => {
    if (canMerge) return setModal("merge");
    toast.info(
      selected.size === 0
        ? "Tick 1 kho tự do để tạo đợt, hoặc ít nhất 2 kho cùng chủ đề để gộp."
        : `Chọn thêm ít nhất 1 ${unit} nữa để gộp.`
    );
  };

  const mergeMutation = useMutation({
    mutationFn: ({ name, qty }) =>
      freeOnly
        ? warehouseService.createWaveFromDomainPool({ waveName: name, domain: selectedDomain, count: qty })
        : warehouseService.mergeWaves({
            waveName: name,
            domain: selectedDomain,
            waveIds: selectedBatches.filter((b) => b.kind === "wave").map((b) => b.waveId),
            includeDomainPool: selectedBatches.some((b) => b.kind === "free"),
          }),
    onSuccess: (_, { name, qty }) => {
      toast.success(freeOnly ? `Đã tạo "${name}" với ${fmt(qty)} câu.` : `Đã gộp thành "${name}".`);
      setSelected(new Set());
      setModal(null);
      setPage(1);
    },
    onError: (err) => toast.error(apiMessage(err, freeOnly ? "Không tạo được đợt." : "Không gộp được đợt.")),
    onSettled: reload,
  });

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-hidden">

      <div className={`${CARD} flex-1 min-h-[320px] flex flex-col overflow-hidden`}>
        {/* Có đợt được chọn thì header thành thanh thao tác (kiểu Gmail/GitHub); min-h giữ chiều cao để bảng không nhảy */}
        {selected.size > 0 ? (
          <div className="shrink-0 min-h-[66px] px-4 py-3 flex flex-wrap items-center justify-between gap-3 border-b border-[#15803D]/25 bg-[#15803D]/[0.06]">
            <p className="type-ui text-[#0B3A80] dark:text-[#9DBDF2]" aria-live="polite">
              <b className="font-label">Đã chọn {selected.size} {unit}</b>
              <span className="tabular-nums"> · {fmt(selectedAvailable)} câu sẵn sàng</span>
            </p>
            <div className="flex items-center gap-2">
              {!canMerge && <span className="type-meta text-[#0B3A80] dark:text-[#9DBDF2]">Chọn thêm ít nhất 1 {unit} để gộp</span>}
              <SecondaryBtn onClick={() => setSelected(new Set())}>Bỏ chọn</SecondaryBtn>
              <PrimaryBtn onClick={openMerge}>
                <Combine className="w-4 h-4" /> {freeOnly ? "Tạo đợt từ kho tự do" : selected.size >= 2 ? `Gộp ${selected.size} ${unit}` : "Gộp đợt"}
              </PrimaryBtn>
            </div>
          </div>
        ) : (
          <div className="shrink-0 min-h-[66px] px-4 py-3 flex flex-wrap items-center justify-between gap-3 border-b border-[#E5E2D8] dark:border-gray-800">
            <div className="min-w-0">
              <p className="type-label font-label text-[#16171C] dark:text-gray-200">
                Kho câu ({rows.length})
              </p>
              <div className="mt-1.5">
                <Legend />
              </div>
            </div>
            <div className="flex items-center gap-2">
              {importing && (
                <span role="status" className="inline-flex items-center gap-1.5 type-caption text-[#6E7078] dark:text-gray-400 tabular-nums">
                  <Loader2 className="w-3.5 h-3.5 animate-spin" />
                  Đang nhập câu{importJob?.total ? ` ${fmt(importJob.processed)}/${fmt(importJob.total)}` : "..."}
                </span>
              )}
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
              <SecondaryBtn onClick={() => setModal("history")}>
                <History className="w-4 h-4" /> Lịch sử nhập
              </SecondaryBtn>
              <PrimaryBtn onClick={() => setModal("import")}>
                <Upload className="w-4 h-4" /> Nhập đợt mới
              </PrimaryBtn>
            </div>
          </div>
        )}

        <div className="flex-1 min-h-0 overflow-auto">
          {/* Trang đủ hàng thì bảng cao full khung -> 10 dòng giãn đều, giống trang Giao task */}
          <table className={`w-full min-w-[820px] text-left border-collapse type-ui ${pageBatches.length === pageSize ? "h-full" : ""}`}>
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 sticky top-0 z-10">
                <th className="pl-4 pr-1 py-2 w-[36px]" aria-label="Chọn" />
                <th className="px-3 py-2 font-label">Tên kho</th>
                <th className="px-3 py-2 font-label w-[130px]">Chủ đề</th>
                <th className="px-3 py-2 font-label w-[140px]">Trạng thái</th>
                <th className="px-3 py-2 font-label w-[32%]">Tồn kho</th>
                <th className="px-3 py-2 font-label text-right w-[100px] whitespace-nowrap">Sẵn sàng</th>
                <th className="px-4 py-2 font-label w-[110px] whitespace-nowrap">Ngày tạo</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
              {(loading || failed.length > 0 || rows.length === 0) && (
                <tr>
                  <td colSpan={7} className="px-4 py-12 text-center type-ui text-[#9A9CA3]">
                    {loading ? (
                      <span role="status" className="inline-flex items-center gap-2"><Loader2 className="w-4 h-4 animate-spin" /> Đang tải kho câu...</span>
                    ) : failed.length > 0 ? (
                      <>
                        Không tải được {failed.join(" và ")}. {apiMessage(wavesQuery.error || poolsQuery.error, "")}{" "}
                        <button type="button" onClick={reload} className="underline cursor-pointer" style={{ color: ADMIN_ACCENT }}>Thử lại</button>
                      </>
                    ) : (
                      "Chưa có kho câu nào."
                    )}
                  </td>
                </tr>
              )}
              {!loading && pageBatches.map((b) => {
                const recording = isRecording(b);
                // Đợt đang ghi âm hoặc đã hết câu sẵn sàng thì không có gì để gộp
                // Gộp chỉ trong cùng chủ đề: đã chọn đợt rồi thì đợt khác chủ đề bị khoá (trừ đợt đang chọn để còn bỏ chọn được)
                const otherDomain = selectedDomain && b.domain !== selectedDomain && !selected.has(b.batchId);
                const free = b.kind === "free";
                const lockReason = free
                  ? b.counts.available === 0
                    ? "Chưa có câu sẵn sàng để tạo đợt"
                    : otherDomain
                      ? `Khác chủ đề (${topicName(selectedDomain, topics)}), không gộp chung được`
                      : ""
                  : recording
                  ? "Đang ghi âm, không gộp được"
                  : b.mergedInto
                  ? "Đợt này đã gộp"
                  : b.counts.available === 0
                    ? "Hết câu sẵn sàng"
                    : otherDomain
                      ? `Khác chủ đề (${topicName(selectedDomain, topics)}), không gộp chung được`
                      : "";
                const status = waveStatus(b);
                const openable = !free;
                return (
                  <tr
                    key={b.batchId}
                    onClick={openable ? () => navigate(`/task-manager/sentence-warehouse/${b.waveId}`) : undefined}
                    title={openable ? "Xem các câu của đợt" : undefined}
                    className={`group transition-colors ${openable ? "cursor-pointer" : ""} ${selected.has(b.batchId) ? "bg-[#15803D]/[0.04]" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"}`}
                  >
                    <td className="pl-4 pr-1 py-1.5" onClick={(e) => e.stopPropagation()}>
                      <input
                        type="checkbox"
                        checked={selected.has(b.batchId)}
                        disabled={!!lockReason}
                        onChange={() => toggle(b.batchId)}
                        title={lockReason || (free ? "Chọn để tạo đợt từ kho tự do" : "Chọn để gộp")}
                        aria-label={`Chọn ${b.batchName}`}
                        className="w-4 h-4 accent-[#15803D] cursor-pointer disabled:cursor-not-allowed disabled:opacity-40"
                      />
                    </td>
                    <td className="px-3 py-1.5 min-w-0">
                      <p className="font-bold text-[#16171C] dark:text-gray-100 truncate flex items-center gap-1">
                        <span className="truncate group-hover:underline">{b.batchName}</span>
                        {free && (
                          <span className="shrink-0 px-1.5 py-px rounded type-caption font-label bg-[#E8F5EE] text-[#1F5C3F] dark:bg-[#173326] dark:text-[#7FD3A6]">
                            Kho tự do
                          </span>
                        )}
                        {openable && <ChevronRight className="w-3.5 h-3.5 shrink-0 text-[#9A9CA3] opacity-0 group-hover:opacity-100 transition-opacity" />}
                      </p>
                      {b.mergedInto && <p className="type-caption text-[#9A9CA3] truncate">Câu sẵn sàng đã gộp vào "{b.mergedInto}"</p>}
                    </td>
                    <td className="px-3 py-1.5">
                      <DomainChip domain={b.domain} topics={topics} />
                    </td>
                    <td className="px-3 py-1.5">
                      {free ? (
                        // Kho tự do không ghi âm trực tiếp: luôn "Sẵn sàng" (cùng kiểu chip với đợt sẵn sàng)
                        <span className="inline-flex px-2 py-0.5 rounded-full type-caption font-label whitespace-nowrap bg-[#E8F5EE] text-[#1F5C3F] dark:bg-[#173326] dark:text-[#7FD3A6]">
                          Sẵn sàng
                        </span>
                      ) : (
                        <span className="inline-flex px-2 py-0.5 rounded-full type-caption font-label whitespace-nowrap" style={{ background: status.bg, color: status.color }}>
                          {status.label}
                        </span>
                      )}
                    </td>
                    {free ? (
                      <td className="px-3 py-1.5">
                        <FreeStockBar available={b.counts.available} pending={b.pending} />
                        <p className="mt-1 type-caption text-[#9A9CA3] tabular-nums">
                          Sẵn sàng {fmt(b.counts.available)} · Chờ duyệt {fmt(b.pending)}
                        </p>
                      </td>
                    ) : (
                    <td className="px-3 py-1.5">
                      <StockBar counts={b.counts} />
                      <p className="mt-1 type-caption text-[#9A9CA3] tabular-nums">
                        Đã ghi {fmt(b.counts.recorded)} · Trong task {fmt(b.counts.inTask)}
                        {b.counts.locked > 0 && (
                          <span className="inline-flex items-center gap-0.5 ml-1 text-[#8B5E0F]">
                            · <Lock className="w-3 h-3" /> {fmt(b.counts.locked)} bị khoá
                          </span>
                        )}
                      </p>
                    </td>
                    )}
                    <td className="px-3 py-1.5 text-right font-bold tabular-nums text-[#16171C] dark:text-gray-100">{fmt(b.counts.available)}</td>
                    <td className="px-4 py-1.5 whitespace-nowrap text-[#6E7078] dark:text-gray-400 tabular-nums">{b.createdAt ? formatDate(b.createdAt) : "—"}</td>
                  </tr>
                );
              })}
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

      {modal === "import" && <ImportBatchModal topics={topics} pending={importMutation.isPending} onClose={() => setModal(null)} onImport={importMutation.mutate} />}
      {modal === "history" && <ImportHistoryModal onClose={() => setModal(null)} />}
      {!modal && showResult && <ImportHistoryModal key={importJobId} initialJobId={importJobId} onClose={() => setImportJobId(null)} />}
      {modal === "merge" && <MergeModal batches={selectedBatches} topics={topics} pending={mergeMutation.isPending} onClose={() => setModal(null)} onMerge={(name, qty) => mergeMutation.mutate({ name, qty })} />}
    </div>
  );
}