import { useEffect, useMemo, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { ArrowLeft, ChevronRight, Loader2, X } from "lucide-react";
import { DANGER } from "../../constants/theme";
import { apiMessage, warehouseService } from "../../services/warehouseService";

/**
 * Lịch sử nhập câu và kết quả từng lần nhập, dùng chung cho Kho câu của Admin và Task Manager.
 * API chỉ trả các lần nhập của chính người đang đăng nhập, tối đa 20 lần gần nhất.
 */

const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
const formatTime = (iso) =>
  iso ? new Date(iso).toLocaleString("vi-VN", { hour: "2-digit", minute: "2-digit", day: "2-digit", month: "2-digit", year: "numeric" }) : "—";
const isRunning = (job) => ["Queued", "Processing"].includes(job?.status);

const STATUS = {
  Queued: { label: "Đang chờ", cls: "bg-[#F0EEE6] text-[#6E7078] dark:bg-gray-800 dark:text-gray-300" },
  Processing: { label: "Đang nhập", cls: "bg-[#E6EEFB] text-[#0B3A80] dark:bg-[#1B2A44] dark:text-[#9DBDF2]" },
  Completed: { label: "Đã xong", cls: "bg-[#E8F5EE] text-[#1F5C3F] dark:bg-[#16301F] dark:text-[#8FD3AE]" },
  Failed: { label: "Bị lỗi", cls: "bg-[#FDECEC] text-[#A32626] dark:bg-[#3A1B1B] dark:text-[#F2A3A3]" },
};

function StatusChip({ status }) {
  const meta = STATUS[status] || { label: status, cls: STATUS.Queued.cls };
  return <span className={`inline-flex px-2 py-0.5 rounded-md type-caption font-label whitespace-nowrap ${meta.cls}`}>{meta.label}</span>;
}

// Nhiều câu thường bị bỏ qua vì cùng 1 lý do: gom lại, lý do gặp nhiều nhất lên trước
const groupByReason = (skipped) => {
  const groups = new Map();
  for (const { id, code, reason } of skipped) {
    const text = reason || code || "Không rõ lý do.";
    const group = groups.get(text) || { reason: text, count: 0, ids: [] };
    group.count += 1;
    if (id) group.ids.push(id);
    groups.set(text, group);
  }
  return [...groups.values()].sort((a, b) => b.count - a.count);
};

const MAX_IDS = 10;
// Tệp .txt: backend đánh mã "pair-3" cho cặp câu thứ 3. Tệp .json: mã câu có sẵn trong tệp.
const describeIds = (ids) => {
  const isPair = ids.every((id) => /^pair-\d+$/.test(id));
  const shown = ids.slice(0, MAX_IDS).map((id) => (isPair ? id.slice(5) : id)).join(", ");
  const rest = ids.length > MAX_IDS ? ` và ${fmt(ids.length - MAX_IDS)} câu khác` : "";
  return `${isPair ? "Cặp câu thứ" : "Mã câu"} ${shown}${rest} trong tệp`;
};

function Message({ children, onRetry }) {
  return (
    <div className="py-10 text-center type-ui text-[#6E7078] dark:text-gray-400">
      {children}
      {onRetry && (
        <button type="button" onClick={onRetry} className="ml-2 underline font-label cursor-pointer">
          Thử lại
        </button>
      )}
    </div>
  );
}

const Loading = () => (
  <Message>
    <Loader2 className="inline w-4 h-4 mr-1.5 animate-spin" />
    Đang tải...
  </Message>
);

function JobList({ onOpen }) {
  // Cùng khoá cache với Header (Admin) để không gọi trùng
  const { data: jobs, isPending, error, refetch } = useQuery({
    queryKey: ["scriptImportJobs"],
    queryFn: warehouseService.getImportJobs,
    refetchInterval: ({ state }) => (state.data?.some(isRunning) ? 3000 : false),
  });

  if (isPending) return <Loading />;
  if (error && !jobs) return <Message onRetry={refetch}>{apiMessage(error, "Không tải được lịch sử nhập.")}</Message>;
  if (!jobs.length) return <Message>Bạn chưa nhập tệp nào.</Message>;

  return (
    <>
      <ul className="-mx-2">
        {jobs.map((job) => (
          <li key={job.jobId} className="border-b last:border-b-0 border-[#F0EEE6] dark:border-gray-800">
            <button
              type="button"
              onClick={() => onOpen(job.jobId)}
              className="w-full px-2 py-2.5 flex items-center gap-3 text-left rounded-lg hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer"
            >
              <span className="min-w-0 flex-1">
                <span className="block truncate type-ui font-label text-[#16171C] dark:text-gray-100">{job.batchName || job.fileName}</span>
                <span className="block truncate type-caption text-[#9A9CA3]">
                  {formatTime(job.createdAt)} · {job.fileName}
                </span>
              </span>
              <span className="shrink-0 text-right">
                <StatusChip status={job.status} />
                {job.status === "Completed" && (
                  <span className="block mt-0.5 type-caption text-[#9A9CA3] tabular-nums">
                    {fmt(job.imported)} câu{job.skipped > 0 && <span className="text-[#8B5E0F] dark:text-[#F0C46A]"> · bỏ qua {fmt(job.skipped)}</span>}
                  </span>
                )}
              </span>
              <ChevronRight className="w-4 h-4 shrink-0 text-[#9A9CA3]" />
            </button>
          </li>
        ))}
      </ul>
      <p className="mt-3 type-caption text-[#9A9CA3]">Chỉ gồm tối đa 20 lần nhập gần nhất của bạn.</p>
    </>
  );
}

function JobResult({ jobId }) {
  const { data, isPending, error, refetch } = useQuery({
    queryKey: ["scriptImportJob", jobId],
    queryFn: () => warehouseService.getImportJob(jobId),
    refetchInterval: ({ state }) => (isRunning(state.data?.job) ? 2000 : false),
  });
  const groups = useMemo(() => groupByReason(data?.result?.skipped || []), [data]);

  if (isPending) return <Loading />;
  if (error && !data) return <Message onRetry={refetch}>{apiMessage(error, "Không tải được kết quả nhập.")}</Message>;

  const { job } = data;
  const stats = [
    { label: "Đã nhập", value: job.imported, cls: "text-[#1F5C3F] dark:text-[#8FD3AE]" },
    { label: "Bỏ qua", value: job.skipped, cls: job.skipped > 0 ? "text-[#8B5E0F] dark:text-[#F0C46A]" : "text-[#16171C] dark:text-gray-100" },
    { label: "Tổng trong tệp", value: job.total, cls: "text-[#16171C] dark:text-gray-100" },
  ];

  return (
    <div className="space-y-4">
      <div className="flex items-start justify-between gap-3">
        <div className="min-w-0">
          <p className="type-ui font-label text-[#16171C] dark:text-gray-100 break-words">{job.batchName || job.fileName}</p>
          <p className="type-caption text-[#9A9CA3] break-words">
            {formatTime(job.createdAt)} · {job.fileName}
          </p>
        </div>
        <StatusChip status={job.status} />
      </div>

      {isRunning(job) && (
        <p role="status" className="type-ui text-[#6E7078] dark:text-gray-400 tabular-nums">
          <Loader2 className="inline w-4 h-4 mr-1.5 animate-spin" />
          Đang nhập câu{job.total > 0 ? ` ${fmt(job.processed)}/${fmt(job.total)}` : "..."}
        </p>
      )}

      {job.status === "Failed" && (
        <p role="alert" className="px-3.5 py-3 rounded-xl bg-[#FDECEC] dark:bg-[#3A1B1B] type-ui break-words" style={{ color: DANGER }}>
          {job.error || "Nhập tệp thất bại."}
        </p>
      )}

      {job.status === "Completed" && (
        <div className="grid grid-cols-3 gap-2">
          {stats.map((s) => (
            <div key={s.label} className="px-3 py-2.5 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E]">
              <p className="type-caption text-[#6E7078] dark:text-gray-400">{s.label}</p>
              <p className={`type-section tabular-nums ${s.cls}`}>{fmt(s.value)}</p>
            </div>
          ))}
        </div>
      )}

      {groups.length > 0 && (
        <div>
          <p className="type-meta font-label text-[#6E7078] dark:text-gray-400">Lý do bỏ qua</p>
          <ul className="mt-1">
            {groups.map((g) => (
              <li key={g.reason} className="py-2 flex items-start justify-between gap-4 border-b last:border-b-0 border-[#F0EEE6] dark:border-gray-800">
                <span className="min-w-0">
                  <span className="block type-ui text-[#16171C] dark:text-gray-100 break-words">{g.reason}</span>
                  {g.ids.length > 0 && (
                    <span className="block type-caption text-[#9A9CA3] break-words">{describeIds(g.ids)}</span>
                  )}
                </span>
                <span className="shrink-0 type-ui font-label tabular-nums text-[#16171C] dark:text-gray-100">{fmt(g.count)} câu</span>
              </li>
            ))}
          </ul>
        </div>
      )}

      {job.status === "Completed" && job.skipped === 0 && (
        <p className="type-ui text-[#6E7078] dark:text-gray-400">Mọi câu trong tệp đều được nhập.</p>
      )}
    </div>
  );
}

// initialJobId: mở thẳng kết quả của 1 lần nhập; bỏ trống thì mở danh sách
export default function ImportHistoryModal({ initialJobId = null, onClose }) {
  const [jobId, setJobId] = useState(initialJobId);
  const title = jobId == null ? "Lịch sử nhập" : "Kết quả nhập";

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
          <button type="button" onClick={onClose} aria-label="Đóng cửa sổ" className="p-1 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer">
            <X className="w-4 h-4" />
          </button>
        </div>
        <div className="px-5 py-4 overflow-y-auto">{jobId == null ? <JobList onOpen={setJobId} /> : <JobResult jobId={jobId} />}</div>
        <div className="px-5 py-3 flex items-center justify-between gap-2 border-t border-[#E5E2D8] dark:border-gray-800">
          {jobId != null ? (
            <button type="button" onClick={() => setJobId(null)} className="inline-flex items-center gap-1.5 type-button text-[#6E7078] dark:text-gray-300 hover:underline cursor-pointer">
              <ArrowLeft className="w-4 h-4" /> Xem lịch sử nhập
            </button>
          ) : (
            <span />
          )}
          <button
            type="button"
            onClick={onClose}
            className="h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer"
          >
            Đóng
          </button>
        </div>
      </div>
    </div>
  );
}
