/**
 * TRANG MẪU - Danh sách video hội thoại cho Admin (giống bảng ở trang Quản lý video hội thoại).
 * CHỈ LÀM UI với dữ liệu minh hoạ (MOCK_VIDEOS dùng chung với trang mẫu của Reviewer), không gọi API.
 * Bấm vào dòng để mở trang chi tiết mẫu source-videos-sample/:videoId. Dùng chung cho Admin và Task Manager.
 */
import { useMemo, useState } from "react";
import { useNavigate } from "react-router-dom";
import { toast } from "sonner";
import { ChevronRight, Download, ExternalLink } from "lucide-react";
import { ADMIN_ACCENT } from "../../../constants/theme";
import { MOCK_VIDEOS } from "../../ReviewerTemplate/Review/ReviewSourceVideoSample/mockData";
import useSampleBase from "../../../hooks/useSampleBase";
import StatusChip from "../AdminSourceVideos/StatusChip";
import { CARD, STATUSES, formatDuration, statusInfo } from "../AdminSourceVideos/sourceVideoHelpers";

// Trạng thái phía Reviewer -> trạng thái video phía Admin
const ADMIN_STATUS = { Queued: "ReadyForTranscriptReview", InReview: "InReview", Reviewed: "Approved" };
const INITIAL_VIDEOS = MOCK_VIDEOS.map((v) => ({ ...v, adminStatus: ADMIN_STATUS[v.status] || v.status }));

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

export default function AdminSourceVideoSampleList() {
  const navigate = useNavigate();
  const base = useSampleBase();
  // Tải dữ liệu (corpus) chỉ dành cho Admin; Task Manager không thấy nút này
  const canDownload = base === "/admin";
  const [statusFilter, setStatusFilter] = useState("");
  const [videos, setVideos] = useState(INITIAL_VIDEOS);
  const [urlInput, setUrlInput] = useState("");
  // Video vừa thêm chưa được cắt câu nên chưa có trang chi tiết
  const openDetail = (v) => {
    if (v.sentenceCount > 0) navigate(`${base}/source-videos-sample/${v.id}`);
    else toast.info("Video đang chờ xử lý, chưa có câu để xem.");
  };

  // Giả lập gửi link: thêm 1 dòng "Chờ xử lý" lên đầu, tải lại trang là mất
  const handleSubmit = (e) => {
    e.preventDefault();
    const id = youtubeId(urlInput.trim());
    if (!id) {
      toast.error("Link YouTube chưa đúng. Vui lòng kiểm tra lại.");
      return;
    }
    if (videos.some((v) => v.id === id)) {
      toast.error("Video này đã được gửi lên hệ thống trước đó.");
      return;
    }
    setVideos((prev) => [
      { id, title: "", durationSec: null, sentenceCount: 0, adminStatus: "Queued", youtubeUrl: `https://www.youtube.com/watch?v=${id}` },
      ...prev,
    ]);
    setUrlInput("");
    setStatusFilter("");
    toast.success("Đã thêm video vào hàng đợi xử lý (dữ liệu mẫu).");
  };

  const statusCounts = useMemo(() => {
    const counts = {};
    videos.forEach((v) => {
      const key = statusInfo(v.adminStatus).key;
      counts[key] = (counts[key] || 0) + 1;
    });
    return counts;
  }, [videos]);
  const items = statusFilter ? videos.filter((v) => statusInfo(v.adminStatus).key === statusFilter) : videos;

  return (
    <div className="w-full flex flex-col gap-2.5 text-left font-sans p-1">
      {/* Thêm video: cùng bố cục với trang Quản lý video hội thoại */}
      <form onSubmit={handleSubmit} noValidate className={`${CARD} px-4 py-2.5`}>
        <div className="flex flex-wrap items-center gap-2">
          <label htmlFor="sample-youtube-url" className="type-label font-label text-[#16171C] dark:text-gray-200 whitespace-nowrap mr-1">
            Thêm video
          </label>
          <input
            id="sample-youtube-url"
            type="url"
            value={urlInput}
            onChange={(e) => setUrlInput(e.target.value)}
            placeholder="https://www.youtube.com/watch?v=..."
            className="flex-1 min-w-[220px] h-9 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]"
          />
          <button
            type="submit"
            disabled={!urlInput.trim()}
            style={{ backgroundColor: ADMIN_ACCENT }}
            className="h-9 px-4 text-white rounded-xl type-button inline-flex items-center justify-center hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50 shrink-0"
          >
            Gửi
          </button>
          {canDownload && (
            <>
              <span className="hidden sm:block w-px h-6 bg-[#E5E2D8] dark:bg-gray-700 mx-1" aria-hidden="true" />
              <button
                type="button"
                onClick={() => toast.info("Trang mẫu chưa có dữ liệu thật để tải.")}
                className="h-9 px-3.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#4A4C53] dark:text-gray-200 inline-flex items-center gap-1.5 hover:border-[#15803D] hover:text-[#15803D] transition-colors cursor-pointer shrink-0"
              >
                <Download className="w-4 h-4" /> Tải dữ liệu
              </button>
            </>
          )}
        </div>
        <p className="mt-1 flex flex-wrap items-center gap-2 type-caption text-[#9A9CA3]">
          Hệ thống tự tải và phiên âm video, thường mất vài phút. Video đã duyệt được gom vào corpus.
          <span className="px-2 rounded-full bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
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
                  <td colSpan={6} className="py-12 text-center text-[#9A9CA3] type-ui">Không có video nào ở trạng thái này.</td>
                </tr>
              ) : (
                items.map((v, index) => (
                  <tr
                    key={v.id}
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
                    <td className="px-3 text-center tabular-nums text-[#16171C] dark:text-gray-200">{v.sentenceCount}</td>
                    <td className="px-3">
                      <StatusChip status={v.adminStatus} />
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
