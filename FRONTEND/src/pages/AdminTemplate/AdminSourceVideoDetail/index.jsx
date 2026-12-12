import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { AlertTriangle, ArrowLeft, Check, Copy, Download, ExternalLink, Loader2, Lock, Pause, Play } from "lucide-react";
import { ADMIN_ACCENT, CHIP_DANGER_TEXT } from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { GET_ADMIN_SOURCE_VIDEOS_API } from "../../../utils/queryKey";
import StatusChip from "../AdminSourceVideos/StatusChip";
import {
  CARD,
  downloadResponse,
  formatDateTime,
  formatDuration,
  problemMessage,
  statusInfo,
} from "../AdminSourceVideos/sourceVideoHelpers";

const formatTime = (sec) => {
  const total = Math.max(0, Math.floor(Number(sec) || 0));
  return `${String(Math.floor(total / 60)).padStart(2, "0")}:${String(total % 60).padStart(2, "0")}`;
};

// 3 trạng thái của 1 câu - dùng chung cho chấm ở hàng, tab lọc và thanh tiến độ
const STAGES = {
  transcript: { label: "Chờ duyệt câu", color: "#A8AAB0" },
  label: { label: "Chờ duyệt nhãn", color: "#2F6FDB" },
  done: { label: "Đã duyệt", color: ADMIN_ACCENT },
};
const STAGE_ORDER = ["done", "label", "transcript"];

const stageOf = (s, videoApproved) => {
  if (videoApproved || (s.transcriptCompleted && s.labelsCompleted)) return "done";
  if (s.transcriptCompleted) return "label";
  return "transcript";
};

// Nghĩa từ luôn nằm trong khung; từ 2 cặp xếp 2 cột, cặp lẻ cuối chiếm cả hàng
const TWO_COLUMNS_FROM = 2;

