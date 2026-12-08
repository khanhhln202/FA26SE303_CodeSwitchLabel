import { useMemo, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useQuery } from "@tanstack/react-query";
import { toast } from "sonner";
import { ArrowLeft, Copy, Download, ExternalLink, Loader2, Search } from "lucide-react";
import { ADMIN_ACCENT, CHIP_DANGER_TEXT } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { parseCodeSwitch } from "../../../utils/codeSwitch";
import StatusChip from "../AdminSourceVideos/StatusChip";
import {
  CARD,
  downloadResponse,
  formatDateTime,
  formatDuration,
  formatTimestamp,
  problemMessage,
  statusInfo,
} from "../AdminSourceVideos/sourceVideoHelpers";

// Câu có đoạn tiếng Anh khi câu gắn nhãn chứa thẻ [en]
const hasEnglish = (segment) => /\[en\]/.test(segment.taggedText || "");

// "00:31.230" -> "00:31" cho gọn ở cột số câu (giờ:phút:giây nếu video dài hơn 1 tiếng)
const shortTime = (sec) => formatTimestamp(sec).replace(/\.\d+$/, "");

function CopyButton({ text, label }) {
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      toast.success("Đã sao chép.");
    } catch {
      toast.error("Không sao chép được.");
    }
  };
  return (
    <button
      type="button"
      onClick={copy}
      aria-label={label}
      title={label}
      className="shrink-0 p-1 rounded-md text-[#9A9CA3] opacity-0 group-hover:opacity-100 focus-visible:opacity-100 hover:text-[#15803D] hover:bg-[#15803D]/5 transition cursor-pointer"
    >
      <Copy className="w-3.5 h-3.5" />
    </button>
  );
}

// Câu gắn nhãn: hiện nguyên thẻ [vi]/[en], thẻ [en] tô xanh để dễ nhận ra đoạn tiếng Anh
function TaggedSentence({ tagged }) {
  if (!tagged) return <span className="italic text-[#9A9CA3]">Chưa gắn nhãn</span>;
  return (
    <span>
      {parseCodeSwitch(tagged).map((p, i) => (
        <span key={i}>
          <span className={`font-mono text-[11px] ${p.lang === "en" ? "text-[#15803D] font-label" : "text-[#9A9CA3]"}`}>[{p.lang}]</span>
          {p.text}
        </span>
      ))}
    </span>
  );
}

