/**
 * TRANG MẪU - Duyệt hội thoại: mỗi câu là 1 hàng 2 cột.
 * CHỈ LÀM UI với dữ liệu minh hoạ (mockData.js), không gọi API, không lưu gì.
 *
 * - Cột trái "Transcript": nghe lại đoạn, sửa câu, bấm "Duyệt câu".
 * - Cột phải "Gán nhãn & nghĩa từ": KHOÁ cho tới khi câu bên trái được duyệt.
 *   Mở khoá rồi thì xem câu gắn nhãn, điền / sửa nghĩa từ, bấm "Duyệt nhãn".
 * - Sửa lại câu đã duyệt: bấm "Sửa" -> câu quay về chờ duyệt, nhãn của câu đó cũng phải duyệt lại.
 * - Duyệt video khi mọi câu đã duyệt cả hai phần.
 * - Phím tắt: J / K chuyển câu, Enter duyệt bước đang chờ của câu đang chọn.
 */
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { toast } from "sonner";
import { AlertTriangle, ArrowLeft, Check, CheckCircle2, ExternalLink, Lock, Play, Plus, X } from "lucide-react";
import { parseCodeSwitch, stripTags } from "../../../../utils/codeSwitch";
import { MOCK_TASK, MOCK_VIDEOS, segmentsForVideo } from "./mockData";

const ACCENT = "#15803D";
const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT = "min-w-0 h-8 px-2.5 rounded-lg border type-meta outline-none focus:border-[#15803D]";
const INPUT_OK = "border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E]";
const INPUT_EMPTY = "border-[#E0A23B] bg-[#FFF8E6]";
const PRIMARY_BTN = "h-7 px-3 rounded-lg text-white type-caption inline-flex items-center gap-1 cursor-pointer hover:opacity-90 disabled:opacity-40 disabled:cursor-not-allowed";

const formatTime = (sec) => {
  const total = Math.max(0, Math.floor(Number(sec) || 0));
  return `${String(Math.floor(total / 60)).padStart(2, "0")}:${String(total % 60).padStart(2, "0")}`;
};

// Bỏ dấu câu ở hai đầu để so khớp từ tiếng Anh với nguồn alignment
const cleanWord = (w) => w.replace(/^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$/gu, "");

// "[vi]Lối sống [en]mobility ..." -> [{ word: "Lối", lang: "vi" }, { word: "mobility", lang: "en" }, ...]
const tokensFromTagged = (tagged) =>
  parseCodeSwitch(tagged).flatMap((part) =>
    part.text.split(/\s+/).filter(Boolean).map((word) => ({ word, lang: part.lang }))
  );

// Câu gốc đổi thì tách lại từ, giữ nhãn en cho những từ trước đó đã là en
const retokenize = (text, oldTokens) => {
  const enWords = new Set(oldTokens.filter((t) => t.lang === "en").map((t) => cleanWord(t.word).toLowerCase()));
  return text.split(/\s+/).filter(Boolean).map((word) => ({
    word,
    lang: enWords.has(cleanWord(word).toLowerCase()) ? "en" : "vi",
  }));
};

// Gom các từ en liền nhau thành 1 cụm: "social media" là 1 cụm cần 1 nghĩa
const englishPhrases = (tokens) => {
  const phrases = [];
  let current = [];
  tokens.forEach((t) => {
    if (t.lang === "en") current.push(cleanWord(t.word));
    else if (current.length) {
      phrases.push(current.join(" "));
      current = [];
    }
  });
  if (current.length) phrases.push(current.join(" "));
  return phrases.filter(Boolean);
};

// Dựng lại câu gắn nhãn từ danh sách từ: [vi]Thế hệ [en]Millennial [vi]là ...
const toTaggedText = (tokens) =>
  tokens.map((t, i) => `${i === 0 || tokens[i - 1].lang !== t.lang ? `[${t.lang}]` : ""}${t.word}`).join(" ");

const sameWords = (a, b) => a.replace(/\s+/g, " ").trim() === b.replace(/\s+/g, " ").trim();

const initialSegments = (video) =>
  segmentsForVideo(video).map((s) => ({
    ...s,
    tokens: tokensFromTagged(s.taggedText),
    meanings: Object.fromEntries((s.alignment || []).map((a) => [a.source.toLowerCase(), a.target])),
    extraPairs: [], // nghĩa từ Reviewer tự thêm (không phải cụm [en] tự nhận ra)
  }));

