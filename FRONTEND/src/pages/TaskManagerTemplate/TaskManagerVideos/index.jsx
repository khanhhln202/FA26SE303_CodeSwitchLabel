// Video hội thoại của Task Manager: video do mình hoặc Admin gửi. Nối API thật (bản mẫu: AdminSourceVideoDetailSample/VideoList).
import { useMemo, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { ChevronRight, ExternalLink, Loader2 } from "lucide-react";
import { ADMIN_ACCENT } from "../../../constants/theme";
import { WAREHOUSE_KEYS, apiMessage, warehouseService } from "../../../services/warehouseService";
import StatusChip from "../../AdminTemplate/AdminSourceVideos/StatusChip";
import { CARD, STATUSES, formatDuration, statusInfo } from "../../AdminTemplate/AdminSourceVideos/sourceVideoHelpers";

// Mã video trong link YouTube (watch?v=, youtu.be/, shorts/, live/); không phải link video thì trả null
const youtubeId = (value) => {
  try {
    const url = new URL(value);
    const host = url.hostname.replace(/^(www|m)\./, "");
    const id =
      host === "youtu.be"
        ? url.pathname.slice(1)
        : host === "youtube.com"
          ? url.searchParams.get("v") || url.pathname.match(/^\/(?:shorts|live)\/([^/]+)/)?.[1]
          : null;
    return /^[\w-]{11}$/.test(id || "") ? id : null;
  } catch {
    return null;
  }
};

// Video còn đang tải / phiên âm thì tự cập nhật danh sách
const isWorking = (v) => ["Queued", "Processing"].includes(statusInfo(v.status).key);

export default function TaskManagerVideos() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [statusFilter, setStatusFilter] = useState("");
  const [urlInput, setUrlInput] = useState("");
  const { data, isPending, isError, error, refetch } = useQuery({
    queryKey: WAREHOUSE_KEYS.videos,
    queryFn: warehouseService.getAllVideos,
    refetchInterval: ({ state }) => (state.data?.some(isWorking) ? 15000 : false),
  });
  const videos = useMemo(() => data || [], [data]);

  // Video chưa cắt câu thì chưa có gì để xem
  const openDetail = (v) => {
    if (v.segmentCount > 0) navigate(`/task-manager/videos/${v.sourceVideoId}`);
    else toast.info(statusInfo(v.status).key === "Failed" ? "Video xử lý thất bại, không có câu để xem." : "Video đang chờ xử lý, chưa có câu để xem.");
  };

  const submitMutation = useMutation({
    mutationFn: warehouseService.submitVideo,
    onSuccess: () => {
      setUrlInput("");
      setStatusFilter("");
      queryClient.invalidateQueries({ queryKey: WAREHOUSE_KEYS.videos });
      toast.success("Đã thêm video vào hàng đợi xử lý.");
    },
    onError: (err) =>
      toast.error(apiMessage(err, err?.response?.status === 409 ? "Video này đã được gửi lên hệ thống trước đó." : "Không gửi được video.")),
  });
  const handleSubmit = (e) => {
    e.preventDefault();
    if (submitMutation.isPending) return;
    const url = urlInput.trim();
    if (!youtubeId(url)) {
      toast.error("Link YouTube chưa đúng. Vui lòng kiểm tra lại.");
      return;
    }
    submitMutation.mutate(url);
  };

  const statusCounts = useMemo(() => {
    const counts = {};
    videos.forEach((v) => {
      const key = statusInfo(v.status).key;
      counts[key] = (counts[key] || 0) + 1;
    });
    return counts;
  }, [videos]);
  const items = statusFilter ? videos.filter((v) => statusInfo(v.status).key === statusFilter) : videos;

  return (
    <div className="w-full flex flex-col gap-2.5 text-left font-sans p-1">
      {/* Thêm video: cùng bố cục với trang Quản lý video hội thoại */}
      <form onSubmit={handleSubmit} noValidate className={`${CARD} px-4 py-2.5`}>
        <div className="flex flex-wrap items-center gap-2">
          <label htmlFor="manager-youtube-url" className="type-label font-label text-[#16171C] dark:text-gray-200 whitespace-nowrap mr-1">
            Thêm video
          </label>
          <input
            id="manager-youtube-url"
            type="url"
            value={urlInput}
            onChange={(e) => setUrlInput(e.target.value)}
            placeholder="https://www.youtube.com/watch?v=..."
            className="flex-1 min-w-[220px] h-9 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]"
          />
          <button
            type="submit"
            disabled={!urlInput.trim() || submitMutation.isPending}
            style={{ backgroundColor: ADMIN_ACCENT }}
            className="h-9 px-4 text-white rounded-xl type-button inline-flex items-center justify-center hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50 shrink-0"
          >
            {submitMutation.isPending ? "Đang gửi..." : "Gửi"}
          </button>
        </div>
        <p className="mt-1 flex flex-wrap items-center gap-2 type-caption text-[#9A9CA3]">
          Hệ thống tự tải và phiên âm video, thường mất vài phút. Video đã duyệt được gom vào corpus.
        </p>
      </form>

      <div className={`${CARD} overflow-hidden`}>
        <div className="px-4 py-2.5 flex flex-wrap items-center gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
          <div role="tablist" aria-label="Lọc theo trạng thái" className="flex items-center gap-1 overflow-x-auto">
            {[{ key: "", label: "Tất cả" }, ...STATUSES]
              .filter((s) => s.key === "" || statusCounts[s.key] || statusFilter === s.key)
              .map((s) => {
                const active = statusFilter === s.key;
                const count = s.key === "" ? videos.length : statusCounts[s.key] || 0;
                return (
                  <button
                    key={s.key || "all"}
                    type="button"
                    role="tab"
                    aria-selected={active}
                    onClick={() => setStatusFilter(s.key)}
                    className={`px-3 py-1.5 rounded-lg type-meta whitespace-nowrap inline-flex items-center gap-1.5 transition-colors cursor-pointer ${
                      active
                        ? "bg-[#15803D]/10 text-[#15803D] font-label"
                        : "text-[#6E7078] dark:text-gray-400 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                    }`}
                  >
                    {s.label}
                    <span className="tabular-nums text-[11px] opacity-70">{count}</span>
                  </button>
                );
              })}
          </div>
        </div>

        <div className="overflow-x-auto">
          <table className="w-full min-w-[640px] text-left border-collapse type-ui">
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 h-8">
                <th className="px-3 font-label text-center w-[60px]">STT</th>
                <th className="px-3 font-label">Video</th>
                <th className="px-3 font-label text-center w-[90px] whitespace-nowrap">Thời lượng</th>
                <th className="px-3 font-label text-center w-[70px] whitespace-nowrap">Số câu</th>
                <th className="px-3 font-label w-[170px]">Trạng thái</th>
                <th className="w-[44px]" aria-label="Mở chi tiết" />
              </tr>
            </thead>
            <tbody className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
              {items.length === 0 ? (
                <tr>
                  <td colSpan={6} className="py-12 text-center text-[#9A9CA3] type-ui">
                    {isPending ? (
                      <span role="status" className="inline-flex items-center gap-2">
                        <Loader2 className="w-4 h-4 animate-spin" /> Đang tải danh sách video...
                      </span>
                    ) : isError ? (
                      <>
                        {apiMessage(error, "Không tải được danh sách video.")}{" "}
                        <button type="button" onClick={() => refetch()} className="underline cursor-pointer" style={{ color: ADMIN_ACCENT }}>Thử lại</button>
                      </>
                    ) : videos.length === 0 ? (
                      "Chưa có video nào."
                    ) : (
                      "Không có video nào ở trạng thái này."
                    )}
                  </td>
                </tr>
              ) : (
                items.map((v, index) => (
                  <tr
                    key={v.sourceVideoId}
                    // Bấm dòng để mở chi tiết; bỏ qua khi bấm link YouTube
                    onClick={(e) => {
                      if (!e.target.closest("a")) openDetail(v);
                    }}
                    onKeyDown={(e) => e.key === "Enter" && openDetail(v)}
                    tabIndex={0}
                    className="group h-12 cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50 focus-visible:outline-none focus-visible:bg-[#F7F5EF] transition-colors duration-150"
                  >
                    <td className="px-3 text-center font-bold text-[#16171C] dark:text-gray-100 tabular-nums">{index + 1}</td>
                    <td className="px-3 min-w-0 max-w-[360px]">
                      <div className="flex items-center gap-1.5 min-w-0">
                        <p className={`truncate ${v.title ? "font-bold text-[#16171C] dark:text-gray-100" : "italic text-[#9A9CA3]"}`}>
                          {v.title || "(chưa có tiêu đề)"}
                        </p>
                        <a
                          href={v.youtubeUrl}
                          target="_blank"
                          rel="noopener noreferrer"
                          title={v.youtubeUrl}
                          aria-label={`Mở video trên YouTube: ${v.title || v.youtubeUrl}`}
                          className="shrink-0 p-0.5 rounded text-[#9A9CA3] hover:text-[#15803D] transition-colors"
                        >
                          <ExternalLink className="w-3.5 h-3.5" />
                        </a>
                      </div>
                    </td>
                    <td className="px-3 text-center tabular-nums text-[#16171C] dark:text-gray-200">{formatDuration(v.durationSec)}</td>
                    <td className="px-3 text-center tabular-nums text-[#16171C] dark:text-gray-200">{v.segmentCount}</td>
                    <td className="px-3">
                      <StatusChip status={v.status} />
                    </td>
                    <td className="pr-3 text-right">
                      <ChevronRight className="w-4 h-4 inline-block text-[#C9C6BC] group-hover:text-[#15803D] transition-colors" aria-hidden="true" />
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