// Trang chi tiết 1 video hội thoại: GET /api/source-videos/{id}
// Mỗi hàng là 1 câu: cột trái câu gốc, cột phải câu gắn nhãn - hai bên luôn ngang hàng để đối chiếu.
export default function AdminSourceVideoDetail() {
  const { videoId } = useParams();
  const [isExporting, setIsExporting] = useState(false);
  const [keyword, setKeyword] = useState("");

  const detailQuery = useQuery({
    queryKey: ["admin-source-video-detail", videoId],
    queryFn: () => adminService.getSourceVideo(videoId),
    enabled: Boolean(videoId),
  });
  const details = detailQuery.data;

  const segments = useMemo(() => details?.segments || [], [details]);
  const englishCount = useMemo(() => segments.filter(hasEnglish).length, [segments]);
  const visible = useMemo(() => {
    const q = keyword.trim().toLowerCase();
    return q ? segments.filter((s) => (s.text || "").toLowerCase().includes(q)) : segments;
  }, [segments, keyword]);

  const approved = details && statusInfo(details.status).key === "Approved";

  const handleExport = async () => {
    try {
      setIsExporting(true);
      const res = await adminService.exportSourceVideo(videoId);
      downloadResponse(res, `source-video-${videoId}.zip`);
      toast.success("Đã tải video về máy.");
    } catch (err) {
      toast.error(problemMessage(err, "Không tải được video. Vui lòng thử lại."));
    } finally {
      setIsExporting(false);
    }
  };

  const backLink = (
    <Link
      to="/admin/source-videos"
      className="inline-flex items-center gap-1 type-meta text-[#6E7078] dark:text-gray-400 hover:text-[#15803D] transition-colors"
    >
      <ArrowLeft className="w-3.5 h-3.5" /> Quản lý video hội thoại
    </Link>
  );

  if (detailQuery.isPending) {
    return (
      <div className="space-y-3">
        {backLink}
        <div className={`${CARD} py-16 text-center text-[#6E7078] dark:text-gray-300`} role="status">
          <Loader2 className="w-5 h-5 animate-spin mx-auto mb-2" style={{ color: ADMIN_ACCENT }} />
          <span className="type-meta">Đang tải dữ liệu video...</span>
        </div>
      </div>
    );
  }

  if (detailQuery.isError || !details) {
    return (
      <div className="space-y-3">
        {backLink}
        <div className={`${CARD} p-8 text-center`}>
          <p className="type-meta" style={{ color: CHIP_DANGER_TEXT }}>
            {problemMessage(detailQuery.error, "Không tải được chi tiết video.")}
          </p>
          <button
            type="button"
            onClick={() => detailQuery.refetch()}
            disabled={detailQuery.isFetching}
            className="mt-3 px-3 py-1.5 rounded-lg border type-meta font-label inline-flex items-center gap-1.5 cursor-pointer disabled:opacity-50"
            style={{ borderColor: ADMIN_ACCENT + "40", color: ADMIN_ACCENT }}
          >
            {detailQuery.isFetching && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
            Thử tải lại
          </button>
        </div>
      </div>
    );
  }

  const dot = <span className="text-[#D5D2C8] dark:text-gray-600" aria-hidden="true">·</span>;

  return (
    <div className="space-y-3">
      {/* Đầu trang gọn: tiêu đề + 1 dòng thông tin, nhường chỗ cho danh sách câu */}
      <div className={`${CARD} px-5 py-4`}>
        {backLink}
        <div className="mt-1 flex flex-wrap items-start justify-between gap-3">
          <div className="min-w-0">
            <h1 className="type-section text-[#16171C] dark:text-gray-100 break-words">
              {details.title || "(chưa có tiêu đề)"}
            </h1>
            <div className="mt-1.5 flex flex-wrap items-center gap-x-2.5 gap-y-1 type-meta text-[#6E7078] dark:text-gray-400">
              <StatusChip status={details.status} />
              <span className="tabular-nums">{formatDuration(details.durationSec)}</span>
              {dot}
              <span>{segments.length} câu</span>
              {dot}
              <span>{englishCount} câu có tiếng Anh</span>
              {dot}
              <span className="tabular-nums">{formatDateTime(details.createdAt)}</span>
              {dot}
              <a
                href={details.youtubeUrl}
                target="_blank"
                rel="noopener noreferrer"
                className="inline-flex items-center gap-1 text-[#15803D] hover:underline"
              >
                YouTube <ExternalLink className="w-3.5 h-3.5" />
              </a>
            </div>
          </div>
          {approved && (
            <button
              type="button"
              onClick={handleExport}
              disabled={isExporting}
              className="px-3 py-2 rounded-xl border border-[#E5E2D8] dark:border-gray-700 type-meta font-label inline-flex items-center gap-1.5 transition-colors cursor-pointer disabled:opacity-50 hover:bg-[#15803D]/5"
              style={{ color: ADMIN_ACCENT }}
            >
              {isExporting ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />}
              {isExporting ? "Đang tải..." : "Tải ZIP"}
            </button>
          )}
        </div>

        {details.errorMessage && (
          <div className="mt-3 rounded-xl border border-[#F2C7C7] bg-[#FDECEC] dark:bg-red-950/30 dark:border-red-900 p-3">
            <p className="type-caption font-label mb-1" style={{ color: CHIP_DANGER_TEXT }}>Lỗi xử lý</p>
            <p className="type-meta break-words" style={{ color: CHIP_DANGER_TEXT }}>{details.errorMessage}</p>
          </div>
        )}
      </div>

      {segments.length > 0 ? (
        <div className={`${CARD} overflow-hidden`}>
          {/* Thanh công cụ: tìm trong câu */}
          <div className="px-4 py-3 flex flex-wrap items-center gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
            <div className="relative">
              <Search className="w-3.5 h-3.5 absolute left-2.5 top-1/2 -translate-y-1/2 text-[#9A9CA3]" aria-hidden="true" />
              <input
                type="search"
                value={keyword}
                onChange={(e) => setKeyword(e.target.value)}
                placeholder="Tìm trong câu"
                aria-label="Tìm trong câu"
                className="h-8 w-56 pl-8 pr-3 rounded-lg border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-meta text-[#16171C] dark:text-gray-100 outline-none focus:border-[#15803D]"
              />
            </div>
          </div>

          <div role="table" aria-label="Danh sách câu">
            {/* Đầu bảng dính khi cuộn trang */}
            <div
              role="row"
              className="hidden md:grid grid-cols-[72px_minmax(0,1fr)_minmax(0,1fr)] sticky top-0 z-10 bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#E5E2D8] dark:border-gray-800 type-label text-[#9A9CA3] dark:text-gray-400"
            >
              <div role="columnheader" className="px-4 py-2">Câu</div>
              <div role="columnheader" className="px-4 py-2">Câu gốc</div>
              <div role="columnheader" className="px-4 py-2 border-l border-[#E5E2D8] dark:border-gray-800">Câu gắn nhãn</div>
            </div>

            {visible.length === 0 ? (
              <p className="px-4 py-10 text-center type-meta text-[#6E7078] dark:text-gray-400">
                Không có câu khớp từ khoá.
              </p>
            ) : (
              visible.map((s) => (
                <div
                  key={s.sourceSegmentId}
                  role="row"
                  className="group grid grid-cols-1 md:grid-cols-[72px_minmax(0,1fr)_minmax(0,1fr)] border-b last:border-b-0 border-[#E5E2D8] dark:border-gray-800 hover:bg-[#F7F5EF]/60 dark:hover:bg-[#25272E]/50 transition-colors"
                >
                  <div role="cell" className="px-4 pt-3 md:pb-3 flex md:block items-baseline gap-2">
                    <p className="type-meta font-label text-[#16171C] dark:text-gray-100">{s.position}</p>
                    <p
                      className="type-caption tabular-nums text-[#9A9CA3]"
                      title={`${formatTimestamp(s.startSec)} – ${formatTimestamp(s.endSec)}`}
                    >
                      {shortTime(s.startSec)}
                    </p>
                  </div>
                  <div role="cell" className="px-4 py-2 md:py-3 flex items-start gap-1.5">
                    <p className="flex-1 type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words leading-relaxed">
                      {s.text}
                    </p>
                    <CopyButton text={s.text || ""} label={`Sao chép câu gốc ${s.position}`} />
                  </div>
                  <div
                    role="cell"
                    className="px-4 pb-3 md:py-3 flex items-start gap-1.5 md:border-l border-[#E5E2D8] dark:border-gray-800"
                  >
                    <p className="flex-1 type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words leading-relaxed">
                      <TaggedSentence tagged={s.taggedText} />
                    </p>
                    {s.taggedText && <CopyButton text={s.taggedText} label={`Sao chép câu gắn nhãn ${s.position}`} />}
                  </div>
                </div>
              ))
            )}
          </div>
        </div>
      ) : details.transcript?.trim() ? (
        <div className={`${CARD} p-4`}>
          <p className="type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words">{details.transcript}</p>
          <p className="mt-2 type-caption text-[#9A9CA3]">Chưa có dữ liệu tách câu.</p>
        </div>
      ) : (
        <p className={`${CARD} px-4 py-10 text-center type-meta text-[#6E7078] dark:text-gray-400`}>
          Chưa có dữ liệu câu cho video này.
        </p>
      )}
    </div>
  );
}
