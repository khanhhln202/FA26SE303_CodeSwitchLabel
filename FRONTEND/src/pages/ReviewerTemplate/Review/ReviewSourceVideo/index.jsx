import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { useSearchParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import {
  AlertTriangle,
  ArrowLeft,
  Check,
  CheckCircle2,
  Clapperboard,
  ExternalLink,
  Loader2,
  Lock,
  Pause,
  Play,
  Plus,
  X,
} from "lucide-react";
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT } from "../../../../constants/theme";
import {
  approveCombinedSourceVideoApi,
  claimNextSourceVideoApi,
  getReviewerProgressApi,
  getSourceVideoQualityChecklistApi,
  getTaskVideosApi,
  saveCombinedSourceVideoReviewApi,
  setSourceSegmentProgressApi,
} from "../../../../services/reviewerApi";
import Loading from "../../../../components/Loading/Loading";
import ErrorState from "../../../../components/ErrorState/ErrorState";
import { parseCodeSwitch, stripTags } from "../../../../utils/codeSwitch";
import { CLAIM_SOURCE_VIDEO_API, GET_REVIEWER_PROGRESS_API, GET_TASK_VIDEOS_API } from "../../../../utils/queryKey";
import VideoList from "./VideoList";

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT = "min-w-0 h-8 px-2.5 rounded-lg border type-meta outline-none focus:border-[#15803D]";
const INPUT_OK = "border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] text-[#16171C] dark:text-gray-100";
const INPUT_EMPTY = "border-[#E0A23B] bg-[#FFF8E6] text-[#16171C]";
const PRIMARY_BTN =
  "h-7 px-3 rounded-lg text-white type-caption inline-flex items-center gap-1 cursor-pointer hover:opacity-90 disabled:opacity-40 disabled:cursor-not-allowed";

const formatTime = (sec) => {
  const total = Math.max(0, Math.floor(Number(sec) || 0));
  return `${String(Math.floor(total / 60)).padStart(2, "0")}:${String(total % 60).padStart(2, "0")}`;
};

const isClaimLost = (error) => {
  const code = error?.cause?.response?.data?.code || error?.response?.data?.code;
  return ["source_video_not_in_review", "source_video_not_claimed", "source_video_not_found"].includes(code);
};

const normalizeLabelText = (text) => String(text ?? "").normalize("NFC")
  .replace(/[\p{P}\p{White_Space}]+/gu, " ").trim();

// "[vi]Lối sống [en]mobility ..." -> [{ word: "Lối", lang: "vi" }, { word: "mobility", lang: "en" }, ...]
const tokensFromTagged = (tagged) => {
  if (!tagged) return [];
  return parseCodeSwitch(tagged).flatMap((part) =>
    normalizeLabelText(part.text).split(" ").filter(Boolean).map((word) => ({ word, lang: part.lang }))
  );
};

// Gom các từ tiếng Anh liền nhau để chia hàng Alignment theo các cặp đã có.
const englishPhrases = (tokens) => {
  const phrases = [];
  let current = [];
  tokens.forEach((t) => {
    if (t.lang === "en") current.push(t.word);
    else if (current.length) {
      phrases.push(current.join(" "));
      current = [];
    }
  });
  if (current.length) phrases.push(current.join(" "));
  return phrases.filter(Boolean);
};

const alignmentKey = (source) => normalizeLabelText(source).toLowerCase();

// Keep suggested phrases intact and group consecutive English words that still need a translation.
const alignmentPhrases = (tokens, meanings) => englishPhrases(tokens).flatMap((phrase) => {
  const words = phrase.split(" ");
  const rows = [];
  let missing = [];
  const flush = () => {
    if (missing.length) rows.push(missing.join(" "));
    missing = [];
  };
  for (let start = 0; start < words.length;) {
    let end = words.length;
    while (end > start && !Object.hasOwn(meanings, alignmentKey(words.slice(start, end).join(" ")))) end--;
    if (end === start) {
      missing.push(words[start++]);
    } else {
      flush();
      rows.push(words.slice(start, end).join(" "));
      start = end;
    }
  }
  flush();
  return rows;
});

const editedRelation = (source, target) =>
  source.trim() === target.trim() ? "proper_noun" : "semantic_equivalent";

const sameWords = (a, b) => normalizeLabelText(a) === normalizeLabelText(b);

