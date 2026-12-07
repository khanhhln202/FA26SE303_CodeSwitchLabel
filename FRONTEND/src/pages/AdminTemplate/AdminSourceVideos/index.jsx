import { useMemo, useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import {
  AlertTriangle,
  CheckCircle2,
  Clock,
  Download,
  ExternalLink,
  Eye,
  Loader2,
  RefreshCw,
  RotateCcw,
  XCircle,
} from "lucide-react";
import Pagination from "../../../components/Pagination/Pagination";
import {
  ADMIN_ACCENT,
  DANGER,
  CHIP_DANGER_BG,
  CHIP_DANGER_BORDER,
  CHIP_DANGER_TEXT,
  CHIP_SUCCESS_BG,
  CHIP_SUCCESS_BORDER,
  CHIP_SUCCESS_TEXT,
  CHIP_WARNING_BG,
  CHIP_WARNING_BORDER,
  CHIP_WARNING_TEXT,
} from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import {
  GET_ADMIN_SOURCE_VIDEOS_API,
  RETRY_SOURCE_VIDEO_API,
  SUBMIT_SOURCE_VIDEO_API,
} from "../../../utils/queryKey";

// Thứ tự trạng thái theo luồng xử lý của backend (SourceVideoStatus)
const STATUSES = [
  { key: "Queued", aliases: ["queued", "pending", "0"], label: "Chờ xử lý", icon: Clock, bg: CHIP_WARNING_BG, border: CHIP_WARNING_BORDER, color: CHIP_WARNING_TEXT },
  { key: "Processing", aliases: ["processing", "downloading", "transcribing", "1"], label: "Đang xử lý", icon: Loader2, spin: true, bg: `${ADMIN_ACCENT}14`, border: `${ADMIN_ACCENT}40`, color: ADMIN_ACCENT },
  { key: "ReadyForTranscriptReview", aliases: ["readyfortranscriptreview", "readyforlabelreview", "readyforreview", "pendingreview", "2"], label: "Chờ duyệt", icon: Clock, bg: CHIP_WARNING_BG, border: CHIP_WARNING_BORDER, color: CHIP_WARNING_TEXT },
  { key: "InReview", aliases: ["inreview", "intranscriptreview", "inlabelreview", "reviewing", "3"], label: "Đang duyệt", icon: Clock, bg: `${ADMIN_ACCENT}14`, border: `${ADMIN_ACCENT}40`, color: ADMIN_ACCENT },
  { key: "Approved", aliases: ["approved", "completed", "4"], label: "Đã duyệt", icon: CheckCircle2, bg: CHIP_SUCCESS_BG, border: CHIP_SUCCESS_BORDER, color: CHIP_SUCCESS_TEXT },
  { key: "Failed", aliases: ["failed", "error", "5"], label: "Thất bại", icon: XCircle, bg: CHIP_DANGER_BG, border: CHIP_DANGER_BORDER, color: CHIP_DANGER_TEXT },
];

// Backend trả tên enum ("Failed"); phòng trường hợp trả số thì đổi theo thứ tự enum
const statusInfo = (status) => {
  if (typeof status === "number") return STATUSES[status] || STATUSES[0];
  const raw = String(status ?? "").trim().toLowerCase();
  if (["transcriptinreview", "labelinreview", "combinedinreview"].includes(raw)) return STATUSES[3];
  return STATUSES.find((s) => s.key.toLowerCase() === raw || s.aliases?.includes(raw)) || STATUSES[0];
};

const IN_PROGRESS = ["Queued", "Processing"];
const POLL_MS = 10000;

const formatDuration = (sec) => {
  if (sec == null) return "–";
  const total = Math.round(Number(sec));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const pad = (n) => String(n).padStart(2, "0");
  return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`;
};

const formatTimestamp = (sec) => {
  if (sec == null || !Number.isFinite(Number(sec)) || Number(sec) < 0) return "–";
  const totalMs = Math.round(Number(sec) * 1000);
  const hours = Math.floor(totalMs / 3_600_000);
  const minutes = Math.floor((totalMs % 3_600_000) / 60_000);
  const seconds = Math.floor((totalMs % 60_000) / 1000);
  const milliseconds = totalMs % 1000;
  const pad = (n) => String(n).padStart(2, "0");
  return (
    (hours > 0 ? pad(hours) + ":" : "") +
    pad(minutes) + ":" +
    pad(seconds) + "." +
    String(milliseconds).padStart(3, "0")
  );
};

const languageLabel = (language) => {
  if (language === "vi") return "Tiếng Việt";
  if (language === "en") return "English";
  return language || "Chưa gán nhãn";
};

const formatDateTime = (iso) => {
  if (!iso) return "–";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "–";
  return d.toLocaleString("vi-VN", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });
};

const problemMessage = (err, fallback) => {
  const data = err?.response?.data;
  return data?.errors?.YoutubeUrl?.[0] || data?.detail || data?.title || data?.message || fallback;
};

const downloadResponse = (res, fallbackName) => {
  const blob = new Blob([res.data], { type: "application/zip" });
  const disposition = res.headers?.["content-disposition"] || "";
  const match = disposition.match(/filename\*?=(?:UTF-8'')?["']?([^;"']+)/i);
  const fileName = match ? decodeURIComponent(match[1]) : fallbackName;
  const href = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = href;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(href);
};

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";

function StatusChip({ status }) {
  const info = statusInfo(status);
  const Icon = info.icon;
  return (
    <span
      className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full border type-caption font-label whitespace-nowrap"
      style={{ backgroundColor: info.bg, borderColor: info.border, color: info.color }}
    >
      <Icon className={`w-3 h-3 ${info.spin ? "animate-spin" : ""}`} />
      {info.label}
    </span>
  );
}

function SourceVideoDetailsDialog({ video, open, onOpenChange }) {
  const detailQuery = useQuery({
    queryKey: ["admin-source-video-detail", video?.sourceVideoId],
    queryFn: () => adminService.getSourceVideo(video.sourceVideoId),
    enabled: open && Boolean(video?.sourceVideoId),
  });
  const details = detailQuery.data;
  const segments = details?.segments || [];

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-4xl max-h-[88vh] grid-rows-[auto_minmax(0,1fr)] gap-0 overflow-hidden p-0">
        <DialogHeader className="px-5 pt-5 pb-3 pr-12">
          <DialogTitle className="text-[#16171C] dark:text-gray-100">
            {details?.title || video?.title || "(chưa có tiêu đề)"}
          </DialogTitle>
          <DialogDescription>
            Chi tiết câu và dữ liệu của video hội thoại.
          </DialogDescription>
        </DialogHeader>

        <div className="min-h-0 overflow-y-auto px-5 pb-5 space-y-4">
          <a
            href={details?.youtubeUrl || video?.youtubeUrl}
            target="_blank"
            rel="noopener noreferrer"
            className="inline-flex items-center gap-1.5 type-meta text-[#15803D] hover:underline"
          >
            Mở video trên YouTube
            <ExternalLink className="w-3.5 h-3.5" />
          </a>

          {detailQuery.isPending ? (
            <div className="py-10 text-center text-[#6E7078] dark:text-gray-300" role="status">
              <Loader2 className="w-5 h-5 animate-spin mx-auto mb-2" style={{ color: ADMIN_ACCENT }} />
              <span className="type-meta">Đang tải dữ liệu video...</span>
            </div>
          ) : detailQuery.isError ? (
            <div className="rounded-xl border border-[#F2C7C7] bg-[#FDECEC] dark:bg-red-950/30 dark:border-red-900 p-4 text-center">
              <p className="type-meta" style={{ color: CHIP_DANGER_TEXT }}>
                Không tải được chi tiết video.
              </p>
              <button
                type="button"
                onClick={() => detailQuery.refetch()}
                disabled={detailQuery.isFetching}
                className="mt-2 px-3 py-1.5 rounded-lg border type-meta font-label inline-flex items-center gap-1.5 cursor-pointer disabled:opacity-50"
                style={{ borderColor: ADMIN_ACCENT + "40", color: ADMIN_ACCENT }}
              >
                {detailQuery.isFetching && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
                Thử tải lại
              </button>
            </div>
          ) : details ? (
            <>
              <div className="grid grid-cols-2 sm:grid-cols-4 gap-3">
                <div className="rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] p-3">
                  <p className="type-caption text-[#9A9CA3]">Trạng thái</p>
                  <div className="mt-1"><StatusChip status={details.status} /></div>
                </div>
                <div className="rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] p-3">
                  <p className="type-caption text-[#9A9CA3]">Thời lượng</p>
                  <p className="mt-1 type-meta font-label text-[#16171C] dark:text-gray-100">{formatDuration(details.durationSec)}</p>
                </div>
                <div className="rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] p-3">
                  <p className="type-caption text-[#9A9CA3]">Số câu</p>
                  <p className="mt-1 type-meta font-label text-[#16171C] dark:text-gray-100">{segments.length}</p>
                </div>
                <div className="rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] p-3">
                  <p className="type-caption text-[#9A9CA3]">Ngày gửi</p>
                  <p className="mt-1 type-meta text-[#16171C] dark:text-gray-100">{formatDateTime(details.createdAt)}</p>
                </div>
              </div>

              {details.errorMessage && (
                <div className="rounded-xl border border-[#F2C7C7] bg-[#FDECEC] dark:bg-red-950/30 dark:border-red-900 p-3">
                  <p className="type-caption font-label mb-1" style={{ color: CHIP_DANGER_TEXT }}>Lỗi xử lý</p>
                  <p className="type-meta break-words" style={{ color: CHIP_DANGER_TEXT }}>{details.errorMessage}</p>
                </div>
              )}

              {segments.length > 0 ? (
                <section>
                  <h3 className="type-label font-label text-[#16171C] dark:text-gray-100 mb-2">Danh sách câu</h3>
                  <ol className="rounded-xl border border-[#E5E2D8] dark:border-gray-700 divide-y divide-[#E5E2D8] dark:divide-gray-700">
                    {segments.map((segment) => (
                      <li key={segment.sourceSegmentId} className="px-3.5 py-3">
                        <div className="flex flex-wrap items-center gap-x-2 gap-y-1 mb-1.5">
                          <span className="type-meta font-label text-[#16171C] dark:text-gray-100">
                            Câu {segment.position}
                          </span>
                          <span className="type-caption tabular-nums text-[#6E7078] dark:text-gray-400">
                            {formatTimestamp(segment.startSec)} – {formatTimestamp(segment.endSec)}
                          </span>
                          <span className="px-2 py-0.5 rounded-full type-caption bg-[#15803D]/10 text-[#15803D]">
                            {languageLabel(segment.language)}
                          </span>
                        </div>
                        <p className="type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words">
                          {segment.text}
                        </p>
                        {segment.taggedText && (
                          <p className="mt-1.5 type-meta text-[#6E7078] dark:text-gray-400 whitespace-pre-wrap break-words">
                            Có nhãn: {segment.taggedText}
                          </p>
                        )}
                      </li>
                    ))}
                  </ol>
                </section>
              ) : details.transcript?.trim() ? (
                <section className="rounded-xl border border-[#E5E2D8] dark:border-gray-700 p-3.5">
                  <h3 className="type-label font-label text-[#16171C] dark:text-gray-100 mb-2">Transcript</h3>
                  <p className="type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words">
                    {details.transcript}
                  </p>
                  <p className="mt-2 type-caption text-[#9A9CA3]">Chưa có dữ liệu tách câu.</p>
                </section>
              ) : (
                <p className="rounded-xl border border-dashed border-[#E5E2D8] dark:border-gray-700 px-4 py-8 text-center type-meta text-[#6E7078] dark:text-gray-400">
                  Chưa có dữ liệu câu cho video này.
                </p>
              )}
            </>
          ) : null}
        </div>
      </DialogContent>
    </Dialog>
  );
}

export default function AdminSourceVideos() {
  const queryClient = useQueryClient();
  const [statusFilter, setStatusFilter] = useState("");
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [urlInput, setUrlInput] = useState("");
  const [expandedErrors, setExpandedErrors] = useState(() => new Set());
  const [isExporting, setIsExporting] = useState(false);
  const [exportingVideoId, setExportingVideoId] = useState(null);
  const [selectedVideo, setSelectedVideo] = useState(null);

  const listQuery = useQuery({
    queryKey: [GET_ADMIN_SOURCE_VIDEOS_API],
    queryFn: () => adminService.getAdminSourceVideos({ page: 1, pageSize: 200 }),
    placeholderData: keepPreviousData,
    // Còn video đang chờ / đang xử lý thì tự làm mới để trạng thái tự chuyển
    refetchInterval: (query) => {
      const items = query.state.data?.items || [];
      return items.some((v) => IN_PROGRESS.includes(statusInfo(v.status).key)) ? POLL_MS : false;
    },
  });
  const allItems = listQuery.data?.items || [];

  const filteredItems = useMemo(() => {
    if (!statusFilter) return allItems;
    return allItems.filter((v) => statusInfo(v.status).key === statusFilter);
  }, [allItems, statusFilter]);

  const totalPages = Math.max(1, Math.ceil(filteredItems.length / pageSize));
  const currentPage = Math.min(page, totalPages);
  const items = useMemo(() => {
    const start = (currentPage - 1) * pageSize;
    return filteredItems.slice(start, start + pageSize);
  }, [filteredItems, currentPage, pageSize]);

  const emptyRowsCount = useMemo(() => {
    return Math.max(0, Math.min(pageSize, 10) - items.length);
  }, [items.length, pageSize]);

  // Trang hiện tại vượt quá số trang (vd. sau khi lọc) thì lùi về trang cuối
  if (listQuery.data && page > totalPages) setPage(totalPages);

  const refreshAll = () => {
    queryClient.invalidateQueries({ queryKey: [GET_ADMIN_SOURCE_VIDEOS_API] });
  };

  const submitMutation = useMutation({
    mutationKey: [SUBMIT_SOURCE_VIDEO_API],
    mutationFn: (url) => adminService.submitSourceVideo(url),
    onSuccess: () => {
      toast.success("Đã thêm video vào hàng đợi xử lý.");
      setUrlInput("");
      refreshAll();
    },
    onError: (err) => {
      if (err?.response?.status === 409) toast.error("Video này đã được gửi lên hệ thống trước đó.");
      else toast.error(problemMessage(err, "Không gửi được video. Vui lòng kiểm tra lại link YouTube."));
    },
  });

  const retryMutation = useMutation({
    mutationKey: [RETRY_SOURCE_VIDEO_API],
    mutationFn: (id) => adminService.retrySourceVideo(id),
    onSuccess: () => {
      toast.success("Đã đưa video vào hàng đợi xử lý lại.");
      refreshAll();
    },
    onError: (err) => toast.error(problemMessage(err, "Không thử lại được video này.")),
  });

  const handleSubmit = (e) => {
    e.preventDefault();
    const url = urlInput.trim();
    if (!url) return;
    submitMutation.mutate(url);
  };

  const handleExport = async () => {
    try {
      setIsExporting(true);
      const res = await adminService.exportSourceCorpus();
      downloadResponse(res, `source-corpus-${Date.now()}.zip`);
      toast.success("Đã tải corpus về máy.");
    } catch {
      toast.error("Không tải được corpus. Có thể chưa có video nào được duyệt.");
    } finally {
      setIsExporting(false);
    }
  };

  const handleExportVideo = async (id) => {
    try {
      setExportingVideoId(id);
      const res = await adminService.exportSourceVideo(id);
      downloadResponse(res, `source-video-${id}.zip`);
      toast.success("Đã tải video về máy.");
    } catch (err) {
      toast.error(problemMessage(err, "Không tải được video. Vui lòng thử lại."));
    } finally {
      setExportingVideoId(null);
    }
  };

  const changeFilter = (key) => {
    setStatusFilter(key);
    setPage(1);
  };

  const toggleError = (id) =>
    setExpandedErrors((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  const isFullTenPage = pageSize === 10 && items.length === 10;

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-hidden">
      {/* Thêm video - gọn 1 hàng: nhãn, ô link, Gửi, Tải corpus; mô tả là chú thích nhỏ bên dưới */}
      <form onSubmit={handleSubmit} className={`${CARD} shrink-0 px-4 py-2.5`}>
        <div className="flex flex-wrap items-center gap-2">
          <label htmlFor="youtube-url" className="type-label font-label text-[#16171C] dark:text-gray-200 whitespace-nowrap mr-1">
            Thêm video
          </label>
          <input
            id="youtube-url"
            type="url"
            required
            value={urlInput}
            onChange={(e) => setUrlInput(e.target.value)}
            placeholder="https://www.youtube.com/watch?v=..."
            className="flex-1 min-w-[220px] h-9 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]"
          />
          <button
            type="submit"
            disabled={submitMutation.isPending || !urlInput.trim()}
            style={{ backgroundColor: ADMIN_ACCENT }}
            className="h-9 px-4 text-white rounded-xl type-button inline-flex items-center justify-center gap-1.5 hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50 shrink-0"
          >
            {submitMutation.isPending && <Loader2 className="w-4 h-4 animate-spin" />}
            {submitMutation.isPending ? "Đang gửi..." : "Gửi"}
          </button>
          <span className="hidden sm:block w-px h-6 bg-[#E5E2D8] dark:bg-gray-700 mx-1" aria-hidden="true" />
          {/* Nút phụ (viền) để không tranh với nút Gửi */}
          <button
            type="button"
            onClick={handleExport}
            disabled={isExporting}
            className="h-9 px-3.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#4A4C53] dark:text-gray-200 inline-flex items-center gap-1.5 hover:border-[#15803D] hover:text-[#15803D] transition-colors cursor-pointer disabled:opacity-50 shrink-0"
          >
            {isExporting ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />}
            <span>{isExporting ? "Đang tải..." : "Tải corpus"}</span>
          </button>
        </div>
        <p className="mt-1 type-caption text-[#9A9CA3]">
          Hệ thống tự tải và phiên âm video, thường mất vài phút. Video đã duyệt được gom vào corpus.
        </p>
      </form>

      {/* Danh sách video */}
      <div className={`${CARD} flex-1 min-h-[280px] flex flex-col justify-between overflow-hidden`}>
        <div className="shrink-0 px-4 py-2.5 flex flex-wrap items-center justify-between gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
          <div className="flex items-center gap-2">
            <span className="type-label font-label text-[#16171C] dark:text-gray-200">
              Danh sách video{listQuery.data ? ` (${filteredItems.length})` : ""}
            </span>
            <select
              value={statusFilter}
              onChange={(e) => changeFilter(e.target.value)}
              className="px-3 py-1.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-meta font-label text-[#16171C] dark:text-white outline-none cursor-pointer"
            >
              <option value="">Tất cả trạng thái</option>
              {STATUSES.map((s) => (
                <option key={s.key} value={s.key}>
                  {s.label}
                </option>
              ))}
            </select>
          </div>
          <button
            type="button"
            onClick={refreshAll}
            className="px-3 py-1.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 type-meta font-label text-[#6E7078] dark:text-gray-300 inline-flex items-center gap-1.5 transition-colors cursor-pointer"
          >
            <RefreshCw className={`w-3.5 h-3.5 ${listQuery.isFetching ? "animate-spin" : ""}`} />
            Làm mới
          </button>
        </div>

        <div className={`flex-1 min-h-0 ${pageSize === 10 && expandedErrors.size === 0 ? "overflow-x-auto overflow-y-hidden" : "overflow-auto"}`}>
          <table className={`w-full min-w-[780px] text-left border-collapse type-ui ${isFullTenPage ? "h-full" : ""}`}>
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 h-8 sticky top-0 z-10">
                <th className="px-3 font-label text-center w-[60px]">STT</th>
                <th className="px-3 font-label">Video</th>
                <th className="px-3 font-label text-center w-[90px] whitespace-nowrap">Thời lượng</th>
                <th className="px-3 font-label text-center w-[70px] whitespace-nowrap">Số câu</th>
                <th className="px-3 font-label w-[170px]">Trạng thái</th>
                <th className="px-3 font-label w-[150px] whitespace-nowrap">Ngày gửi</th>
                <th className="px-3 font-label text-center w-[190px]">Thao tác</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
              {listQuery.isPending ? (
                <tr>
                  <td colSpan={7} className="py-12 text-center text-[#9A9CA3]">
                    <Loader2 className="w-6 h-6 animate-spin mx-auto mb-1.5" style={{ color: ADMIN_ACCENT }} />
                    <span className="type-meta">Đang tải danh sách video...</span>
                  </td>
                </tr>
              ) : listQuery.isError ? (
                <tr>
                  <td colSpan={7} className="py-12 text-center type-ui" style={{ color: DANGER }}>
                    Không tải được danh sách video.{" "}
                    <button type="button" onClick={() => listQuery.refetch()} className="underline cursor-pointer">
                      Thử lại
                    </button>
                  </td>
                </tr>
              ) : items.length === 0 ? (
                <tr>
                  <td colSpan={7} className="py-12 text-center text-[#9A9CA3] dark:text-gray-500 type-ui">
                    {statusFilter ? "Không có video nào ở trạng thái này." : "Chưa có video nào. Hãy thêm link YouTube ở trên."}
                  </td>
                </tr>
              ) : (
                <>
                  {items.map((v, index) => {
                    const id = v.sourceVideoId;
                    const stt = (currentPage - 1) * pageSize + index + 1;
                    const info = statusInfo(v.status);
                    const failed = info.key === "Failed";
                    const expanded = expandedErrors.has(id);
                    return (
                      <tr key={id} className={`hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50 transition-colors duration-150 ${isFullTenPage ? "" : "h-12"}`}>
                        <td className="px-3 text-center font-bold text-[#16171C] dark:text-gray-100 tabular-nums align-middle whitespace-nowrap">{stt}</td>
                        <td className="px-3 min-w-0 max-w-[360px] align-middle">
                          {/* Link YouTube thu vào icon cạnh tiêu đề (rê chuột thấy URL) để mỗi dòng gọn, đủ 10 video/trang */}
                          <div className="flex items-center gap-1.5 min-w-0">
                            <p className={`font-bold truncate ${v.title ? "text-[#16171C] dark:text-gray-100" : "text-[#9A9CA3] italic font-normal"}`}>
                              {v.title || "(chưa có tiêu đề)"}
                            </p>
                            <a
                              href={v.youtubeUrl}
                              target="_blank"
                              rel="noopener noreferrer"
                              title={v.youtubeUrl}
                              aria-label={`Mở video trên YouTube: ${v.youtubeUrl}`}
                              className="shrink-0 p-0.5 rounded text-[#9A9CA3] hover:text-[#15803D] transition-colors"
                            >
                              <ExternalLink className="w-3.5 h-3.5" />
                            </a>
                            {/* Lỗi thu thành nút nhỏ cạnh tiêu đề, bấm mới xổ nội dung -> mỗi dòng 1 hàng chữ, đủ 10 video/trang */}
                            {v.errorMessage && (
                              <button
                                type="button"
                                onClick={() => toggleError(id)}
                                aria-expanded={expanded}
                                title={expanded ? "Ẩn lỗi" : v.errorMessage}
                                className="shrink-0 inline-flex items-center gap-1 px-1.5 py-0.5 rounded-md type-caption font-label hover:bg-[#FDECEC] cursor-pointer transition-colors"
                                style={{ color: CHIP_DANGER_TEXT }}
                              >
                                <AlertTriangle className="w-3.5 h-3.5" />
                                {expanded ? "Ẩn lỗi" : "Xem lỗi"}
                              </button>
                            )}
                          </div>
                          {v.errorMessage && expanded && (
                            <p className="mt-1 type-caption break-words" style={{ color: CHIP_DANGER_TEXT }}>
                              {v.errorMessage}
                            </p>
                          )}
                        </td>
                        <td className="px-3 text-center tabular-nums text-[#16171C] dark:text-gray-200 align-middle">
                          {formatDuration(v.durationSec)}
                        </td>
                        <td className="px-3 text-center tabular-nums text-[#16171C] dark:text-gray-200 align-middle">
                          {v.segmentCount ?? 0}
                        </td>
                        <td className="px-3 align-middle">
                          {/* Số lần thử nằm cùng hàng với chip; ngày duyệt hiện khi rê chuột -> dòng không cao thêm */}
                          <div
                            className="flex items-center gap-1.5 whitespace-nowrap"
                            title={info.key === "Approved" && v.approvedAt ? `Duyệt lúc ${formatDateTime(v.approvedAt)}` : undefined}
                          >
                            <StatusChip status={v.status} />
                            {failed && v.attempts > 0 && <span className="type-caption text-[#9A9CA3]">thử {v.attempts} lần</span>}
                          </div>
                        </td>
                        <td className="px-3 whitespace-nowrap text-[#6E7078] dark:text-gray-400 tabular-nums align-middle">
                          {formatDateTime(v.createdAt)}
                        </td>
                        <td className="px-3 text-center align-middle">
                          <div className="flex items-center justify-center gap-1.5 whitespace-nowrap">
                            <button
                              type="button"
                              onClick={() => setSelectedVideo(v)}
                              className="px-2.5 py-1 rounded-lg border border-[#E5E2D8] dark:border-gray-700 type-meta font-label inline-flex items-center gap-1 transition-colors cursor-pointer hover:bg-[#15803D]/5"
                              style={{ color: ADMIN_ACCENT }}
                            >
                              <Eye className="w-3.5 h-3.5" />
                              Chi tiết
                            </button>
                          {failed && (
                            <button
                              type="button"
                              onClick={() => retryMutation.mutate(id)}
                              disabled={retryMutation.isPending}
                              className="px-2.5 py-1 rounded-lg border type-meta font-label inline-flex items-center gap-1 transition-colors cursor-pointer disabled:opacity-50 hover:bg-[#15803D]/5"
                              style={{ borderColor: `${ADMIN_ACCENT}40`, color: ADMIN_ACCENT }}
                            >
                              {retryMutation.isPending && retryMutation.variables === id ? (
                                <Loader2 className="w-3.5 h-3.5 animate-spin" />
                              ) : (
                                <RotateCcw className="w-3.5 h-3.5" />
                              )}
                              Thử lại
                            </button>
                          )}
                          {info.key === "Approved" && (
                            <button
                              type="button"
                              onClick={() => handleExportVideo(id)}
                              disabled={isExporting || exportingVideoId !== null}
                              aria-label={`Tải ZIP video ${v.title || id}`}
                              className="px-2.5 py-1 rounded-lg border border-[#E5E2D8] dark:border-gray-700 type-meta font-label inline-flex items-center gap-1 transition-colors cursor-pointer disabled:opacity-50 hover:bg-[#15803D]/5"
                              style={{ color: ADMIN_ACCENT }}
                            >
                              {exportingVideoId === id ? (
                                <Loader2 className="w-3.5 h-3.5 animate-spin" />
                              ) : (
                                <Download className="w-3.5 h-3.5" />
                              )}
                              {exportingVideoId === id ? "Đang tải..." : "Tải ZIP"}
                            </button>
                          )}
                          </div>
                        </td>
                      </tr>
                    );
                  })}

                  {Array.from({ length: emptyRowsCount }).map((_, idx) => (
                    <tr key={`empty-${idx}`} className="border-b border-transparent h-12">
                      <td colSpan={7}> </td>
                    </tr>
                  ))}
                </>
              )}
            </tbody>
          </table>
        </div>

        <div className="px-4 py-1 border-t border-[#E5E2D8] dark:border-gray-800 shrink-0 bg-white dark:bg-[#1C1D22]">
          <Pagination
            currentPage={currentPage}
            totalPages={totalPages}
            onPageChange={setPage}
            pageSize={pageSize}
            onPageSizeChange={(size) => {
              setPageSize(size);
              setPage(1);
            }}
            accent={ADMIN_ACCENT}
            variant="soft"
          />
        </div>
      </div>
      <SourceVideoDetailsDialog
        video={selectedVideo}
        open={selectedVideo !== null}
        onOpenChange={(open) => {
          if (!open) setSelectedVideo(null);
        }}
      />
    </div>
  );
}
