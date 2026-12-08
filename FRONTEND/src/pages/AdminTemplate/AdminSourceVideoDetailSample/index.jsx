/**
 * TRANG MẪU - Chi tiết video hội thoại cho Admin, xem câu gắn nhãn và nghĩa từ (chỉ xem, không sửa).
 * CHỈ LÀM UI với dữ liệu minh hoạ (dùng chung mockData của trang mẫu Duyệt hội thoại), không gọi API.
 *
 * Trình bày giống trang mẫu Duyệt hội thoại (Reviewer):
 * - Thanh trên cùng gọn 1 hàng và dính khi cuộn (tên video + tiến độ 3 màu bấm được để lọc).
 * - Đầu bảng dính ngay dưới; số câu + câu gốc bám theo trong hàng dài.
 * - Câu gắn nhãn là chữ thường; khung "Nghĩa từ", từ 2 cặp xếp 2 cột.
 * - Câu gốc chưa duyệt thì chưa có câu gắn nhãn / nghĩa từ. Có nút nghe + giờ bắt đầu - kết thúc.
 * - Bàn phím: ↑/↓ chọn câu, Space nghe / dừng.
 */
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { toast } from "sonner";
import { AlertTriangle, ArrowLeft, Check, Copy, Lock, Pause, Play, Search } from "lucide-react";
import { MOCK_SEGMENTS, MOCK_VIDEO } from "../../ReviewerTemplate/Review/ReviewSourceVideoSample/mockData";
import { CARD, formatDuration } from "../AdminSourceVideos/sourceVideoHelpers";

const ACCENT = "#15803D";

const formatTime = (sec) => {
  const total = Math.max(0, Math.floor(Number(sec) || 0));
  return `${String(Math.floor(total / 60)).padStart(2, "0")}:${String(total % 60).padStart(2, "0")}`;
};

// 3 trạng thái của 1 câu - dùng chung cho chấm ở hàng, tab lọc và thanh tiến độ
const STAGES = {
  transcript: { label: "Chờ duyệt câu", color: "#A8AAB0", soft: "bg-[#F0EEE6] text-[#6E7078]" },
  label: { label: "Chờ duyệt nhãn", color: "#2F6FDB", soft: "bg-[#2F6FDB]/10 text-[#2357B5]" },
  done: { label: "Đã duyệt", color: ACCENT, soft: "bg-[#15803D]/10 text-[#15803D]" },
};
const STAGE_ORDER = ["done", "label", "transcript"];
const stageOf = (s) => (!s.transcriptApproved ? "transcript" : !s.labelApproved ? "label" : "done");

// Câu gốc chưa duyệt thì chưa có câu gắn nhãn / nghĩa từ để xem
const alignmentOf = (s) => (s.transcriptApproved ? s.alignment || [] : []);
const hasEnglish = (s) => /\[en\]/.test(s.taggedText || "");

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
    <span className="w-3.5 h-3.5 rounded-full inline-flex items-center justify-center text-white" style={{ backgroundColor: st.color }} title={st.label} aria-label={st.label}>
      <Check className="w-2.5 h-2.5" strokeWidth={3} />
    </span>
  ) : (
    <span className="w-2.5 h-2.5 m-0.5 rounded-full" style={{ backgroundColor: st.color }} title={st.label} aria-label={st.label} />
  );
}