const mapServerSegment = (s) => {
  const taggedText = s.taggedText ?? "";
  const tokens = taggedText ? tokensFromTagged(taggedText) : tokensFromTagged(s.text ? `[vi]${s.text}` : "");
  const pairs = (s.alignment || []).filter((a) => a.source || a.target).map((a) => ({
    source: a.source || "",
    target: a.target || "",
    relation: a.relation || editedRelation(a.source || "", a.target || ""),
  }));
  const candidates = Object.fromEntries(pairs.map((a) => [alignmentKey(a.source), a]));
  const autoSet = new Set(alignmentPhrases(tokens, candidates).map(alignmentKey));
  const meanings = Object.create(null);
  const extraPairs = [];
  pairs.forEach((a) => {
    const key = alignmentKey(a.source);
    if (key && autoSet.has(key) && !Object.hasOwn(meanings, key)) {
      meanings[key] = a;
    } else {
      extraPairs.push(a);
    }
  });
  return {
    id: s.sourceSegmentId,
    position: s.position,
    startSec: Number(s.startSec) || 0,
    endSec: Number(s.endSec) || 0,
    text: s.text ?? "",
    taggedText,
    tokens,
    meanings,
    extraPairs,
    translationSuggestions: s.translationSuggestions ?? [],
    labelNeedsReview: Boolean(s.labelNeedsReview),
    transcriptApproved: Boolean(s.transcriptCompleted),
    labelApproved: Boolean(s.labelsCompleted),
  };
};

const buildAlignmentPayload = (seg) => {
  const list = [];
  const seen = new Set();
  for (const p of alignmentPhrases(seg.tokens, seg.meanings)) {
    const key = alignmentKey(p);
    if (seen.has(key)) continue;
    seen.add(key);
    const pair = Object.hasOwn(seg.meanings, key) ? seg.meanings[key] : null;
    const target = pair?.target.trim();
    if (target) {
      list.push({ source: p, target: pair.relation === "proper_noun" ? p : target, relation: pair.relation });
    }
  }
  for (const ex of seg.extraPairs) {
    const source = (ex.source || "").trim();
    const target = (ex.target || "").trim();
    if (source && target) {
      list.push({ source, target: ex.relation === "proper_noun" ? source : target, relation: ex.relation });
    }
  }
  return list;
};

const stageOf = (s) => (!s.transcriptApproved ? "transcript" : !s.labelApproved ? "label" : "done");

const missingMeanings = (s) => [
  ...alignmentPhrases(s.tokens, s.meanings).filter((p) => !s.meanings[alignmentKey(p)]?.target?.trim()),
  ...s.extraPairs.filter((x) => x.source.trim() && !x.target.trim()).map((x) => x.source.trim()),
];

const segmentValidationError = (s) => {
  if (!normalizeLabelText(s.text)) return "Chưa có nội dung câu gốc";
  if (s.transcriptApproved && s.taggedText.trim() && !sameWords(stripTags(s.taggedText), s.text)) {
    return "Chữ trong câu gắn nhãn đang khác câu gốc";
  }
  return null;
};

const FILTERS = [
  { key: "all", label: "Tất cả" },
  { key: "transcript", label: "Chờ duyệt câu" },
  { key: "label", label: "Chờ gán nhãn" },
  { key: "flag", label: "Cần xem lại", icon: AlertTriangle },
];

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
function TranscriptCell({ segment, isPlaying, hasAudio, busy, onTogglePlay, onChange, onApprove }) {
  const approved = segment.transcriptApproved;
  return (
    <div className="p-4 flex flex-col gap-2 min-w-0">
      <div className="flex items-center gap-2">
        <button
          type="button"
          onClick={(e) => {
            e.stopPropagation();
            onTogglePlay();
          }}
          disabled={!hasAudio}
          title={hasAudio ? undefined : "Chưa có file âm thanh"}
          className={`inline-flex items-center gap-1 px-2 h-6 rounded-full type-caption tabular-nums cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed transition-colors ${
            isPlaying ? "bg-[#15803D] text-white" : "bg-[#15803D]/10 text-[#15803D] hover:bg-[#15803D]/15"
          }`}
          aria-label={`${isPlaying ? "Dừng nghe" : "Nghe lại"} đoạn ${formatTime(segment.startSec)} đến ${formatTime(segment.endSec)}`}
        >
          {isPlaying ? <Pause className="w-3 h-3" /> : <Play className="w-3 h-3" />}
          {formatTime(segment.startSec)} – {formatTime(segment.endSec)}
        </button>
        {approved ? (
          <span className="ml-auto inline-flex items-center gap-1 h-8 type-caption text-[#15803D]">
            <CheckCircle2 className="w-3.5 h-3.5" /> Đã duyệt
          </span>
        ) : (
          <button
            type="button"
            onClick={(e) => {
              e.stopPropagation();
              onApprove();
            }}
            disabled={!normalizeLabelText(segment.text) || busy}
            style={{ backgroundColor: ACCENT }}
            className={`ml-auto ${PRIMARY_BTN}`}
          >
            {busy ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Check className="w-3.5 h-3.5" />}
            Duyệt câu
          </button>
        )}
      </div>

      {segment.labelNeedsReview && !segment.labelApproved && (
        <p className="px-3 py-2 rounded-lg bg-[#FFF8E6] type-caption text-[#8A6100] flex items-start gap-1.5">
          <AlertTriangle className="w-3.5 h-3.5 mt-0.5 shrink-0" /> Nhãn tự động cần kiểm tra lại trước khi duyệt.
        </p>
      )}

      <AutoTextarea
        value={segment.text}
        onChange={(e) => {
          const nextText = e.target.value;
          onChange({
            text: nextText,
            tokens: tokensFromTagged(`[vi]${nextText}`),
            taggedText: "",
            meanings: {},
            extraPairs: [],
            translationSuggestions: [],
            transcriptApproved: false,
            labelApproved: false,
          });
        }}
        aria-label={`Transcript câu ${segment.position}`}
      />
    </div>
  );
}

