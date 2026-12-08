/**
 * TRANG MẪU - Danh sách video hội thoại cho Admin (giống bảng ở trang Quản lý video hội thoại).
 * CHỈ LÀM UI với dữ liệu minh hoạ (MOCK_VIDEOS dùng chung với trang mẫu của Reviewer), không gọi API.
 * Bấm vào dòng để mở trang chi tiết mẫu /admin/source-videos-sample/:videoId.
 */
import { useMemo, useState } from "react";
import { useNavigate } from "react-router-dom";
import { ChevronRight, ExternalLink } from "lucide-react";
import { MOCK_VIDEOS } from "../../ReviewerTemplate/Review/ReviewSourceVideoSample/mockData";
import StatusChip from "../AdminSourceVideos/StatusChip";
import { CARD, STATUSES, formatDuration, statusInfo } from "../AdminSourceVideos/sourceVideoHelpers";

// Trạng thái phía Reviewer -> trạng thái video phía Admin
const ADMIN_STATUS = { Queued: "ReadyForTranscriptReview", InReview: "InReview", Reviewed: "Approved" };
const VIDEOS = MOCK_VIDEOS.map((v) => ({ ...v, adminStatus: ADMIN_STATUS[v.status] || v.status }));

export default function AdminSourceVideoSampleList() {
  const navigate = useNavigate();
  const [statusFilter, setStatusFilter] = useState("");
  const openDetail = (id) => navigate(`/admin/source-videos-sample/${id}`);

  const statusCounts = useMemo(() => {
    const counts = {};
    VIDEOS.forEach((v) => {
      const key = statusInfo(v.adminStatus).key;
      counts[key] = (counts[key] || 0) + 1;
    });
    return counts;
  }, []);
  const items = statusFilter ? VIDEOS.filter((v) => statusInfo(v.adminStatus).key === statusFilter) : VIDEOS;

  return (
    <div className="w-full flex flex-col gap-2.5 text-left font-sans p-1">
      <div className={`${CARD} px-4 py-2.5 flex flex-wrap items-center gap-2`}>
        <h1 className="type-label font-label text-[#16171C] dark:text-gray-200">Video hội thoại (mẫu)</h1>
        <span className="px-2 py-0.5 rounded-full type-caption bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
        <p className="w-full type-caption text-[#9A9CA3]">Bấm vào video để xem từng câu, câu gắn nhãn và nghĩa từ.</p>
      </div>

      <div className={`${CARD} overflow-hidden`}>
        <div className="px-4 py-2.5 flex flex-wrap items-center gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
          <div role="tablist" aria-label="Lọc theo trạng thái" className="flex items-center gap-1 overflow-x-auto">
            {[{ key: "", label: "Tất cả" }, ...STATUSES]
              .filter((s) => s.key === "" || statusCounts[s.key] || statusFilter === s.key)
              .map((s) => {
                const active = statusFilter === s.key;
                const count = s.key === "" ? VIDEOS.length : statusCounts[s.key] || 0;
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
                      if (!e.target.closest("a")) openDetail(v.id);
                    }}
                    onKeyDown={(e) => e.key === "Enter" && openDetail(v.id)}
                    tabIndex={0}
                    className="group h-12 cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50 focus-visible:outline-none focus-visible:bg-[#F7F5EF] transition-colors duration-150"
                  >
                    <td className="px-3 text-center font-bold text-[#16171C] dark:text-gray-100 tabular-nums">{index + 1}</td>
                    <td className="px-3 min-w-0 max-w-[360px]">
                      <div className="flex items-center gap-1.5 min-w-0">
                        <p className="font-bold truncate text-[#16171C] dark:text-gray-100">{v.title}</p>
                        <a
                          href={v.youtubeUrl}
                          target="_blank"
                          rel="noopener noreferrer"
                          title={v.youtubeUrl}
                          aria-label={`Mở video trên YouTube: ${v.title}`}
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