function CopyButton({ text, label }) {
  const copy = async (e) => {
    e.stopPropagation();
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

function StageDot({ stage }) {
  const st = STAGES[stage];
  return stage === "done" ? (
    <span
      className="w-3.5 h-3.5 rounded-full inline-flex items-center justify-center text-white"
      style={{ backgroundColor: st.color }}
      title={st.label}
      aria-label={st.label}
    >
      <Check className="w-2.5 h-2.5" strokeWidth={3} />
    </span>
  ) : (
    <span className="w-2.5 h-2.5 m-0.5 rounded-full" style={{ backgroundColor: st.color }} title={st.label} aria-label={st.label} />
  );
}

// Câu gốc: khi đang nghe, phần chữ đã nghe đổi màu (ước lượng theo tỉ lệ thời gian)
function SpokenText({ text, ratio }) {
  if (ratio == null || !text) return text;
  const parts = text.split(/(\s+)/);
  const wordCount = parts.filter((p) => p.trim()).length;
  const spoken = Math.floor(ratio * wordCount);
  let seen = 0;
  return parts.map((p, i) => {
    if (!p.trim()) return p;
    seen += 1;
    return (
      <span key={i} className={`transition-colors ${seen <= spoken ? "text-[#15803D]" : ""}`}>
        {p}
      </span>
    );
  });
}

function LabelWithMeanings({ segment }) {
  const meanings = segment.alignment || [];
  const twoColumns = meanings.length >= TWO_COLUMNS_FROM;
  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-start gap-1.5">
        <p className="flex-1 type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words leading-relaxed">
          {segment.taggedText ? (
            segment.taggedText
          ) : (
            <span className="italic text-[#9A9CA3]">Chưa gắn nhãn</span>
          )}
        </p>
        {segment.taggedText && (
          <CopyButton text={segment.taggedText} label={`Sao chép câu gắn nhãn ${segment.position}`} />
        )}
      </div>

      {meanings.length > 0 && (
        <div className="rounded-xl border border-[#E5E2D8] dark:border-gray-700 overflow-hidden">
          <p className="px-3 py-1 type-caption text-[#9A9CA3] bg-[#FAF9F5] dark:bg-[#25272E]/40 border-b border-[#F0EEE6] dark:border-gray-800">
            Nghĩa từ · {meanings.length}
          </p>
          <ul className={`grid ${twoColumns ? "lg:grid-cols-2" : ""} gap-px bg-[#F0EEE6] dark:bg-gray-800`}>
            {meanings.map((a, i) => (
              <li
                key={`${a.source}-${i}`}
                className={`flex items-center gap-1.5 px-3 py-1.5 min-w-0 bg-white dark:bg-[#1C1D22] ${
                  twoColumns && meanings.length % 2 === 1 && i === meanings.length - 1 ? "lg:col-span-2" : ""
                }`}
              >
                <span className="shrink-0 max-w-[110px] truncate type-meta text-[#15803D]" title={a.source}>
                  {a.source}
                </span>
                <span className="text-[#9A9CA3]" aria-hidden="true">→</span>
                <span className="min-w-0 flex-1 type-meta text-[#16171C] dark:text-gray-100 break-words">
                  {a.target || <i className="text-[#9A9CA3]">chưa có nghĩa</i>}
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}

export default function AdminSourceVideoDetail() {
  const { videoId } = useParams();
  const [isExporting, setIsExporting] = useState(false);
  const [filter, setFilter] = useState("all");
  const [activeId, setActiveId] = useState(null);
  const [playing, setPlaying] = useState(null); // { id, startSec, endSec, elapsed }

  const audioRef = useRef(null);
  const playingRef = useRef(null);
  useEffect(() => {
    playingRef.current = playing;
  }, [playing]);

  const queryClient = useQueryClient();
  const detailQuery = useQuery({
    queryKey: ["admin-source-video-detail", videoId],
    queryFn: () => adminService.getSourceVideo(videoId),
    enabled: Boolean(videoId),
    refetchInterval: ({ state }) =>
      ["Queued", "Processing"].includes(statusInfo(state.data?.status).key) ? 5000 : false,
  });
  const details = detailQuery.data;
  const retry = useMutation({
    mutationFn: () => adminService.retrySourceVideo(videoId),
    onSuccess: () => {
      detailQuery.refetch();
      queryClient.invalidateQueries({ queryKey: [GET_ADMIN_SOURCE_VIDEOS_API] });
    },
    onError: (error) => toast.error(problemMessage(error, "Không thể thử lại video.")),
  });

  const segments = useMemo(() => {
    return [...(details?.segments || [])].sort((a, b) => a.position - b.position);
  }, [details]);

  const approved = Boolean(details && statusInfo(details.status).key === "Approved");
  const effectiveActiveId = useMemo(() => {
    if (activeId != null && segments.some((s) => s.sourceSegmentId === activeId)) return activeId;
    return segments[0]?.sourceSegmentId ?? null;
  }, [activeId, segments]);

  const stopAudio = useCallback(() => {
    const audio = audioRef.current;
    if (audio && !audio.paused) audio.pause();
    setPlaying(null);
  }, []);

  useEffect(() => () => stopAudio(), [stopAudio]);

  const togglePlay = useCallback((seg) => {
    const audio = audioRef.current;
    if (!details?.audioUrl || !audio) {
      toast.error("Video chưa có file âm thanh để phát.");
      return;
    }
    const id = seg.sourceSegmentId;
    setActiveId(id);
    if (playingRef.current?.id === id) {
      audio.pause();
      setPlaying(null);
      return;
    }
    const startSec = Number(seg.startSec) || 0;
    const endSec = Number(seg.endSec) || startSec;
    audio.currentTime = startSec;
    setPlaying({ id, startSec, endSec, elapsed: 0 });
    audio.play().catch(() => {
      setPlaying(null);
      toast.error("Không phát được âm thanh. Vui lòng thử lại.");
    });
  }, [details?.audioUrl]);

  const onTimeUpdate = useCallback(() => {
    const audio = audioRef.current;
    const cur = playingRef.current;
    if (!audio || !cur) return;
    if (audio.currentTime >= cur.endSec) {
      audio.pause();
      setPlaying(null);
      return;
    }
    const elapsed = Math.max(0, audio.currentTime - cur.startSec);
    setPlaying((p) => (p && p.id === cur.id ? { ...p, elapsed } : p));
  }, []);

  // Đo chiều cao thanh dính để đầu bảng / cột số dính ngay bên dưới
  const stickyRef = useRef(null);
  const headRowRef = useRef(null);
  const [columnTop, setColumnTop] = useState(0);
  const [headRowH, setHeadRowH] = useState(0);
  useEffect(() => {
    const el = stickyRef.current;
    if (!el) return;
    const measure = () => {
      setColumnTop(el.offsetHeight - parseFloat(getComputedStyle(el).paddingTop));
      setHeadRowH(headRowRef.current?.offsetHeight || 0);
    };
    measure();
    const ro = new ResizeObserver(measure);
    ro.observe(el);
    return () => ro.disconnect();
  }, [details]);

  const counts = useMemo(() => {
    const c = { all: segments.length, transcript: 0, label: 0, done: 0 };
    segments.forEach((s) => {
      c[stageOf(s, approved)] += 1;
    });
    return c;
  }, [segments, approved]);

  const alignedPairs = useMemo(
    () =>
      segments.reduce(
        (n, s) => n + (approved || s.transcriptCompleted ? s.alignment?.length || 0 : 0),
        0
      ),
    [segments, approved]
  );

  const visible = useMemo(
    () => (filter === "all" ? segments : segments.filter((s) => stageOf(s, approved) === filter)),
    [segments, filter, approved]
  );

  const select = useCallback((id) => {
    setActiveId(id);
    document.getElementById(`seg-${id}`)?.scrollIntoView({ behavior: "smooth", block: "nearest" });
  }, []);

  // Bàn phím: ↑/↓ chọn câu, Space nghe / dừng
  useEffect(() => {
    if (!segments.length) return;
    const onKey = (e) => {
      const tag = e.target.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA") return;
      const index = visible.findIndex((s) => s.sourceSegmentId === effectiveActiveId);
      if (e.key === "ArrowDown" && index < visible.length - 1) {
        select(visible[index + 1].sourceSegmentId);
      } else if (e.key === "ArrowUp" && index > 0) {
        select(visible[index - 1].sourceSegmentId);
      } else if (e.key === " " && tag !== "BUTTON" && effectiveActiveId != null) {
        const seg = visible.find((s) => s.sourceSegmentId === effectiveActiveId);
        if (seg) togglePlay(seg);
      } else {
        return;
      }
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [visible, segments.length, effectiveActiveId, select, togglePlay]);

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
      className="inline-flex items-center gap-1 type-caption text-[#6E7078] dark:text-gray-400 hover:text-[#15803D] transition-colors"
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
  const tabs = [
    { key: "all", label: "Tất cả" },
    ...["transcript", "label", "done"].map((k) => ({ key: k, label: STAGES[k].label })),
  ];

  return (
    <div className="space-y-3">
      {details.audioUrl && (
        <audio
          ref={audioRef}
          src={details.audioUrl}
          preload="metadata"
          onTimeUpdate={onTimeUpdate}
          onEnded={() => setPlaying(null)}
          onPause={() => {
            if (audioRef.current && playingRef.current && audioRef.current.currentTime < playingRef.current.endSec) {
              setPlaying(null);
            }
          }}
          className="hidden"
        />
      )}

      {/* Thanh trên cùng dính khi cuộn */}
      <div
        ref={stickyRef}
        className="sticky -top-4 sm:-top-6 lg:-top-8 z-20 -mt-4 sm:-mt-6 lg:-mt-8 pt-4 sm:pt-6 lg:pt-8 bg-[#f8f7f0] dark:bg-[#0F172A]"
      >
        <div className={`${CARD} px-5 py-3 flex flex-wrap items-center gap-x-6 gap-y-2 shadow-[0_4px_12px_rgba(16,17,20,0.06)]`}>
          <div className="min-w-0 flex-1">
            {backLink}
            <div className="flex flex-wrap items-center gap-2 min-w-0">
              <h1 className="type-card-title text-[#16171C] dark:text-gray-100 truncate" title={details.title || "(chưa có tiêu đề)"}>
                {details.title || "(chưa có tiêu đề)"}
              </h1>
              <StatusChip status={details.status} />
            </div>
            <div className="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5 type-caption text-[#6E7078] dark:text-gray-400">
              <span className="tabular-nums">{formatDuration(details.durationSec)}</span>
              {dot}
              <span>{details.segmentCount ?? segments.length} câu</span>
              {statusInfo(details.status).key === "Failed" && (
                <button type="button" className="underline" disabled={retry.isPending} onClick={() => retry.mutate()}>
                  Thử lại
                </button>
              )}
              {dot}
              <span>{alignedPairs} nghĩa từ</span>
              {dot}
              <span className="tabular-nums">{formatDateTime(details.createdAt)}</span>
              {details.youtubeUrl && (
                <>
                  {dot}
                  <a
                    href={details.youtubeUrl}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="inline-flex items-center gap-1 text-[#15803D] hover:underline"
                  >
                    YouTube <ExternalLink className="w-3.5 h-3.5" />
                  </a>
                </>
              )}
            </div>
          </div>

          {segments.length > 0 && (
            <div className="w-full sm:w-80">
              <div className="flex h-2 rounded-full overflow-hidden bg-[#F0EEE6] dark:bg-gray-800" role="group" aria-label="Tiến độ duyệt">
                {STAGE_ORDER.map((k) =>
                  counts[k] ? (
                    <button
                      key={k}
                      type="button"
                      onClick={() => setFilter(filter === k ? "all" : k)}
                      title={`${STAGES[k].label}: ${counts[k]} câu`}
                      aria-label={`Lọc ${STAGES[k].label}`}
                      className={`h-full cursor-pointer transition-opacity hover:opacity-80 ${filter !== "all" && filter !== k ? "opacity-30" : ""}`}
                      style={{ width: `${(counts[k] / segments.length) * 100}%`, backgroundColor: STAGES[k].color }}
                    />
                  ) : null
                )}
              </div>
              <div className="mt-1.5 flex flex-wrap gap-x-3 gap-y-0.5 type-caption text-[#6E7078] dark:text-gray-400">
                {STAGE_ORDER.map((k) => (
                  <span key={k} className="inline-flex items-center gap-1 whitespace-nowrap">
                    <span className="w-2 h-2 rounded-full" style={{ backgroundColor: STAGES[k].color }} />
                    {STAGES[k].label} <b className="tabular-nums text-[#16171C] dark:text-gray-100">{counts[k]}</b>
                  </span>
                ))}
              </div>
            </div>
          )}

          {approved && (
            <button
              type="button"
              onClick={handleExport}
              disabled={isExporting}
              className="px-3 py-2 rounded-xl border border-[#E5E2D8] dark:border-gray-700 type-meta font-label inline-flex items-center gap-1.5 transition-colors cursor-pointer disabled:opacity-50 hover:bg-[#15803D]/5 shrink-0"
              style={{ color: ADMIN_ACCENT }}
            >
              {isExporting ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />}
              {isExporting ? "Đang tải..." : "Tải ZIP"}
            </button>
          )}
        </div>
      </div>

      {details.errorMessage && (
        <div className="rounded-xl border border-[#F2C7C7] bg-[#FDECEC] dark:bg-red-950/30 dark:border-red-900 p-3">
          <p className="type-caption font-label mb-1" style={{ color: CHIP_DANGER_TEXT }}>Lỗi xử lý</p>
          <p className="type-meta break-words" style={{ color: CHIP_DANGER_TEXT }}>{details.errorMessage}</p>
        </div>
      )}

      {segments.length > 0 ? (
        <div className={CARD}>
          {/* Thanh công cụ: lọc theo trạng thái */}
          <div className="px-4 py-2.5 flex flex-wrap items-center gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
            <div role="tablist" aria-label="Lọc theo trạng thái" className="inline-flex flex-wrap gap-0.5 p-0.5 rounded-lg bg-[#F7F5EF] dark:bg-[#25272E]">
              {tabs.map((t) => {
                const active = filter === t.key;
                return (
                  <button
                    key={t.key}
                    type="button"
                    role="tab"
                    aria-selected={active}
                    onClick={() => setFilter(t.key)}
                    className={`h-7 px-2.5 rounded-md type-meta inline-flex items-center gap-1.5 cursor-pointer transition-colors ${
                      active ? "bg-white dark:bg-[#1C1D22] text-[#16171C] dark:text-gray-100 shadow-[0_1px_2px_rgba(16,17,20,0.08)]" : "text-[#6E7078] hover:text-[#16171C]"
                    }`}
                  >
                    {t.key !== "all" && <span className="w-2 h-2 rounded-full" style={{ backgroundColor: STAGES[t.key].color }} />}
                    {t.label}
                    <span className="tabular-nums text-[11px] text-[#9A9CA3]">{counts[t.key]}</span>
                  </button>
                );
              })}
            </div>
          </div>

          <div role="table" aria-label="Danh sách câu">
            {/* Đầu bảng dính ngay dưới thanh trên cùng */}
            <div
              role="row"
              ref={headRowRef}
              style={{ top: columnTop }}
              className="hidden md:grid grid-cols-[44px_minmax(0,1fr)_minmax(0,1fr)] sticky z-10 bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#E5E2D8] dark:border-gray-800 type-label text-[#6E7078] dark:text-gray-400"
            >
              <div role="columnheader" className="pl-4 py-2">#</div>
              <div role="columnheader" className="px-4 py-2">Câu gốc</div>
              <div role="columnheader" className="px-4 py-2 border-l border-[#E5E2D8] dark:border-gray-800">Câu gắn nhãn &amp; nghĩa</div>
            </div>

            {visible.length === 0 ? (
              <p className="px-4 py-10 text-center type-meta text-[#6E7078] dark:text-gray-400">Không có câu nào khớp.</p>
            ) : (
              visible.map((s) => {
                const stage = stageOf(s, approved);
                const unlocked = approved || s.transcriptCompleted;
                const isPlaying = playing?.id === s.sourceSegmentId;
                const segLength = Number(s.endSec) - Number(s.startSec);
                const ratio = isPlaying && segLength > 0 ? Math.min(1, playing.elapsed / segLength) : null;
                const active = effectiveActiveId === s.sourceSegmentId;
                return (
                  <div
                    key={s.sourceSegmentId}
                    id={`seg-${s.sourceSegmentId}`}
                    role="row"
                    onClick={() => setActiveId(s.sourceSegmentId)}
                    className={`group grid grid-cols-1 md:grid-cols-[44px_minmax(0,1fr)_minmax(0,1fr)] border-b last:border-b-0 last:rounded-b-2xl border-[#EFEDE6] dark:border-gray-800 transition-colors ${
                      active ? "bg-[#15803D]/[0.035] shadow-[inset_3px_0_0_#15803D]" : "hover:bg-[#F7F5EF]/60 dark:hover:bg-[#25272E]/50"
                    }`}
                  >
                    {/* Cột số: số câu + chấm trạng thái */}
                    <div role="cell" className="pl-4 pt-2.5 md:pb-2.5 flex md:flex-col items-center md:items-start gap-1.5 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                      <span className="type-meta font-label tabular-nums text-[#16171C] dark:text-gray-100 md:leading-[26px]">{s.position}</span>
                      <StageDot stage={stage} />
                    </div>

                    {/* Câu gốc */}
                    <div role="cell" className="px-4 py-1.5 md:py-2.5 flex flex-col gap-1 min-w-0 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                      <div className="flex items-start gap-1.5">
                        <p className="flex-1 type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words leading-relaxed">
                          <SpokenText text={s.text} ratio={ratio} />
                        </p>
                        <CopyButton text={s.text || ""} label={`Sao chép câu gốc ${s.position}`} />
                      </div>
                      {s.labelNeedsReview && stage !== "done" && (
                        <p className="flex items-center gap-1 type-caption text-[#A16207] min-w-0">
                          <AlertTriangle className="w-3.5 h-3.5 shrink-0" />
                          <span className="truncate">Nhãn tự động cần kiểm tra lại</span>
                        </p>
                      )}
                      {/* Nghe + giờ bắt đầu - kết thúc */}
                      <div className="mt-0.5 flex items-center gap-1.5">
                        <button
                          type="button"
                          onClick={(e) => {
                            e.stopPropagation();
                            togglePlay(s);
                          }}
                          disabled={!details.audioUrl}
                          title={details.audioUrl ? undefined : "Chưa có file âm thanh"}
                          aria-label={isPlaying ? `Dừng nghe câu ${s.position}` : `Nghe câu ${s.position}`}
                          className={`shrink-0 w-6 h-6 rounded-full inline-flex items-center justify-center transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed ${
                            isPlaying ? "bg-[#15803D] text-white" : "bg-[#15803D]/10 text-[#15803D] hover:bg-[#15803D]/20"
                          }`}
                        >
                          {isPlaying ? <Pause className="w-3 h-3" /> : <Play className="w-3 h-3 ml-0.5" />}
                        </button>
                        <p
                          className="type-caption tabular-nums whitespace-nowrap text-[#9A9CA3]"
                          aria-label={`Từ ${formatTime(s.startSec)} đến ${formatTime(s.endSec)}`}
                        >
                          <span className={isPlaying ? "text-[#15803D]" : "text-[#6E7078] dark:text-gray-400"}>
                            {formatTime(isPlaying ? Number(s.startSec) + playing.elapsed : s.startSec)}
                          </span>
                          <span className="mx-0.5" aria-hidden="true">–</span>
                          {formatTime(s.endSec)}
                        </p>
                      </div>
                    </div>

                    {/* Câu gắn nhãn + nghĩa từ: chỉ có khi câu gốc đã duyệt */}
                    <div
                      role="cell"
                      className={`px-4 pb-2.5 md:py-2.5 min-w-0 md:border-l border-[#EFEDE6] dark:border-gray-800 ${unlocked ? "" : "md:flex md:items-center"}`}
                    >
                      {unlocked ? (
                        <LabelWithMeanings segment={s} />
                      ) : (
                        <p className="inline-flex items-center gap-1.5 type-meta text-[#A8AAB0]">
                          <Lock className="w-3.5 h-3.5" aria-hidden="true" /> Chờ duyệt câu gốc
                        </p>
                      )}
                    </div>
                  </div>
                );
              })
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