// ===== Cột phải: gán nhãn + nghĩa từ (khoá khi câu chưa duyệt) =====
function LabelCell({ segment, suggestions, busy, onChange, onApprove }) {
  if (!segment.transcriptApproved) {
    return (
      <div className="p-4 h-full flex flex-col gap-3">
        {segment.translationSuggestions.length > 0 && (
          <aside className="p-3 rounded-xl bg-[#FAF9F5] dark:bg-[#25272E]">
            <p className="type-label mb-2">Gợi ý đối chiếu · chưa áp dụng</p>
            <ul className="type-meta space-y-1">
              {segment.translationSuggestions.map((hint) => (
                <li key={hint.source}>
                  {hint.replacement ? (
                    <span className="text-[#A16207] dark:text-amber-300">
                      Nghe lại “{hint.transcriptSpan}”. Có thể là “{hint.replacement}” ({hint.target}).
                    </span>
                  ) : <><strong>{hint.source}</strong> → {hint.target}</>}
                </li>
              ))}
            </ul>
          </aside>
        )}
        <div className="flex-1 min-h-[110px] rounded-xl border border-dashed border-[#E5E2D8] dark:border-gray-700 bg-[#FAF9F5] dark:bg-[#25272E]/40 flex flex-col items-center justify-center gap-1.5 text-center px-4">
          <Lock className="w-4 h-4 text-[#9A9CA3]" aria-hidden="true" />
          <p className="type-meta text-[#6E7078]">Duyệt câu transcript trước để gán nhãn và thêm nghĩa</p>
        </div>
      </div>
    );
  }

  return (
    <LabelEditor
      segment={segment}
      approved={segment.labelApproved}
      suggestions={suggestions}
      busy={busy}
      onChange={onChange}
      onApprove={onApprove}
    />
  );
}

const TWO_COLUMNS_FROM = 4;