// Bước đang chờ của 1 câu
const stageOf = (s) => (!s.transcriptApproved ? "transcript" : !s.labelApproved ? "label" : "done");
// Cụm [en] chưa có nghĩa + nghĩa tự thêm đã có từ mà chưa có nghĩa -> chưa cho duyệt nhãn
const missingMeanings = (s) => [
  ...englishPhrases(s.tokens).filter((p) => !s.meanings[p.toLowerCase()]?.trim()),
  ...s.extraPairs.filter((x) => x.source.trim() && !x.target.trim()).map((x) => x.source.trim()),
];

const FILTERS = [
  { key: "all", label: "Tất cả" },
  { key: "transcript", label: "Chờ duyệt câu" },
  { key: "label", label: "Chờ gán nhãn" },
  { key: "flag", label: "Cần xem lại", icon: AlertTriangle },
];

// Ô nhập tự giãn theo nội dung: câu dài vẫn đọc hết, không phải kéo góc, không có thanh cuộn trong ô
function AutoTextarea({ value, className = "", ...props }) {
  const ref = useRef(null);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    el.style.height = "auto";
    el.style.height = `${el.scrollHeight + 2}px`;
  }, [value]);
  return (
    <textarea
      ref={ref}
      value={value}
      rows={1}
      className={`w-full px-3 py-2 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-ui text-[#16171C] dark:text-gray-100 leading-relaxed resize-none overflow-hidden outline-none focus:border-[#15803D] focus:shadow-[0_0_0_3px_rgba(22,163,74,0.1)] ${className}`}
      {...props}
    />
  );
}

// ===== Cột trái: transcript =====
function TranscriptCell({ segment, onChange, onApprove }) {
  const approved = segment.transcriptApproved;
  return (
    <div className="p-4 flex flex-col gap-2 min-w-0">
      <div className="flex items-center gap-2">
        <button
          type="button"
          onClick={() => toast.message(`Phát đoạn ${formatTime(segment.startSec)} – ${formatTime(segment.endSec)} (mẫu)`)}
          className="inline-flex items-center gap-1 px-2 h-6 rounded-full bg-[#15803D]/10 text-[#15803D] type-caption tabular-nums cursor-pointer hover:bg-[#15803D]/15"
          aria-label={`Nghe lại đoạn ${formatTime(segment.startSec)} đến ${formatTime(segment.endSec)}`}
        >
          <Play className="w-3 h-3" /> {formatTime(segment.startSec)} – {formatTime(segment.endSec)}
        </button>
        {approved ? (
          <span className="ml-auto inline-flex items-center gap-1 h-8 type-caption text-[#15803D]">
            <CheckCircle2 className="w-3.5 h-3.5" /> Đã duyệt
          </span>
        ) : (
          <button
            type="button"
            onClick={onApprove}
            disabled={!segment.text.trim()}
            style={{ backgroundColor: ACCENT }}
            className={`ml-auto ${PRIMARY_BTN}`}
          >
            <Check className="w-3.5 h-3.5" /> Duyệt câu
          </button>
        )}
      </div>

      {segment.labelNeedsReview && segment.note && !segment.labelApproved && (
        <p className="px-3 py-2 rounded-lg bg-[#FFF8E6] type-caption text-[#8A6100] flex items-start gap-1.5">
          <AlertTriangle className="w-3.5 h-3.5 mt-0.5 shrink-0" /> {segment.note}
        </p>
      )}

      <AutoTextarea
        value={segment.text}
        onChange={(e) => {
          const tokens = retokenize(e.target.value, segment.tokens);
          // Sửa câu đã duyệt -> phải duyệt lại câu (và nhãn)
          const reset = approved ? { transcriptApproved: false, labelApproved: false } : {};
          onChange({ text: e.target.value, tokens, taggedText: toTaggedText(tokens), ...reset });
        }}
        aria-label={`Transcript câu ${segment.id}`}
      />
    </div>
  );
}

