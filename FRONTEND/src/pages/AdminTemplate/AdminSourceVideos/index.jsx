import { useMemo, useState } from "react";
import { useNavigate } from "react-router-dom";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { ChevronRight, Download, ExternalLink, Loader2, RefreshCw, RotateCcw } from "lucide-react";
import Pagination from "../../../components/Pagination/Pagination";
import { ADMIN_ACCENT, CHIP_DANGER_TEXT, DANGER } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import {
  GET_ADMIN_SOURCE_VIDEOS_API,
  RETRY_SOURCE_VIDEO_API,
  SUBMIT_SOURCE_VIDEO_API,
} from "../../../utils/queryKey";
import StatusChip from "./StatusChip";
import DownloadDialog from "./DownloadDialog";
import {
  CARD,
  STATUSES,
  formatDateTime,
  formatDuration,
  problemMessage,
  statusInfo,
} from "./sourceVideoHelpers";

const IN_PROGRESS = ["Queued", "Processing"];
const POLL_MS = 10000;

export default function AdminSourceVideos() {
  const queryClient = useQueryClient();
  const [statusFilter, setStatusFilter] = useState("");
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [urlInput, setUrlInput] = useState("");
  const [downloadOpen, setDownloadOpen] = useState(false);
  const navigate = useNavigate();
  const openDetail = (id) => navigate(`/admin/source-videos/${id}`);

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
  const allItems = useMemo(() => listQuery.data?.items || [], [listQuery.data]);

  // Số video theo từng trạng thái cho các tab lọc; danh sách video đã duyệt cho hộp thoại tải
  const statusCounts = useMemo(() => {
    const counts = {};
    allItems.forEach((v) => {
      const key = statusInfo(v.status).key;
      counts[key] = (counts[key] || 0) + 1;
    });
    return counts;
  }, [allItems]);
  const approvedVideos = useMemo(
    () => allItems.filter((v) => statusInfo(v.status).key === "Approved"),
    [allItems]
  );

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

  const changeFilter = (key) => {
    setStatusFilter(key);
    setPage(1);
  };

  const isFullTenPage = pageSize === 10 && items.length === 10;

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-hidden">
      {/* Thêm video - gọn 1 hàng: nhãn, ô link, Gửi, Tải dữ liệu; mô tả là chú thích nhỏ bên dưới */}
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
            onClick={() => setDownloadOpen(true)}
            className="h-9 px-3.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#4A4C53] dark:text-gray-200 inline-flex items-center gap-1.5 hover:border-[#15803D] hover:text-[#15803D] transition-colors cursor-pointer shrink-0"
          >
            <Download className="w-4 h-4" />
            <span>Tải dữ liệu</span>
          </button>
        </div>
        <p className="mt-1 type-caption text-[#9A9CA3]">
          Hệ thống tự tải và phiên âm video, thường mất vài phút. Video đã duyệt được gom vào corpus.
        </p>
      </form>

      {/* Danh sách video */}
      <div className={`${CARD} flex-1 min-h-[280px] flex flex-col justify-between overflow-hidden`}>
        <div className="shrink-0 px-4 py-2.5 flex flex-wrap items-center justify-between gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
          {/* Tab lọc trạng thái kèm số video; chỉ hiện trạng thái đang có video (hoặc đang chọn) */}
          <div role="tablist" aria-label="Lọc theo trạng thái" className="flex items-center gap-1 overflow-x-auto">
            {[{ key: "", label: "Tất cả" }, ...STATUSES]
              .filter((s) => s.key === "" || statusCounts[s.key] || statusFilter === s.key)
              .map((s) => {
                const active = statusFilter === s.key;
                const count = s.key === "" ? allItems.length : statusCounts[s.key] || 0;
                return (
                  <button
                    key={s.key || "all"}
                    type="button"
                    role="tab"
                    aria-selected={active}
                    onClick={() => changeFilter(s.key)}
                    className={`px-3 py-1.5 rounded-lg type-meta whitespace-nowrap inline-flex items-center gap-1.5 transition-colors cursor-pointer ${
                      active
                        ? "bg-[#15803D]/10 text-[#15803D] font-label"
                        : "text-[#6E7078] dark:text-gray-400 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                    }`}
                  >
                    {s.label}
                    {listQuery.data && <span className="tabular-nums text-[11px] opacity-70">{count}</span>}
                  </button>
                );
              })}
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

        <div className={`flex-1 min-h-0 ${pageSize === 10 ? "overflow-x-auto overflow-y-hidden" : "overflow-auto"}`}>
          <table className={`w-full min-w-[640px] text-left border-collapse type-ui ${isFullTenPage ? "h-full" : ""}`}>
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 h-8 sticky top-0 z-10">
                <th className="px-3 font-label text-center w-[60px]">STT</th>
                <th className="px-3 font-label">Video</th>
                <th className="px-3 font-label text-center w-[90px] whitespace-nowrap">Thời lượng</th>
                <th className="px-3 font-label text-center w-[70px] whitespace-nowrap">Số câu</th>
                <th className="px-3 font-label w-[170px]">Trạng thái</th>
                <th className="w-[44px]" aria-label="Mở chi tiết" />
              </tr>
            </thead>
            <tbody className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
              {listQuery.isPending ? (
                <tr>
                  <td colSpan={6} className="py-12 text-center text-[#9A9CA3]">
                    <Loader2 className="w-6 h-6 animate-spin mx-auto mb-1.5" style={{ color: ADMIN_ACCENT }} />
                    <span className="type-meta">Đang tải danh sách video...</span>
                  </td>
                </tr>
              ) : listQuery.isError ? (
                <tr>
                  <td colSpan={6} className="py-12 text-center type-ui" style={{ color: DANGER }}>
                    Không tải được danh sách video.{" "}
                    <button type="button" onClick={() => listQuery.refetch()} className="underline cursor-pointer">
                      Thử lại
                    </button>
                  </td>
                </tr>
              ) : items.length === 0 ? (
                <tr>
                  <td colSpan={6} className="py-12 text-center text-[#9A9CA3] dark:text-gray-500 type-ui">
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
                    return (
                      <tr
                        key={id}
                        // Bấm vào dòng để mở trang chi tiết (các câu đã cắt + video); bỏ qua khi bấm link / nút trong dòng
                        onClick={(e) => {
                          if (!e.target.closest("a, button")) openDetail(id);
                        }}
                        className={`group cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50 transition-colors duration-150 ${isFullTenPage ? "" : "h-12"}`}
                      >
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
                          </div>
                          {/* Video lỗi: lý do lỗi + Thử lại ngay dưới tiêu đề (rê chuột thấy lỗi đầy đủ) */}
                          {failed && (
                            <div className="mt-0.5 flex items-center gap-1.5 min-w-0 type-caption" style={{ color: CHIP_DANGER_TEXT }}>
                              <span className="truncate" title={v.errorMessage || undefined}>
                                {v.errorMessage || "Xử lý thất bại"}
                              </span>
                              <span aria-hidden="true">·</span>
                              <button
                                type="button"
                                onClick={() => retryMutation.mutate(id)}
                                disabled={retryMutation.isPending}
                                className="shrink-0 inline-flex items-center gap-1 font-label underline-offset-2 hover:underline cursor-pointer disabled:opacity-50"
                              >
                                {retryMutation.isPending && retryMutation.variables === id ? (
                                  <Loader2 className="w-3 h-3 animate-spin" />
                                ) : (
                                  <RotateCcw className="w-3 h-3" />
                                )}
                                Thử lại
                              </button>
                            </div>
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
                        <td className="pr-3 text-right align-middle">
                          <ChevronRight className="w-4 h-4 inline-block text-[#C9C6BC] group-hover:text-[#15803D] transition-colors" aria-hidden="true" />
                        </td>
                      </tr>
                    );
                  })}

                  {Array.from({ length: emptyRowsCount }).map((_, idx) => (
                    <tr key={`empty-${idx}`} className="border-b border-transparent h-12">
                      <td colSpan={6}> </td>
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
      <DownloadDialog open={downloadOpen} onOpenChange={setDownloadOpen} approvedVideos={approvedVideos} />
    </div>
  );
}
