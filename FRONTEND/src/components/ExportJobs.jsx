import { useEffect, useState } from "react";
import { toast } from "sonner";
import { adminService } from "../services/adminService";

const labels = { Queued: "Chờ xử lý", Processing: "Đang tạo", Completed: "Hoàn tất", Failed: "Thất bại" };
const names = { dataset: "Bộ dữ liệu", corpus: "Corpus", report: "Báo cáo bản ghi" };

export default function ExportJobs({ kind, revision = 0 }) {
  const [jobs, setJobs] = useState([]);
  const [failed, setFailed] = useState(false);
  const [busy, setBusy] = useState(null);
  const [reload, setReload] = useState(0);
  useEffect(() => {
    let stopped = false;
    let timer;
    async function refresh() {
      try {
        const rows = await adminService.exportJobs(kind);
        if (stopped) return;
        setFailed(false);
        setJobs(rows);
        if (rows.some(j => ["Queued", "Processing"].includes(j.status)))
          timer = setTimeout(refresh, 4000);
      } catch {
        if (!stopped) setFailed(true);
      }
    }
    refresh();
    return () => { stopped = true; clearTimeout(timer); };
  }, [kind, revision, reload]);

  async function download(id) {
    setBusy(id);
    try {
      const blob = await adminService.downloadJob(id);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = kind + "-" + id + (kind === "report" ? ".csv" : ".zip");
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch { toast.error("Không tải được tệp. Vui lòng thử lại."); }
    finally { setBusy(null); }
  }

  async function report() {
    setBusy("report");
    try {
      await adminService.queueExport("report");
      setReload(n => n + 1);
    } catch { toast.error("Không thể tạo báo cáo."); }
    finally { setBusy(null); }
  }

  return <div className="text-xs py-1 flex gap-3 items-start flex-wrap">
    {kind === "report" && <button type="button" className="underline" disabled={!!busy} onClick={report}>
      Tạo báo cáo số lượng bản ghi (CSV)
    </button>}
    {failed && <button type="button" onClick={() => setReload(n => n + 1)}>Lỗi tải tác vụ · Thử lại</button>}
    {!!jobs.length && <details className="max-h-32 overflow-auto">
      <summary className="cursor-pointer" aria-live="polite">
        {names[kind]} #{jobs[0].id} · {labels[jobs[0].status]} · Xem lịch sử
      </summary>
      {jobs.map(j => <div key={j.id} className="py-1 flex gap-2 flex-wrap">
        <span>#{j.id} · {new Date(j.created).toLocaleString("vi-VN")} · {labels[j.status]}</span>
        {j.status === "Processing" && <span>{j.processed}/{j.total} bước</span>}
        {j.error && <span role="alert">{j.error}</span>}
        {j.status === "Completed" && <button type="button" disabled={!!busy}
          className="underline font-semibold" onClick={() => download(j.id)}>Tải xuống</button>}
      </div>)}
    </details>}
  </div>;
}