// ===== Cột phải: gán nhãn + nghĩa từ (khoá khi câu chưa duyệt) =====
function LabelCell({ segment, suggestions, onChange, onApprove }) {
  if (!segment.transcriptApproved) {
    return (
      <div className="p-4 h-full">
        <div className="h-full min-h-[110px] rounded-xl border border-dashed border-[#E5E2D8] dark:border-gray-700 bg-[#FAF9F5] dark:bg-[#25272E]/40 flex flex-col items-center justify-center gap-1.5 text-center px-4">
          <Lock className="w-4 h-4 text-[#9A9CA3]" aria-hidden="true" />
          <p className="type-meta text-[#6E7078]">Duyệt câu transcript trước để gán nhãn và thêm nghĩa</p>
        </div>
      </div>
    );
  }

  const approved = segment.labelApproved;
  return <LabelEditor segment={segment} approved={approved} suggestions={suggestions} onChange={onChange} onApprove={onApprove} />;
}

// Ít cặp thì 1 cột, nhiều cặp xếp 2 cột cho gọn
const TWO_COLUMNS_FROM = 4;

/**
 * Gán nhãn + nghĩa từ của 1 câu (đã mở khoá).
 * - Câu gắn nhãn: ô tự giãn, luôn sửa trực tiếp được.
 * - Nghĩa từ: tiêu đề có số đếm "7/9"; từ 4 cặp xếp 2 cột. Nhãn đã duyệt vẫn sửa được ngay; sửa thì phải duyệt lại.
 * - Enter trong ô nghĩa: ô trống thì lấy gợi ý (nếu có), rồi nhảy sang ô trống kế tiếp / nút Duyệt nhãn.
 * - Gợi ý nghĩa đã dùng ở câu khác cho cùng từ (vd "remote" -> "từ xa").
 * - Nút Duyệt nhãn ở cuối ô; còn thiếu thì ghi "Còn thiếu N nghĩa", bấm để nhảy tới ô trống đầu tiên.
 */