// Câu gốc: khi đang nghe, phần chữ đã nghe đổi màu (ước lượng theo tỉ lệ thời gian)
function SpokenText({ text, ratio }) {
  if (ratio == null) return text;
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

/**
 * Câu gắn nhãn (chữ thường, thẻ [vi]/[en] giữ nguyên như văn bản) + khung "Nghĩa từ" (chỉ xem).
 * Cùng cách trình bày với trang mẫu Duyệt hội thoại của Reviewer.
 */
function LabelWithMeanings({ segment }) {
  const meanings = alignmentOf(segment);
  const twoColumns = meanings.length >= TWO_COLUMNS_FROM;
  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-start gap-1.5">
        <p className="flex-1 type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words leading-relaxed">
          {segment.taggedText}
        </p>
        <CopyButton text={segment.taggedText} label={`Sao chép câu gắn nhãn ${segment.id}`} />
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
                <span className="shrink-0 max-w-[110px] truncate type-meta text-[#15803D]" title={a.source}>{a.source}</span>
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

export default function AdminSourceVideoDetailSample() {
  const segments = MOCK_SEGMENTS;
  const [keyword, setKeyword] = useState("");
  const [filter, setFilter] = useState("all");
  const [englishOnly, setEnglishOnly] = useState(false);
  const [activeId, setActiveId] = useState(segments[0]?.id);
  // Trang mẫu không có file âm thanh nên chỉ GIẢ LẬP phát (chạy thời gian từ startSec tới endSec).
  // Trang thật sẽ phát đoạn âm thanh của câu (backend trả link đoạn, hoặc YouTube với start/end).
  const [playing, setPlaying] = useState(null); // { id, elapsed }

  useEffect(() => {
    if (!playing) return;
    const seg = segments.find((x) => x.id === playing.id);
    const length = seg.endSec - seg.startSec;
    const timer = setTimeout(
      () => setPlaying((p) => (!p ? p : p.elapsed + 0.25 >= length ? null : { ...p, elapsed: p.elapsed + 0.25 })),
      250
    );
    return () => clearTimeout(timer);
  }, [playing, segments]);

  const togglePlay = useCallback((id) => {
    setActiveId(id);
    setPlaying((p) => (p?.id === id ? null : { id, elapsed: 0 }));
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
  }, []);

  const counts = useMemo(() => {
    const c = { all: segments.length, transcript: 0, label: 0, done: 0 };
    segments.forEach((s) => (c[stageOf(s)] += 1));
    return c;
  }, [segments]);
  const alignedPairs = segments.reduce((n, s) => n + alignmentOf(s).length, 0);

  const visible = useMemo(() => {
    const q = keyword.trim().toLowerCase();
    return segments.filter((s) => {
      if (filter !== "all" && stageOf(s) !== filter) return false;
      if (englishOnly && !hasEnglish(s)) return false;
      if (!q) return true;
      return s.text.toLowerCase().includes(q) || (s.transcriptApproved && (s.taggedText || "").toLowerCase().includes(q)) || alignmentOf(s).some((a) => `${a.source} ${a.target}`.toLowerCase().includes(q));
    });
  }, [segments, keyword, filter, englishOnly]);

  const select = useCallback((id) => {
    setActiveId(id);
    document.getElementById(`seg-${id}`)?.scrollIntoView({ behavior: "smooth", block: "nearest" });
  }, []);

  // Bàn phím: ↑/↓ chọn câu, Space nghe / dừng (bỏ qua khi đang gõ; nút đang focus thì để Space bấm nút)
  useEffect(() => {
    const onKey = (e) => {
      const tag = e.target.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA") return;
      const index = visible.findIndex((s) => s.id === activeId);
      if (e.key === "ArrowDown" && index < visible.length - 1) select(visible[index + 1].id);
      else if (e.key === "ArrowUp" && index > 0) select(visible[index - 1].id);
      else if (e.key === " " && tag !== "BUTTON" && activeId != null) togglePlay(activeId);
      else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [visible, activeId, select, togglePlay]);

  const dot = <span className="text-[#D5D2C8] dark:text-gray-600" aria-hidden="true">·</span>;
  const tabs = [{ key: "all", label: "Tất cả" }, ...["transcript", "label", "done"].map((k) => ({ key: k, label: STAGES[k].label }))];

  return (
    <div className="space-y-3">
      {/* Thanh trên cùng dính khi cuộn; lớp ngoài phủ phần đệm vùng cuộn (cùng màu nền trang) */}
      <div
        ref={stickyRef}
        className="sticky -top-4 sm:-top-6 lg:-top-8 z-20 -mt-4 sm:-mt-6 lg:-mt-8 pt-4 sm:pt-6 lg:pt-8 bg-[#f8f7f0] dark:bg-[#0F172A]"
      >
        <div className={`${CARD} px-5 py-3 flex flex-wrap items-center gap-x-6 gap-y-2 shadow-[0_4px_12px_rgba(16,17,20,0.06)]`}>
          <div className="min-w-0 flex-1">
            <Link to="/admin/source-videos" className="inline-flex items-center gap-1 type-caption text-[#6E7078] hover:text-[#15803D] transition-colors">
              <ArrowLeft className="w-3.5 h-3.5" /> Quản lý video hội thoại
            </Link>
            <h1 className="type-card-title text-[#16171C] dark:text-gray-100 truncate" title={MOCK_VIDEO.title}>{MOCK_VIDEO.title}</h1>
            <div className="flex flex-wrap items-center gap-x-2 gap-y-0.5 type-caption text-[#6E7078] dark:text-gray-400">
              <span className="tabular-nums">{formatDuration(MOCK_VIDEO.durationSec)}</span>
              {dot}
              <span>{segments.length} câu</span>
              {dot}
              <span>{alignedPairs} nghĩa từ</span>
              <span className="ml-1 px-2 rounded-full bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
            </div>
          </div>

          {/* Tiến độ 3 màu: bấm đoạn màu để lọc */}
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
        </div>
      </div>

      <div className={CARD}>
        {/* Thanh công cụ: tìm + lọc theo trạng thái + chỉ câu có tiếng Anh */}
        <div className="px-4 py-2.5 flex flex-wrap items-center gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
          <div className="relative">
            <Search className="w-3.5 h-3.5 absolute left-2.5 top-1/2 -translate-y-1/2 text-[#9A9CA3]" aria-hidden="true" />
            <input
              type="search"
              value={keyword}
              onChange={(e) => setKeyword(e.target.value)}
              placeholder="Tìm trong câu hoặc nghĩa từ"
              aria-label="Tìm trong câu hoặc nghĩa từ"
              className="h-8 w-60 pl-8 pr-3 rounded-lg border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-meta text-[#16171C] dark:text-gray-100 outline-none focus:border-[#15803D]"
            />
          </div>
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
          <label className="inline-flex items-center gap-2 type-meta text-[#6E7078] cursor-pointer select-none">
            <input type="checkbox" checked={englishOnly} onChange={(e) => setEnglishOnly(e.target.checked)} className="peer sr-only" />
            <span className="w-8 h-[18px] rounded-full bg-[#E5E2D8] peer-checked:bg-[#15803D] relative transition-colors after:absolute after:top-0.5 after:left-0.5 after:w-3.5 after:h-3.5 after:rounded-full after:bg-white after:transition-transform peer-checked:after:translate-x-3.5 peer-focus-visible:ring-2 peer-focus-visible:ring-[#15803D]/40" />
            Chỉ câu có tiếng Anh
          </label>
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
              const stage = stageOf(s);
              const isPlaying = playing?.id === s.id;
              const ratio = isPlaying ? Math.min(1, playing.elapsed / (s.endSec - s.startSec)) : null;
              const active = activeId === s.id;
              return (
                <div
                  key={s.id}
                  id={`seg-${s.id}`}
                  role="row"
                  onClick={() => setActiveId(s.id)}
                  className={`group grid grid-cols-1 md:grid-cols-[44px_minmax(0,1fr)_minmax(0,1fr)] border-b last:border-b-0 last:rounded-b-2xl border-[#EFEDE6] dark:border-gray-800 transition-colors ${
                    active ? "bg-[#15803D]/[0.035] shadow-[inset_3px_0_0_#15803D]" : "hover:bg-[#F7F5EF]/60 dark:hover:bg-[#25272E]/50"
                  }`}
                >
                  {/* Cột số: số câu + chấm trạng thái */}
                  <div role="cell" className="pl-4 pt-2.5 md:pb-2.5 flex md:flex-col items-center md:items-start gap-1.5 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                    <span className="type-meta font-label tabular-nums text-[#16171C] dark:text-gray-100 md:leading-[26px]">{s.id}</span>
                    <StageDot stage={stage} />
                  </div>

                  {/* Câu gốc */}
                  <div role="cell" className="px-4 py-1.5 md:py-2.5 flex flex-col gap-1 min-w-0 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                    <div className="flex items-start gap-1.5">
                      <p className="flex-1 type-ui text-[#16171C] dark:text-gray-100 whitespace-pre-wrap break-words leading-relaxed">
                        <SpokenText text={s.text} ratio={ratio} />
                      </p>
                      <CopyButton text={s.text} label={`Sao chép câu gốc ${s.id}`} />
                    </div>
                    {s.labelNeedsReview && s.note && stage !== "done" && (
                      <p className="flex items-center gap-1 type-caption text-[#A16207] min-w-0" title={s.note}>
                        <AlertTriangle className="w-3.5 h-3.5 shrink-0" />
                        <span className="truncate">{s.note}</span>
                      </p>
                    )}
                    {/* Nghe + giờ bắt đầu - kết thúc, nằm dưới câu gốc */}
                    <div className="mt-0.5 flex items-center gap-1.5">
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          togglePlay(s.id);
                        }}
                        aria-label={isPlaying ? `Dừng nghe câu ${s.id}` : `Nghe câu ${s.id}`}
                        className={`shrink-0 w-6 h-6 rounded-full inline-flex items-center justify-center transition-colors cursor-pointer ${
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
                          {formatTime(isPlaying ? s.startSec + playing.elapsed : s.startSec)}
                        </span>
                        <span className="mx-0.5" aria-hidden="true">–</span>
                        {formatTime(s.endSec)}
                      </p>
                    </div>
                  </div>

                  {/* Câu gắn nhãn + nghĩa từ: chỉ có khi câu gốc đã duyệt */}
                  <div
                    role="cell"
                    className={`px-4 pb-2.5 md:py-2.5 min-w-0 md:border-l border-[#EFEDE6] dark:border-gray-800 ${s.transcriptApproved ? "" : "md:flex md:items-center"}`}
                  >
                    {s.transcriptApproved ? (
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
    </div>
  );
}
