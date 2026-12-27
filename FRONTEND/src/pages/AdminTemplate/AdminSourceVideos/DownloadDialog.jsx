import ExportJobs from "../../../components/ExportJobs";
import { useMemo, useState } from "react";
import { toast } from "sonner";
import { Download, Loader2 } from "lucide-react";
import { ADMIN_ACCENT } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { downloadResponse, formatDuration } from "./sourceVideoHelpers";

// Hộp thoại "Tải dữ liệu": tải toàn bộ corpus (1 file) hoặc chọn từng video đã duyệt (mỗi video 1 file ZIP).
// Chỉ video đã duyệt mới tải được nên danh sách chọn chỉ gồm các video đó.
export default function DownloadDialog({ open, onOpenChange, approvedVideos }) {
  const [revision, setRevision] = useState(0);
  const [mode, setMode] = useState("all");
  const [selected, setSelected] = useState(() => new Set());
  const [progress, setProgress] = useState(null);
  const exporting = progress !== null;

  const totalSegments = (list) => list.reduce((sum, v) => sum + Number(v.segmentCount || 0), 0);
  const pickedVideos = useMemo(
    () => approvedVideos.filter((v) => selected.has(v.sourceVideoId)),
    [approvedVideos, selected]
  );
  const allPicked = approvedVideos.length > 0 && pickedVideos.length === approvedVideos.length;
  const somePicked = pickedVideos.length > 0 && !allPicked;

  const summary =
    mode === "all"
      ? `${approvedVideos.length} video · ${totalSegments(approvedVideos)} câu`
      : `${pickedVideos.length} video · ${totalSegments(pickedVideos)} câu`;

  const close = (next) => {
    if (exporting) return; // đang tải thì không cho đóng giữa chừng
    if (!next) {
      setMode("all");
      setSelected(new Set());
    }
    onOpenChange(next);
  };

  const toggle = (id) =>
    setSelected((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  // Toàn bộ: GET /api/admin/source-corpus/export; từng video: GET /api/admin/source-videos/{id}/export
  const handleDownload = async () => {
    if (mode === "all") {
      setProgress({ done: 1, total: 1 });
      try {
        await adminService.queueExport("corpus");
        setRevision(n => n + 1);
        toast.success("Đã xếp hàng. Mở lại hộp thoại để tải khi hoàn tất.");
        setProgress(null);
      } catch {
        toast.error("Không tải được corpus. Có thể chưa có video nào được duyệt.");
        setProgress(null);
      }
      return;
    }

    let failed = 0;
    for (let i = 0; i < pickedVideos.length; i += 1) {
      setProgress({ done: i + 1, total: pickedVideos.length });
      const id = pickedVideos[i].sourceVideoId;
      try {
        const res = await adminService.exportSourceVideo(id);
        downloadResponse(res, `source-video-${id}.zip`);
      } catch {
        failed += 1;
      }
    }
    setProgress(null);
    if (failed === 0) {
      toast.success(`Đã tải ${pickedVideos.length} video về máy.`);
      onOpenChange(false);
      setMode("all");
      setSelected(new Set());
    } else {
      toast.error(`Không tải được ${failed}/${pickedVideos.length} video. Vui lòng thử lại.`);
    }
  };

  const canDownload = mode === "all" ? approvedVideos.length > 0 : pickedVideos.length > 0;
  const buttonLabel = exporting
    ? progress.total > 1
      ? `Đang tải ${progress.done}/${progress.total}...`
      : "Đang tải..."
    : mode === "all"
      ? "Tải corpus"
      : pickedVideos.length > 0
        ? `Tải ${pickedVideos.length} video`
        : "Chọn video để tải";

  const optionClass = (active) =>
    `flex items-center gap-2.5 px-3 py-2.5 rounded-xl border cursor-pointer transition-colors has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-[#15803D]/30 ${
      active ? "border-[#15803D] bg-[#15803D]/5" : "border-[#E5E2D8] dark:border-gray-700 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
    }`;

  return (
    <Dialog open={open} onOpenChange={close}>
      <DialogContent className="sm:max-w-lg max-h-[85vh] grid-rows-[auto_minmax(0,1fr)_auto] gap-0 overflow-hidden p-0 rounded-2xl bg-white dark:bg-[#1C1D22] ring-[#E5E2D8] dark:ring-gray-700 shadow-[0_20px_50px_rgba(16,17,20,0.18)]">
        <DialogHeader className="px-5 pt-5 pb-3 pr-12">
          <DialogTitle className="text-[#16171C] dark:text-gray-100">Tải dữ liệu video</DialogTitle>
          <DialogDescription>Chỉ video đã duyệt mới tải được.</DialogDescription>
          {open && <ExportJobs kind="corpus" revision={revision} />}
        </DialogHeader>

        <div className="min-h-0 overflow-y-auto px-5 pb-4 space-y-2">
          <label className={optionClass(mode === "all")}>
            <input
              type="radio"
              name="download-mode"
              checked={mode === "all"}
              onChange={() => setMode("all")}
              disabled={exporting}
              className="accent-[#15803D] w-4 h-4 outline-none"
            />
            <span className="type-ui font-label text-[#16171C] dark:text-gray-100">Toàn bộ corpus</span>
            <span className="ml-auto type-caption text-[#9A9CA3]">{approvedVideos.length} video · 1 file</span>
          </label>

          <label className={optionClass(mode === "pick")}>
            <input
              type="radio"
              name="download-mode"
              checked={mode === "pick"}
              onChange={() => setMode("pick")}
              disabled={exporting || approvedVideos.length === 0}
              className="accent-[#15803D] w-4 h-4 outline-none"
            />
            <span className="type-ui font-label text-[#16171C] dark:text-gray-100">Chọn từng video</span>
            <span className="ml-auto type-caption text-[#9A9CA3]">mỗi video 1 file</span>
          </label>

          {mode === "pick" && (
            <div className="rounded-xl border border-[#E5E2D8] dark:border-gray-700 overflow-hidden divide-y divide-[#F0EEE6] dark:divide-gray-800">
              <label className="flex items-center gap-2.5 px-3 py-2 cursor-pointer bg-[#F7F5EF] dark:bg-[#25272E]">
                <input
                  type="checkbox"
                  checked={allPicked}
                  ref={(el) => {
                    if (el) el.indeterminate = somePicked;
                  }}
                  onChange={(e) =>
                    setSelected(e.target.checked ? new Set(approvedVideos.map((v) => v.sourceVideoId)) : new Set())
                  }
                  disabled={exporting}
                  className="accent-[#15803D] w-4 h-4 outline-none"
                />
                <span className="type-meta font-label text-[#6E7078] dark:text-gray-300">Chọn tất cả</span>
              </label>
              {approvedVideos.map((v) => (
                <label key={v.sourceVideoId} className="flex items-center gap-2.5 px-3 py-2 cursor-pointer hover:bg-[#F7F5EF]/60 dark:hover:bg-[#25272E]/50">
                  <input
                    type="checkbox"
                    checked={selected.has(v.sourceVideoId)}
                    onChange={() => toggle(v.sourceVideoId)}
                    disabled={exporting}
                    className="accent-[#15803D] w-4 h-4 shrink-0 outline-none"
                  />
                  <span className="flex-1 min-w-0 truncate type-meta text-[#16171C] dark:text-gray-100" title={v.title}>
                    {v.title || "(chưa có tiêu đề)"}
                  </span>
                  <span className="shrink-0 type-caption tabular-nums text-[#9A9CA3]">
                    {formatDuration(v.durationSec)} · {v.segmentCount ?? 0} câu
                  </span>
                </label>
              ))}
            </div>
          )}

          {approvedVideos.length === 0 && (
            <p className="type-meta text-[#6E7078] dark:text-gray-400">Chưa có video nào được duyệt để tải.</p>
          )}
        </div>

        <div className="px-5 py-3 bg-white dark:bg-[#1C1D22] border-t border-[#E5E2D8] dark:border-gray-800 flex items-center justify-between gap-3">
          <span className="type-meta text-[#6E7078] dark:text-gray-400">{summary}</span>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={() => close(false)}
              disabled={exporting}
              className="h-9 px-3.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 type-button text-[#4A4C53] dark:text-gray-200 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E] cursor-pointer disabled:opacity-50"
            >
              Huỷ
            </button>
            <button
              type="button"
              onClick={handleDownload}
              disabled={!canDownload || exporting}
              style={{ backgroundColor: ADMIN_ACCENT }}
              className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
            >
              {exporting ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />}
              {buttonLabel}
            </button>
          </div>
        </div>
      </DialogContent>
    </Dialog>
  );
}