function LabelEditor({ segment, approved, suggestions, onChange, onApprove }) {
  const boxRef = useRef(null);
  const approveRef = useRef(null);
  // Sửa nhãn / nghĩa của câu đã duyệt -> phải duyệt lại nhãn
  const edit = (patch) => onChange(approved ? { ...patch, labelApproved: false } : patch);

  // Gộp cụm [en] tự nhận ra và nghĩa tự thêm thành 1 danh sách
  const items = [
    ...englishPhrases(segment.tokens).map((p) => ({
      kind: "auto",
      key: p.toLowerCase(),
      source: p,
      target: segment.meanings[p.toLowerCase()] || "",
    })),
    ...segment.extraPairs.map((x, i) => ({ kind: "extra", index: i, key: `extra-${i}`, source: x.source, target: x.target })),
  ];
  const counted = items.filter((it) => it.source.trim());
  const filled = counted.filter((it) => it.target.trim()).length;
  const missing = counted.length - filled;
  const twoColumns = items.length >= TWO_COLUMNS_FROM;

  const setTarget = (it, value) =>
    it.kind === "auto"
      ? edit({ meanings: { ...segment.meanings, [it.key]: value } })
      : edit({ extraPairs: segment.extraPairs.map((y, k) => (k === it.index ? { ...y, target: value } : y)) });
  const setExtraSource = (it, value) =>
    edit({ extraPairs: segment.extraPairs.map((y, k) => (k === it.index ? { ...y, source: value } : y)) });
  const removeExtra = (it) => edit({ extraPairs: segment.extraPairs.filter((_, k) => k !== it.index) });
  const addExtra = () => edit({ extraPairs: [...segment.extraPairs, { source: "", target: "" }] });

  const suggestionFor = (it) => {
    if (it.target.trim() || !it.source.trim()) return null;
    const hit = suggestions.get(it.source.trim().toLowerCase());
    return hit && hit.segmentId !== segment.id ? hit.target : null;
  };

  // Ô nghĩa còn trống đầu tiên (sau ô hiện tại nếu có), hết thì về nút Duyệt nhãn
  const focusNextEmpty = (fromEl) => {
    const inputs = [...(boxRef.current?.querySelectorAll("input[data-meaning]") || [])];
    const start = fromEl ? inputs.indexOf(fromEl) + 1 : 0;
    const next = [...inputs.slice(start), ...inputs.slice(0, start)].find((el) => el !== fromEl && !el.value.trim());
    if (next) next.focus();
    else approveRef.current?.focus();
  };

  const onMeaningKey = (e, it) => {
    if (e.key !== "Enter") return;
    e.preventDefault();
    const hint = suggestionFor(it);
    if (hint && !e.currentTarget.value.trim()) setTarget(it, hint);
    const el = e.currentTarget;
    // đợi giá trị cập nhật rồi mới tìm ô trống kế tiếp
    requestAnimationFrame(() => focusNextEmpty(el));
  };

  // Từ tiếng Anh co theo độ dài (tối đa ~110px) để ô nghĩa còn rộng
  const pairLabel = "shrink-0 max-w-[110px] type-meta text-[#15803D] truncate";

  return (
    <div ref={boxRef} className="p-4 flex flex-col gap-2.5 min-w-0">
      {/* Câu gắn nhãn */}
      <div className="flex flex-col gap-1">
        <AutoTextarea
          value={segment.taggedText}
          onChange={(e) => edit({ taggedText: e.target.value, tokens: tokensFromTagged(e.target.value) })}
          aria-label={`Câu gắn nhãn ${segment.id}`}
        />
        {sameWords(stripTags(segment.taggedText), segment.text) ? (
          <p className="type-caption text-[#9A9CA3]">Gõ [en] trước từ tiếng Anh, [vi] trước từ tiếng Việt.</p>
        ) : (
          <p className="type-caption text-[#A16207] inline-flex items-center gap-1">
            <AlertTriangle className="w-3.5 h-3.5 shrink-0" /> Chữ trong câu gắn nhãn đang khác câu gốc.
          </p>
        )}
      </div>

      {/* Nghĩa từ */}
      <div className="rounded-xl border border-[#E5E2D8] dark:border-gray-700 overflow-hidden">
        <div className="px-3 py-1.5 flex items-center gap-2 bg-[#FAF9F5] dark:bg-[#25272E]/40 border-b border-[#F0EEE6] dark:border-gray-800">
          <span className="type-caption text-[#6E7078]">Nghĩa từ</span>
          {counted.length > 0 && (
            <span className={`type-caption tabular-nums ${missing ? "text-[#A16207]" : "text-[#15803D]"}`}>
              {filled}/{counted.length}
            </span>
          )}
        </div>

        {items.length > 0 && (
          <ul className={`grid ${twoColumns ? "lg:grid-cols-2" : ""} gap-px bg-[#F0EEE6] dark:bg-gray-800`}>
            {items.map((it, idx) => {
              const hint = suggestionFor(it);
              const empty = it.source.trim() && !it.target.trim();
              return (
                <li
                  key={it.key}
                  className={`bg-white dark:bg-[#1C1D22] px-3 py-1.5 flex flex-col gap-0.5 min-w-0 ${
                    twoColumns && items.length % 2 === 1 && idx === items.length - 1 ? "lg:col-span-2" : ""
                  }`}
                >
                  <div className="flex items-center gap-2 min-w-0">
                    {it.kind === "auto" ? (
                      <span className={pairLabel} title={it.source}>{it.source}</span>
                    ) : (
                      <input
                        value={it.source}
                        onChange={(e) => setExtraSource(it, e.target.value)}
                        placeholder="Từ / cụm từ"
                        aria-label="Từ cần thêm nghĩa"
                        autoFocus={it.index === segment.extraPairs.length - 1 && !it.source && !it.target}
                        className={`${INPUT} shrink-0 w-[96px] ${INPUT_OK}`}
                      />
                    )}
                    <span className="text-[#9A9CA3]" aria-hidden="true">→</span>
                    <input
                      data-meaning
                      value={it.target}
                      onChange={(e) => setTarget(it, e.target.value)}
                      onKeyDown={(e) => onMeaningKey(e, it)}
                      placeholder={hint ? `Gợi ý: ${hint}` : "Nghĩa tiếng Việt"}
                      aria-label={`Nghĩa tiếng Việt của ${it.source || "từ mới"}`}
                      className={`${INPUT} flex-1 ${empty ? INPUT_EMPTY : INPUT_OK}`}
                    />
                    {it.kind === "extra" && (
                      <button
                        type="button"
                        onClick={() => removeExtra(it)}
                        aria-label="Xoá nghĩa từ này"
                        className="shrink-0 p-1 rounded-md text-[#9A9CA3] hover:text-[#B42318] hover:bg-[#FDECEC] cursor-pointer"
                      >
                        <X className="w-3.5 h-3.5" />
                      </button>
                    )}
                  </div>
                  {hint && (
                    <button
                      type="button"
                      onClick={() => setTarget(it, hint)}
                      className="self-end type-caption text-[#15803D] hover:underline cursor-pointer"
                    >
                      Dùng “{hint}” (đã dùng ở câu khác)
                    </button>
                  )}
                </li>
              );
            })}
          </ul>
        )}

        {/* Cuối ô: thêm nghĩa + nút duyệt nhãn ngay chỗ vừa điền xong */}
        <div className={`px-3 py-2 flex items-center gap-2 ${items.length ? "border-t border-[#F0EEE6] dark:border-gray-800" : ""}`}>
          <button
            type="button"
            onClick={addExtra}
            className="type-caption text-[#15803D] inline-flex items-center gap-1 hover:underline cursor-pointer"
          >
            <Plus className="w-3.5 h-3.5" /> Thêm nghĩa từ
          </button>
          {approved ? (
            <span className="ml-auto inline-flex items-center gap-1 h-7 type-caption text-[#15803D]">
              <CheckCircle2 className="w-3.5 h-3.5" /> Nhãn đã duyệt
            </span>
          ) : missing > 0 ? (
            <button
              ref={approveRef}
              type="button"
              onClick={() => focusNextEmpty(null)}
              className="ml-auto h-7 px-3 rounded-lg border border-[#E0A23B] bg-[#FFF8E6] text-[#8A6100] type-caption inline-flex items-center gap-1 cursor-pointer hover:bg-[#FFF1CC]"
            >
              Còn thiếu {missing} nghĩa
            </button>
          ) : (
            <button
              ref={approveRef}
              type="button"
              onClick={onApprove}
              style={{ backgroundColor: ACCENT }}
              className={`ml-auto ${PRIMARY_BTN}`}
            >
              <Check className="w-3.5 h-3.5" /> Duyệt nhãn
            </button>
          )}
        </div>
      </div>
    </div>
  );
}