function LabelEditor({ segment, approved, suggestions, busy, onChange, onApprove }) {
  const boxRef = useRef(null);
  const approveRef = useRef(null);
  const edit = (patch) => onChange(approved ? { ...patch, labelApproved: false } : patch);

  const items = [
    ...alignmentPhrases(segment.tokens, segment.meanings).map((p) => ({
      kind: "auto",
      key: alignmentKey(p),
      source: p,
      target: segment.meanings[alignmentKey(p)]?.target || "",
    })),
    ...segment.extraPairs.map((x, i) => ({
      kind: "extra",
      index: i,
      key: `extra-${i}`,
      source: x.source,
      target: x.target,
    })),
  ];
  const counted = items.filter((it) => it.source.trim());
  const filled = counted.filter((it) => it.target.trim()).length;
  const missing = counted.length - filled;
  const twoColumns = items.length >= TWO_COLUMNS_FROM;
  const textMismatch = !sameWords(stripTags(segment.taggedText), segment.text);

  const setTarget = (it, value) => {
    const pair = { source: it.source, target: value, relation: editedRelation(it.source, value) };
    return it.kind === "auto"
      ? edit({ meanings: { ...segment.meanings, [it.key]: pair } })
      : edit({ extraPairs: segment.extraPairs.map((y, k) => (k === it.index ? pair : y)) });
  };
  const setExtraSource = (it, value) =>
    edit({ extraPairs: segment.extraPairs.map((y, k) => (
      k === it.index ? { ...y, source: value, relation: editedRelation(value, y.target) } : y
    )) });
  const removeExtra = (it) => edit({ extraPairs: segment.extraPairs.filter((_, k) => k !== it.index) });
  const addExtra = () => edit({ extraPairs: [...segment.extraPairs, { source: "", target: "" }] });

  const suggestionFor = (it) => {
    if (it.target.trim() || !it.source.trim()) return null;
    const hit = suggestions.get(alignmentKey(it.source));
    return hit && hit.segmentId !== segment.id ? hit.target : null;
  };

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
    requestAnimationFrame(() => focusNextEmpty(el));
  };

  const pairLabel = "shrink-0 max-w-[110px] type-meta text-[#15803D] truncate";

  return (
    <div ref={boxRef} className="p-4 flex flex-col gap-2.5 min-w-0">
      <div className="flex flex-col gap-1">
        <AutoTextarea
          value={segment.taggedText}
          onChange={(e) => edit({ taggedText: e.target.value, tokens: tokensFromTagged(e.target.value) })}
          aria-label={`Câu gắn nhãn ${segment.position}`}
        />
        {!textMismatch ? (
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

        {!approved && segment.translationSuggestions.filter((entry) => entry.source.includes(" ")).map((entry) => (
          <p key={entry.source} className="px-3 py-1 type-caption">
            Gợi ý theo cụm từ: {entry.source} → {entry.target}
          </p>
        ))}
        {items.length > 0 && (
          <ul className={`grid ${twoColumns ? "lg:grid-cols-2" : ""} gap-px bg-[#F0EEE6] dark:bg-gray-800`}>
            {items.map((it, idx) => {
              const hint = suggestionFor(it);
              const correction = !approved && it.target.trim() === it.source.trim()
                ? segment.translationSuggestions.find((entry) => entry.source === it.source)
                : null;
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
                      <span className={pairLabel} title={it.source}>
                        {it.source}
                      </span>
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
                  {correction && (correction.replacement ? (
                    <span className="type-caption text-[#A16207]">Nghe lại “{correction.transcriptSpan}” · có thể là “{correction.replacement}” ({correction.target}).</span>
                  ) : (
                    <button type="button" disabled={busy} onClick={() => setTarget(it, correction.target)}
                      className="self-end type-caption text-[#15803D] hover:underline cursor-pointer">
                      Dùng nghĩa “{correction.target}”
                    </button>
                  ))}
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
              disabled={textMismatch || !segment.taggedText.trim() || busy}
              style={{ backgroundColor: ACCENT }}
              className={`ml-auto ${PRIMARY_BTN}`}
            >
              {busy ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Check className="w-3.5 h-3.5" />}
              Duyệt nhãn
            </button>
          )}
        </div>
      </div>
    </div>
  );
}

// ===== Modal xác nhận checklist chất lượng khi duyệt video =====
function ChecklistModal({ checklist, initialResults, onClose, onConfirm, approving }) {
  const items = checklist?.items ?? [];
  const [results, setResults] = useState(() =>
    Object.fromEntries(items.map((it) => [it.id, initialResults?.[it.id] ?? true]))
  );
  const allChecked = items.length > 0 && items.every((it) => results[it.id] === true);

  return (
    <div className="fixed inset-0 z-50 bg-black/40 flex items-center justify-center p-4" role="dialog" aria-modal="true" aria-labelledby="checklist-title">
      <div className={`${CARD} w-full max-w-lg p-5 space-y-4`}>
        <div className="flex items-start justify-between gap-3">
          <div>
            <h2 id="checklist-title" className="type-card-title text-[#16171C] dark:text-gray-100">
              Xác nhận chất lượng video
            </h2>
            <p className="type-meta text-[#6E7078] dark:text-gray-400 mt-0.5">
              Xác nhận các tiêu chí trước khi hoàn tất và cắt clip âm thanh.
            </p>
          </div>
          <button
            type="button"
            onClick={onClose}
            disabled={approving}
            aria-label="Đóng"
            className="p-1 rounded-lg text-[#9A9CA3] hover:text-[#16171C] cursor-pointer"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <ul className="space-y-2">
          {items.map((it) => (
            <li key={it.id}>
              <label className="flex items-start gap-2.5 p-2.5 rounded-xl border border-[#E5E2D8] dark:border-gray-700 cursor-pointer hover:bg-[#FAF9F5] dark:hover:bg-[#25272E]">
                <input
                  type="checkbox"
                  checked={results[it.id] === true}
                  onChange={(e) => setResults((prev) => ({ ...prev, [it.id]: e.target.checked }))}
                  className="mt-1 accent-[#15803D]"
                />
                <div className="min-w-0">
                  <p className="type-meta font-label text-[#16171C] dark:text-gray-100">{it.title}</p>
                  <p className="type-caption text-[#6E7078] dark:text-gray-400">{it.guidance}</p>
                </div>
              </label>
            </li>
          ))}
        </ul>

        <div className="flex items-center justify-end gap-2 pt-1">
          <button
            type="button"
            onClick={onClose}
            disabled={approving}
            className="h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 type-meta text-[#6E7078] hover:bg-[#F7F5EF] cursor-pointer disabled:opacity-50"
          >
            Huỷ
          </button>
          <button
            type="button"
            onClick={() => onConfirm({ checklistVersion: checklist.version, checklistResults: results })}
            disabled={!allChecked || approving}
            style={{ backgroundColor: ACCENT }}
            className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
          >
            {approving ? <Loader2 className="w-4 h-4 animate-spin" /> : <CheckCircle2 className="w-4 h-4" />}
            Hoàn tất duyệt video
          </button>
        </div>
      </div>
    </div>
  );
}

// ===== Màn chi tiết duyệt 2 cột =====
function VideoReviewWorkspace({ task, initialVideo, onBack, onLost, onApproved }) {
  const [video, setVideo] = useState(initialVideo);
  const [segments, setSegments] = useState(() =>
    [...(initialVideo.segments || [])].sort((a, b) => a.position - b.position).map(mapServerSegment)
  );
  const [activeId, setActiveId] = useState(() => {
    const mapped = [...(initialVideo.segments || [])].sort((a, b) => a.position - b.position).map(mapServerSegment);
    return mapped.find((s) => !s.labelApproved)?.id ?? mapped[0]?.id ?? null;
  });
  const [filter, setFilter] = useState("all");
  const [version, setVersion] = useState(0);
  const [savedVersion, setSavedVersion] = useState(0);
  const [saveState, setSaveState] = useState({ status: "idle" }); // idle | saving | saved | error
  const [busySegId, setBusySegId] = useState(null);
  const [playingId, setPlayingId] = useState(null);
  const [checklistOpen, setChecklistOpen] = useState(false);
  const [approving, setApproving] = useState(false);

  const segmentsRef = useRef(segments);
  const versionRef = useRef(version);
  const savedVersionRef = useRef(savedVersion);
  const savingRef = useRef(Promise.resolve({ ok: true }));
  const audioRef = useRef(null);
  const stopAtRef = useRef(null);
  const stickyRef = useRef(null);
  const headRowRef = useRef(null);
  const [columnTop, setColumnTop] = useState(0);
  const [headRowH, setHeadRowH] = useState(0);

  useEffect(() => {
    segmentsRef.current = segments;
    versionRef.current = version;
  }, [segments, version]);

  const checklistQuery = useQuery({
    queryKey: ["source-video-quality-checklist"],
    queryFn: getSourceVideoQualityChecklistApi,
  });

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

  const fail = useCallback(
    (error) => {
      if (isClaimLost(error)) {
        toast.error("Video không còn ở trạng thái duyệt của bạn.");
        onLost();
      } else {
        toast.error(error?.message || "Thao tác thất bại. Vui lòng thử lại.");
      }
    },
    [onLost]
  );

  // Lưu đồng bộ transcript + nhãn + nghĩa từ lên server
  const flush = useCallback(() => {
    savingRef.current = savingRef.current.then(async () => {
      const snapshot = segmentsRef.current;
      const snapVersion = versionRef.current;
      if (snapVersion === savedVersionRef.current) return { ok: true };
      const firstErr = snapshot.map(segmentValidationError).find(Boolean);
      if (firstErr) return { ok: false, validationError: firstErr };

      setSaveState((s) => ({ ...s, status: "saving" }));
      try {
        const payload = snapshot.map((seg, idx) => ({
          position: idx + 1,
          startSec: Number(seg.startSec.toFixed(3)),
          endSec: Number(seg.endSec.toFixed(3)),
          text: seg.text.trim(),
          language: null,
          taggedText: seg.taggedText.trim() ? seg.taggedText.trim() : null,
          alignment: seg.taggedText.trim() ? buildAlignmentPayload(seg) : null,
        }));
        await saveCombinedSourceVideoReviewApi({
          sourceVideoId: video.sourceVideoId,
          segments: payload,
        });
        savedVersionRef.current = snapVersion;
        setSavedVersion(snapVersion);
        setSaveState({ status: "saved" });
        return { ok: true };
      } catch (error) {
        setSaveState((s) => ({ ...s, status: "error" }));
        fail(error);
        return { ok: false };
      }
    });
    return savingRef.current;
  }, [video.sourceVideoId, fail]);

  // Tự lưu 1.5s sau lần sửa cuối
  useEffect(() => {
    if (version === savedVersionRef.current) return undefined;
    const t = setTimeout(() => {
      flush();
    }, 1500);
    return () => clearTimeout(t);
  }, [version, flush]);

  const dirty = version !== savedVersion;
  useEffect(() => {
    if (!dirty) return undefined;
    const handler = (e) => {
      e.preventDefault();
      e.returnValue = "";
    };
    window.addEventListener("beforeunload", handler);
    return () => window.removeEventListener("beforeunload", handler);
  }, [dirty]);

  // Âm thanh
  const togglePlay = useCallback(
    (seg) => {
      const audio = audioRef.current;
      if (!video.audioUrl || !audio) {
        toast.error("Video chưa có file âm thanh.");
        return;
      }
      if (playingId === seg.id) {
        audio.pause();
        setPlayingId(null);
        return;
      }
      stopAtRef.current = seg.endSec;
      audio.currentTime = seg.startSec;
      setPlayingId(seg.id);
      audio.play().catch(() => {
        setPlayingId(null);
        toast.error("Không phát được âm thanh.");
      });
    },
    [video.audioUrl, playingId]
  );

  const onTimeUpdate = useCallback(() => {
    const audio = audioRef.current;
    if (audio && stopAtRef.current != null && audio.currentTime >= stopAtRef.current) {
      audio.pause();
      stopAtRef.current = null;
      setPlayingId(null);
    }
  }, []);

  // Nghĩa đã dùng trong video để gợi ý cho câu khác
  const suggestions = useMemo(() => {
    const map = new Map();
    segments.forEach((s) => {
      const copied = new Set(s.translationSuggestions.flatMap((entry) => [entry.source, ...entry.source.split(" ")].map((word) => alignmentKey(word))));
      Object.entries(s.meanings).forEach(([k, pair]) => {
        if (copied.has(k) && pair.source.trim() === pair.target.trim()) return;
        if (pair.target.trim() && !map.has(k)) map.set(k, { target: pair.target.trim(), segmentId: s.id });
      });
      s.extraPairs.forEach((x) => {
        const k = alignmentKey(x.source);
        if (copied.has(k) && x.source.trim() === x.target.trim()) return;
        if (k && x.target.trim() && !map.has(k)) map.set(k, { target: x.target.trim(), segmentId: s.id });
      });
    });
    return map;
  }, [segments]);

  const transcriptDone = segments.filter((s) => s.transcriptApproved).length;
  const labelDone = segments.filter((s) => s.labelApproved).length;
  const canApprove = segments.length > 0 && labelDone === segments.length;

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

  const updateSegment = useCallback((id, patch) => {
    setSegments((prev) => prev.map((s) => (s.id === id ? { ...s, ...patch } : s)));
    setVersion((v) => v + 1);
  }, []);

  const select = useCallback((id) => {
    setActiveId(id);
    document.getElementById(`segment-${id}`)?.scrollIntoView({ behavior: "smooth", block: "nearest" });
  }, []);

  const approveTranscript = useCallback(
    async (id) => {
      const seg = segmentsRef.current.find((s) => s.id === id);
      if (!seg || !normalizeLabelText(seg.text)) return;
      setBusySegId(id);
      try {
        const res = await flush();
        if (!res.ok) {
          if (res.validationError) toast.error(res.validationError);
          return;
        }
        const dto = await setSourceSegmentProgressApi({
          sourceVideoId: video.sourceVideoId,
          segmentId: id,
          stage: "Transcript",
          completed: true,
        });
        setVideo(dto);
        const serverSeg = (dto.segments || []).find((x) => x.sourceSegmentId === id);
        setSegments((prev) =>
          prev.map((s) => {
            if (s.id !== id) return s;
            if (!s.taggedText.trim() && serverSeg?.taggedText) {
              return mapServerSegment(serverSeg);
            }
            return { ...s, transcriptApproved: true };
          })
        );
      } catch (error) {
        fail(error);
      } finally {
        setBusySegId(null);
      }
    },
    [flush, video.sourceVideoId, fail]
  );

  const approveLabel = useCallback(
    async (id) => {
      const seg = segmentsRef.current.find((s) => s.id === id);
      if (!seg || missingMeanings(seg).length > 0) return;
      if (!seg.taggedText.trim() || !sameWords(stripTags(seg.taggedText), seg.text)) {
        toast.error("Câu gắn nhãn chưa khớp với câu gốc.");
        return;
      }
      setBusySegId(id);
      try {
        const res = await flush();
        if (!res.ok) {
          if (res.validationError) toast.error(res.validationError);
          return;
        }
        const dto = await setSourceSegmentProgressApi({
          sourceVideoId: video.sourceVideoId,
          segmentId: id,
          stage: "Labels",
          completed: true,
        });
        setVideo(dto);
        setSegments((prev) =>
          prev.map((s) => (s.id === id ? { ...s, labelApproved: true, labelNeedsReview: false } : s))
        );
        const next =
          segmentsRef.current.find((s) => s.id !== id && s.position > seg.position && !s.labelApproved) ||
          segmentsRef.current.find((s) => s.id !== id && !s.labelApproved);
        if (next) select(next.id);
      } catch (error) {
        fail(error);
      } finally {
        setBusySegId(null);
      }
    },
    [flush, video.sourceVideoId, fail, select]
  );

  const handleOpenApproveModal = async () => {
    if (!canApprove) return;
    const res = await flush();
    if (!res.ok) {
      if (res.validationError) toast.error(res.validationError);
      return;
    }
    if (checklistQuery.isError) {
      toast.error("Không tải được checklist chất lượng. Vui lòng thử lại.");
      checklistQuery.refetch();
      return;
    }
    if (checklistQuery.isPending || !checklistQuery.data) {
      toast.info("Đang tải checklist chất lượng, vui lòng thử lại.");
      return;
    }
    setChecklistOpen(true);
  };

  const handleConfirmApprove = async ({ checklistVersion, checklistResults }) => {
    setApproving(true);
    try {
      const res = await flush();
      if (!res.ok) return;
      await approveCombinedSourceVideoApi({
        sourceVideoId: video.sourceVideoId,
        checklistVersion,
        checklistResults,
      });
      toast.success("Đã duyệt video thành công.");
      setChecklistOpen(false);
      onApproved();
    } catch (error) {
      fail(error);
    } finally {
      setApproving(false);
    }
  };

  const handleBack = async () => {
    if (dirty) await flush();
    onBack();
  };

  // Phím tắt: J / K chuyển câu, Enter duyệt bước đang chờ
  useEffect(() => {
    const onKey = (e) => {
      if (["INPUT", "TEXTAREA", "BUTTON"].includes(e.target.tagName)) return;
      const index = visible.findIndex((s) => s.id === activeId);
      if (e.key === "j" && index < visible.length - 1) select(visible[index + 1].id);
      else if (e.key === "k" && index > 0) select(visible[index - 1].id);
      else if (e.key === "Enter") {
        const seg = segments.find((s) => s.id === activeId);
        if (!seg || busySegId === seg.id) return;
        if (stageOf(seg) === "transcript" && normalizeLabelText(seg.text)) approveTranscript(seg.id);
        else if (stageOf(seg) === "label" && missingMeanings(seg).length === 0) approveLabel(seg.id);
      } else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [visible, segments, activeId, busySegId, select, approveTranscript, approveLabel]);

  return (
    <div className="space-y-3">
      {video.audioUrl && (
        <audio
          ref={audioRef}
          src={video.audioUrl}
          preload="metadata"
          onTimeUpdate={onTimeUpdate}
          onEnded={() => setPlayingId(null)}
          onPause={() => {
            if (audioRef.current && stopAtRef.current != null && audioRef.current.currentTime < stopAtRef.current) {
              setPlayingId(null);
            }
          }}
          className="hidden"
        />
      )}

      {/* Thanh trên cùng dính */}
      <div
        ref={stickyRef}
        className="sticky -top-4 sm:-top-6 lg:-top-8 z-20 -mt-4 sm:-mt-6 lg:-mt-8 pt-4 sm:pt-6 lg:pt-8 bg-[#F7F5EF] dark:bg-[#0F172A]"
      >
        <div className={`${CARD} px-5 py-3 flex flex-wrap items-center gap-x-6 gap-y-2 shadow-[0_4px_12px_rgba(16,17,20,0.06)]`}>
          <div className="min-w-0 flex-1">
            <button
              type="button"
              onClick={handleBack}
              className="inline-flex items-center gap-1 type-caption text-[#6E7078] hover:text-[#15803D] cursor-pointer"
            >
              <ArrowLeft className="w-3.5 h-3.5" /> {task.description || `Nhiệm vụ #${task.taskId}`}
            </button>
            <div className="flex items-center gap-2 min-w-0">
              <h1 className="type-card-title text-[#16171C] dark:text-gray-100 truncate" title={video.title || `Video #${video.sourceVideoId}`}>
                {video.title || `Video #${video.sourceVideoId}`}
              </h1>
              {video.youtubeUrl && (
                <a
                  href={video.youtubeUrl}
                  target="_blank"
                  rel="noopener noreferrer"
                  className="shrink-0 inline-flex items-center gap-1 type-caption text-[#15803D] hover:underline"
                >
                  YouTube <ExternalLink className="w-3.5 h-3.5" />
                </a>
              )}
              <span className="shrink-0 type-caption text-[#9A9CA3] ml-1">
                {saveState.status === "saving"
                  ? "Đang lưu..."
                  : saveState.status === "error"
                    ? "Lỗi lưu"
                    : dirty
                      ? "Chưa lưu"
                      : saveState.status === "saved"
                        ? "Đã lưu"
                        : ""}
              </span>
            </div>
          </div>

          {[
            { label: "Câu đã duyệt", value: transcriptDone },
            { label: "Nhãn đã duyệt", value: labelDone },
          ].map((p) => (
            <div key={p.label} className="w-40">
              <div className="flex justify-between type-caption text-[#6E7078] mb-1">
                <span>{p.label}</span>
                <span className="tabular-nums">
                  {p.value}/{segments.length}
                </span>
              </div>
              <div className="h-1.5 rounded-full bg-[#F0EEE6] overflow-hidden">
                <div
                  className="h-full rounded-full transition-all"
                  style={{ width: `${segments.length ? (p.value / segments.length) * 100 : 0}%`, backgroundColor: ACCENT }}
                />
              </div>
            </div>
          ))}

          <button
            type="button"
            onClick={handleOpenApproveModal}
            disabled={!canApprove || approving}
            title={canApprove ? undefined : `Còn ${segments.length - labelDone} câu chưa duyệt xong`}
            style={{ backgroundColor: ACCENT }}
            className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
          >
            <CheckCircle2 className="w-4 h-4" /> Duyệt video
          </button>
        </div>
      </div>

      {/* Lọc */}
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
            const busy = busySegId === s.id;
            return (
              <div
                key={s.id}
                id={`segment-${s.id}`}
                onClick={() => setActiveId(s.id)}
                className={`grid grid-cols-1 md:grid-cols-[48px_minmax(0,1fr)_minmax(0,1fr)] border-b last:border-b-0 last:rounded-b-2xl border-[#E5E2D8] dark:border-gray-800 transition-colors ${
                  active ? "bg-[#15803D]/[0.03] shadow-[inset_3px_0_0_#15803D]" : ""
                }`}
              >
                <div className="px-4 pt-4 flex md:flex-col items-center gap-1.5 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                  <span className="type-label text-[#16171C] dark:text-gray-100 tabular-nums">{s.position}</span>
                  {s.labelNeedsReview && stage !== "done" && (
                    <AlertTriangle className="w-4 h-4 text-[#C27C0E]" aria-label="Cần xem lại" />
                  )}
                </div>

                <div className="min-w-0 md:sticky md:self-start" style={{ top: columnTop + headRowH }}>
                  <TranscriptCell
                    segment={s}
                    isPlaying={playingId === s.id}
                    hasAudio={Boolean(video.audioUrl)}
                    busy={busy}
                    onTogglePlay={() => togglePlay(s)}
                    onChange={(patch) => updateSegment(s.id, patch)}
                    onApprove={() => approveTranscript(s.id)}
                  />
                </div>

                <div className="min-w-0 md:border-l border-t md:border-t-0 border-[#E5E2D8] dark:border-gray-800">
                  <LabelCell
                    segment={s}
                    suggestions={suggestions}
                    busy={busy}
                    onChange={(patch) => updateSegment(s.id, patch)}
                    onApprove={() => approveLabel(s.id)}
                  />
                </div>
              </div>
            );
          })
        )}
      </div>

      {checklistOpen && checklistQuery.data && (
        <ChecklistModal
          checklist={checklistQuery.data}
          initialResults={video.qualityChecklistResults}
          onClose={() => setChecklistOpen(false)}
          onConfirm={handleConfirmApprove}
          approving={approving}
        />
      )}
    </div>
  );
}

// ===== Trang chính =====
export default function ReviewSourceVideo() {
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();
  const [openedVideo, setOpenedVideo] = useState(null);
  const [openingId, setOpeningId] = useState(null);

  const progressQuery = useQuery({
    queryKey: [GET_REVIEWER_PROGRESS_API],
    queryFn: getReviewerProgressApi,
  });

  const tasks = useMemo(() => {
    const map = new Map();
    (progressQuery.data?.activeTasks ?? [])
      .filter((t) => t.taskType === "Video")
      .forEach((t) => {
        if (!map.has(t.taskId)) {
          map.set(t.taskId, {
            taskId: t.taskId,
            description: t.description,
            deadline: t.deadline,
            hoursRemaining: t.hoursRemaining,
            isOverdue: t.isOverdue,
          });
        }
      });
    return [...map.values()];
  }, [progressQuery.data]);

  const task = tasks.find((t) => String(t.taskId) === searchParams.get("taskId")) ?? tasks[0];
  const taskId = task?.taskId;

  const listQuery = useQuery({
    queryKey: [GET_TASK_VIDEOS_API, taskId],
    queryFn: () => getTaskVideosApi(taskId),
    enabled: Boolean(taskId),
  });

  const openVideo = async (sourceVideoId) => {
    setOpeningId(sourceVideoId);
    try {
      const dto = await claimNextSourceVideoApi({
        taskId,
        sourceVideoId,
        stage: "Combined",
      });
      if (!dto || dto.sourceVideoId !== sourceVideoId) {
        toast.info("Video này chưa mở duyệt được.", {
          description: "Video có thể chưa có transcript hoặc đã duyệt xong.",
        });
        return;
      }
      setOpenedVideo(dto);
    } catch (error) {
      toast.error(error?.message || "Không mở được video.");
    } finally {
      setOpeningId(null);
    }
  };

  const refreshAndClose = useCallback(() => {
    setOpenedVideo(null);
    queryClient.invalidateQueries({ queryKey: [CLAIM_SOURCE_VIDEO_API] });
    queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROGRESS_API] });
    queryClient.invalidateQueries({ queryKey: [GET_TASK_VIDEOS_API] });
  }, [queryClient]);

  if (progressQuery.isLoading) return <Loading />;
  if (progressQuery.isError) return <ErrorState message={progressQuery.error.message} onRetry={progressQuery.refetch} />;

  if (!task) {
    return (
      <div className={`${CARD} max-w-3xl mx-auto mt-6 px-6 py-12 text-center`}>
        <div className="w-14 h-14 mx-auto rounded-2xl flex items-center justify-center mb-4" style={{ background: `${ACCENT}14` }}>
          <Clapperboard className="w-7 h-7" style={{ color: ACCENT }} />
        </div>
        <p className="type-label text-[#16171C] dark:text-gray-100 mb-1">Bạn chưa có nhiệm vụ duyệt hội thoại nào</p>
        <p className="type-meta text-[#9A9CA3]">Khi quản lý giao video, nhiệm vụ sẽ hiện ở đây.</p>
      </div>
    );
  }

  return (
    <div className="max-w-6xl mx-auto pb-4">
      {openedVideo ? (
        <VideoReviewWorkspace
          key={openedVideo.sourceVideoId}
          task={task}
          initialVideo={openedVideo}
          onBack={refreshAndClose}
          onLost={refreshAndClose}
          onApproved={refreshAndClose}
        />
      ) : (
        <VideoList
          tasks={tasks}
          task={task}
          onSelectTask={(id) => {
            setOpenedVideo(null);
            setSearchParams({ taskId: String(id) });
          }}
          videos={listQuery.data ?? []}
          isLoading={listQuery.isLoading}
          isError={listQuery.isError}
          errorMessage={listQuery.error?.message}
          onRetry={listQuery.refetch}
          opening={openingId}
          onOpen={openVideo}
        />
      )}
    </div>
  );
}