export default function ReviewSourceVideoSample() {
  // Mở từ danh sách video: /reviewer/source-video-sample/:videoId (mỗi video có bộ câu mẫu riêng, khớp tiến độ ở danh sách)
  const { videoId } = useParams();
  const video = MOCK_VIDEOS.find((v) => String(v.id) === videoId) ?? MOCK_VIDEOS[0];
  const [segments, setSegments] = useState(() => initialSegments(video));
  const [activeId, setActiveId] = useState(() => segments.find((s) => !s.labelApproved)?.id ?? 1);
  const [filter, setFilter] = useState("all");
  // Đo thanh trên cùng (đang dính) để đầu bảng dính ngay bên dưới nó khi cuộn
  const stickyRef = useRef(null);
  const [columnTop, setColumnTop] = useState(0);
  const headRowRef = useRef(null);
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

  // Nghĩa đã dùng trong video: từ (chữ thường) -> { target, segmentId } để gợi ý cho câu khác
  const suggestions = useMemo(() => {
    const map = new Map();
    segments.forEach((s) => {
      Object.entries(s.meanings).forEach(([k, v]) => v?.trim() && !map.has(k) && map.set(k, { target: v.trim(), segmentId: s.id }));
      s.extraPairs.forEach((x) => {
        const k = x.source.trim().toLowerCase();
        if (k && x.target.trim() && !map.has(k)) map.set(k, { target: x.target.trim(), segmentId: s.id });
      });
    });
    return map;
  }, [segments]);

  const transcriptDone = segments.filter((s) => s.transcriptApproved).length;
  const labelDone = segments.filter((s) => s.labelApproved).length;
  const canApprove = labelDone === segments.length;

  const counts = useMemo(
    () => ({
      all: segments.length,
      transcript: segments.filter((s) => stageOf(s) === "transcript").length,
      label: segments.filter((s) => stageOf(s) === "label").length,
      flag: segments.filter((s) => s.labelNeedsReview && stageOf(s) !== "done").length,
    }),
    [segments]
  );

  const visible = useMemo(() => {
    if (filter === "flag") return segments.filter((s) => s.labelNeedsReview && stageOf(s) !== "done");
    if (filter === "all") return segments;
    return segments.filter((s) => stageOf(s) === filter);
  }, [segments, filter]);

  const update = useCallback((id, patch) => {
    setSegments((prev) => prev.map((s) => (s.id === id ? { ...s, ...patch } : s)));
  }, []);

  const select = useCallback((id) => {
    setActiveId(id);
    document.getElementById(`segment-${id}`)?.scrollIntoView({ behavior: "smooth", block: "nearest" });
  }, []);

  const approveTranscript = useCallback((id) => update(id, { transcriptApproved: true }), [update]);
  const approveLabel = useCallback(
    (id) => {
      update(id, { labelApproved: true });
      const next = segments.find((s) => s.id > id && !s.labelApproved) || segments.find((s) => s.id !== id && !s.labelApproved);
      if (next) select(next.id);
    },
    [segments, update, select]
  );
  // Sửa lại câu đã duyệt -> cả câu và nhãn quay về chờ duyệt

  // Phím tắt: J / K chuyển câu, Enter duyệt bước đang chờ (bỏ qua khi đang gõ hoặc đang focus nút)
  useEffect(() => {
    const onKey = (e) => {
      if (["INPUT", "TEXTAREA", "BUTTON"].includes(e.target.tagName)) return;
      const index = visible.findIndex((s) => s.id === activeId);
      if (e.key === "j" && index < visible.length - 1) select(visible[index + 1].id);
      else if (e.key === "k" && index > 0) select(visible[index - 1].id);
      else if (e.key === "Enter") {
        const seg = segments.find((s) => s.id === activeId);
        if (!seg) return;
        if (stageOf(seg) === "transcript" && seg.text.trim()) approveTranscript(seg.id);
        else if (stageOf(seg) === "label" && missingMeanings(seg).length === 0) approveLabel(seg.id);
      } else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [visible, segments, activeId, select, approveTranscript, approveLabel]);

  return (
    <div className="space-y-3">
      {/* Thanh trên cùng: quay lại, tên video, tiến độ 2 bước, nút duyệt video */}
      {/* Lớp dính phủ cả phần đệm của vùng cuộn (cùng màu nền trang) để nội dung không lộ phía trên khi cuộn */}
      <div
        ref={stickyRef}
        className="sticky -top-4 sm:-top-6 lg:-top-8 z-20 -mt-4 sm:-mt-6 lg:-mt-8 pt-4 sm:pt-6 lg:pt-8 bg-[#F7F5EF] dark:bg-[#0F172A]"
      >
      <div className={`${CARD} px-5 py-3 flex flex-wrap items-center gap-x-6 gap-y-2 shadow-[0_4px_12px_rgba(16,17,20,0.06)]`}>
        <div className="min-w-0 flex-1">
          <Link to="/reviewer/source-video-sample" className="inline-flex items-center gap-1 type-caption text-[#6E7078] hover:text-[#15803D]">
            <ArrowLeft className="w-3.5 h-3.5" /> {MOCK_TASK.name}
          </Link>
          {/* Tên video + link YouTube (mở tab mới) để xem lại video gốc khi duyệt */}
          <div className="flex items-center gap-2 min-w-0">
            <h1 className="type-card-title text-[#16171C] dark:text-gray-100 truncate" title={video.title}>{video.title}</h1>
            <a
              href={video.youtubeUrl}
              target="_blank"
              rel="noopener noreferrer"
              className="shrink-0 inline-flex items-center gap-1 type-caption text-[#15803D] hover:underline"
            >
              YouTube <ExternalLink className="w-3.5 h-3.5" />
            </a>
          </div>
        </div>
        {[
          { label: "Câu đã duyệt", value: transcriptDone },
          { label: "Nhãn đã duyệt", value: labelDone },
        ].map((p) => (
          <div key={p.label} className="w-40">
            <div className="flex justify-between type-caption text-[#6E7078] mb-1">
              <span>{p.label}</span>
              <span className="tabular-nums">{p.value}/{segments.length}</span>
            </div>
            <div className="h-1.5 rounded-full bg-[#F0EEE6] overflow-hidden">
              <div className="h-full rounded-full transition-all" style={{ width: `${(p.value / segments.length) * 100}%`, backgroundColor: ACCENT }} />
            </div>
          </div>
        ))}
        <button
          type="button"
          onClick={() => canApprove && toast.success("Đã duyệt video (mẫu - không lưu).")}
          disabled={!canApprove}
          title={canApprove ? undefined : `Còn ${segments.length - labelDone} câu chưa duyệt xong`}
          style={{ backgroundColor: ACCENT }}
          className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
        >
          <CheckCircle2 className="w-4 h-4" /> Duyệt video
        </button>
      </div>
      </div>

      {/* Lọc + phím tắt */}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div role="tablist" aria-label="Lọc câu" className={`${CARD} p-1.5 inline-flex flex-wrap gap-1`}>
          {FILTERS.map((f) => {
            const active = filter === f.key;
            const Icon = f.icon;
            return (
              <button
                key={f.key}
                type="button"
                role="tab"
                aria-selected={active}
                onClick={() => setFilter(f.key)}
                className={`h-8 px-3 rounded-lg type-meta inline-flex items-center gap-1.5 cursor-pointer transition-colors ${
                  active ? "bg-[#15803D]/10 text-[#15803D]" : "text-[#6E7078] hover:bg-[#F7F5EF]"
                }`}
              >
                {Icon && <Icon className="w-3.5 h-3.5" />}
                {f.label}
                <span className="tabular-nums text-[11px] opacity-70">{counts[f.key]}</span>
              </button>
            );
          })}
        </div>
      </div>

      {/* Bảng câu 2 cột */}
      <div className={CARD}>
        {/* Đầu bảng dính ngay dưới thanh trên cùng */}
        <div
          className="hidden md:grid grid-cols-[48px_minmax(0,1fr)_minmax(0,1fr)] sticky z-10 rounded-t-2xl bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#E5E2D8] dark:border-gray-800 type-label text-[#6E7078]"
          ref={headRowRef}
          style={{ top: columnTop }}
        >
          <div className="px-4 py-2">#</div>
          <div className="px-4 py-2">Transcript</div>
          <div className="px-4 py-2 border-l border-[#E5E2D8] dark:border-gray-800">Gán nhãn &amp; nghĩa</div>
        </div>

        {visible.length === 0 ? (
          <div className="py-12 text-center">
            <CheckCircle2 className="w-8 h-8 mx-auto mb-2" style={{ color: ACCENT }} />
            <p className="type-ui text-[#16171C] dark:text-gray-100">Không còn câu nào ở mục này.</p>
          </div>
        ) : (
          visible.map((s) => {
            const active = s.id === activeId;
            const stage = stageOf(s);
            return (
              <div
                key={s.id}
                id={`segment-${s.id}`}
                onClick={() => setActiveId(s.id)}
                className={`grid grid-cols-1 md:grid-cols-[48px_minmax(0,1fr)_minmax(0,1fr)] border-b last:border-b-0 last:rounded-b-2xl border-[#E5E2D8] dark:border-gray-800 transition-colors ${
                  active ? "bg-[#15803D]/[0.03] shadow-[inset_3px_0_0_#15803D]" : ""
                }`}
              >
                {/* Số câu dính cùng câu gốc khi cuộn trong hàng dài (không bị trôi mất số) */}
                <div className="px-4 pt-4 flex md:flex-col items-center gap-1.5 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                  <span className="type-label text-[#16171C] dark:text-gray-100 tabular-nums">{s.id}</span>
                  {s.labelNeedsReview && stage !== "done" && (
                    <AlertTriangle className="w-4 h-4 text-[#C27C0E]" aria-label="Cần xem lại" />
                  )}
                </div>

                {/* Câu gốc bám theo khi cuộn trong hàng dài -> điền nghĩa ở cuối vẫn thấy câu để đối chiếu */}
                <div className="min-w-0 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                  <TranscriptCell
                    segment={s}
                    onChange={(patch) => update(s.id, patch)}
                    onApprove={() => approveTranscript(s.id)}
                  />
                </div>

                <div className="min-w-0 md:border-l border-t md:border-t-0 border-[#E5E2D8] dark:border-gray-800">
                  <LabelCell
                    segment={s}
                    suggestions={suggestions}
                    onChange={(patch) => update(s.id, patch)}
                    onApprove={() => approveLabel(s.id)}
                  />
                </div>
              </div>
            );
          })
        )}
      </div>
    </div>
  );
}
