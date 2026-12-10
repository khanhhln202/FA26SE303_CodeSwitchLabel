import { useCallback, useEffect, useRef, useState } from "react";
import { toast } from "sonner";
import { ArrowRight, Check, ChevronDown, Flag, Mic, RotateCcw, Send, Square } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import WaveformInline from "../../../components/AudioPlayer/WaveformInline";
import {
  SPEAKER_ACCENT as ACCENT,
  SURFACE_MUTED,
  SURFACE_PAGE,
  TEXT_HEADING,
  TEXT_BODY,
  TEXT_FAINT,
  BORDER_LIGHT,
  DANGER,
} from "../../../constants/theme";
import LiveWave from "./LiveWave";
import ReportDialog from "./ReportDialog";
import SentenceList from "./SentenceList";
import useRecorder from "./useRecorder";
import { STATUS, isPending, nextPendingIndex, stripTags } from "./sentenceStatus";
import { MOCK_TASKS } from "./mockData";

/**
 * TRANG MẪU "Câu chờ ghi âm (mẫu)" kiểu phòng thu: danh sách câu bên trái, đọc và ghi âm ngay bên phải.
 * Gộp 3 trang Duyệt văn bản -> Ghi âm -> Gửi của luồng thật vào 1 màn hình; một nút chính dẫn hết các bước.
 * Dữ liệu minh hoạ, không gọi API; bản ghi chỉ nằm trong trình duyệt, tải lại trang là mất.
 */

const PARTS = [
  { key: "cs", label: "VI-EN", title: "Câu Việt-Anh", name: "câu Việt-Anh" },
  { key: "vi", label: "VI", title: "Câu tiếng Việt", name: "câu tiếng Việt" },
];

// Câu dài hơn mức này thì chữ nhỏ lại một bậc để 2 thẻ vẫn vừa màn hình
const LONG_SENTENCE = 90;

const formatDate = (iso) => new Date(iso).toLocaleDateString("vi-VN");
const firstPending = (scripts) => Math.max(0, scripts.findIndex(isPending));
// Mở ra là thấy việc cần làm; nhiệm vụ đã xong thì hiện tất cả
const defaultFilter = (scripts) => (scripts.some(isPending) ? "pending" : "all");
const plainText = (s) => `${stripTags(s.csContent)} ${s.viPlain}`.toLowerCase();

const GHOST_BTN = "h-8 px-2.5 rounded-lg inline-flex items-center gap-1.5 text-meta font-label transition-colors hover:bg-[#F7F5EF] disabled:opacity-40";

export default function ReviewTextSample() {
  const [tasks, setTasks] = useState(MOCK_TASKS);
  const [taskId, setTaskId] = useState(MOCK_TASKS[0].taskId);
  const [index, setIndex] = useState(() => firstPending(MOCK_TASKS[0].scripts));
  const [filter, setFilter] = useState(() => defaultFilter(MOCK_TASKS[0].scripts));
  const [query, setQuery] = useState("");
  const [recordings, setRecordings] = useState({}); // { [scriptId]: { cs?: url, vi?: url } }
  const [showReport, setShowReport] = useState(false);
  const recorder = useRecorder();
  const primaryRef = useRef(null);

  const task = tasks.find((t) => t.taskId === taskId);
  const { scripts } = task;
  const sentence = scripts[index];
  const status = STATUS[sentence.status];
  const isLong = sentence.viPlain.length > LONG_SENTENCE; // cả 2 câu cùng cỡ chữ
  const pending = isPending(sentence);
  const takes = recordings[sentence.scriptId] ?? {};
  const isRecording = recorder.part !== null;
  const nextPart = PARTS.find((p) => !takes[p.key]); // phần cần ghi tiếp; undefined = đủ 2 bản
  const nextPending = nextPendingIndex(scripts, index);
  const recordedCount = scripts.filter((s) => s.status === "recorded").length;

  // Gõ số thì tìm theo số câu, gõ chữ thì tìm trong nội dung 2 câu
  const q = query.trim().toLowerCase();
  const items = scripts
    .map((s, i) => ({ ...s, i }))
    .filter((s) => filter === "all" || s.status === filter)
    .filter((s) => !q || (/^\d+$/.test(q) ? String(s.i + 1).startsWith(q) : plainText(s).includes(q)));

  // Mở câu xong đưa con trỏ về nút chính -> bấm Space là ghi luôn
  const openSentence = (i) => {
    setIndex(i);
    primaryRef.current?.focus({ preventScroll: true });
  };

  const handleTaskChange = (e) => {
    const next = tasks.find((t) => t.taskId === Number(e.target.value));
    setTaskId(next.taskId);
    setIndex(firstPending(next.scripts));
    setFilter(defaultFilter(next.scripts));
    setQuery("");
  };

  // Đổi trạng thái câu đang mở rồi sang câu chưa ghi kế tiếp
  const finishSentence = (newStatus) => {
    const updated = scripts.map((s, i) => (i === index ? { ...s, status: newStatus } : s));
    setTasks((prev) => prev.map((t) => (t.taskId === taskId ? { ...t, scripts: updated } : t)));
    const next = nextPendingIndex(updated, index);
    if (next !== -1) openSentence(next);
  };

  const setTake = (key, url) => {
    if (takes[key]) URL.revokeObjectURL(takes[key]);
    setRecordings((prev) => ({ ...prev, [sentence.scriptId]: { ...prev[sentence.scriptId], [key]: url } }));
  };

  const startPart = async (key) => {
    const ok = await recorder.start(key);
    if (!ok) toast.error("Không mở được micro.", { description: "Cho phép trình duyệt dùng micro rồi thử lại." });
  };

  // Ghi lại 1 phần: bỏ bản cũ rồi ghi ngay
  const redoPart = (key) => {
    setTake(key, undefined);
    primaryRef.current?.focus({ preventScroll: true });
    startPart(key);
  };

  // Ghi lại câu đã gửi: đưa câu về "Chưa ghi"
  const reopenSentence = () => {
    PARTS.forEach((p) => takes[p.key] && URL.revokeObjectURL(takes[p.key]));
    setRecordings((prev) => ({ ...prev, [sentence.scriptId]: {} }));
    setTasks((prev) => prev.map((t) => (t.taskId === taskId ? { ...t, scripts: scripts.map((s, i) => (i === index ? { ...s, status: "pending" } : s)) } : t)));
    if (filter !== "all") setFilter("pending");
    primaryRef.current?.focus({ preventScroll: true });
  };

  // Một nút chính cho mọi bước: ghi VI-EN -> dừng -> ghi VI -> dừng -> gửi và sang câu kế
  let primary = null;
  if (isRecording) primary = { action: "stop", label: "Dừng ghi", Icon: Square, color: DANGER };
  else if (pending && nextPart) primary = { action: "record", label: `Ghi ${nextPart.name}`, Icon: Mic, color: ACCENT };
  else if (pending) {
    primary = { action: "submit", label: nextPending === index ? "Gửi bản ghi" : "Gửi và sang câu tiếp", Icon: Send, color: STATUS.recorded.solid };
  } else if (nextPending !== -1) primary = { action: "next", label: `Tới câu ${nextPending + 1} chưa ghi`, Icon: ArrowRight, color: ACCENT };

  const runPrimary = async () => {
    if (primary.action === "stop") {
      const key = recorder.part;
      const url = await recorder.stop();
      if (url) setTake(key, url);
    } else if (primary.action === "record") {
      startPart(nextPart.key);
    } else if (primary.action === "submit") {
      finishSentence("recorded");
      toast.success(`Đã gửi câu ${index + 1} (dữ liệu mẫu).`);
    } else {
      if (filter !== "all") setFilter("pending");
      openSentence(nextPending);
    }
  };

  // Phím tắt: Space khi chưa chọn gì = nút chính (nút đang được chọn thì trình duyệt tự xử lý); ↑ ↓ = đổi câu trong danh sách
  useEffect(() => {
    const onKeyDown = (e) => {
      if (showReport || e.target.closest?.("input, select, textarea")) return;
      if (e.code === "Space" && e.target === document.body) {
        e.preventDefault();
        if (!e.repeat) primaryRef.current?.click();
      }
      if ((e.key === "ArrowDown" || e.key === "ArrowUp") && !isRecording) {
        e.preventDefault();
        const pos = items.findIndex((s) => s.i === index);
        const target = items[pos === -1 ? 0 : pos + (e.key === "ArrowDown" ? 1 : -1)];
        if (target) openSentence(target.i);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  });

  const closeReport = useCallback(() => setShowReport(false), []);

  return (
    // Màn lớn: 2 cột cao đúng phần còn lại của màn hình, chỉ danh sách câu cuộn
    <div className="text-left max-w-6xl mx-auto font-sans flex flex-col gap-3 lg:h-full">
      {/* NHIỆM VỤ */}
      <div className="shrink-0 px-1 flex flex-wrap items-center gap-x-6 gap-y-2">
        <div className="relative min-w-0 max-w-full">
          <select
            value={taskId}
            onChange={handleTaskChange}
            disabled={isRecording}
            aria-label="Chọn nhiệm vụ"
            className="max-w-full field-sizing-content appearance-none bg-transparent type-section pr-7 outline-none cursor-pointer truncate disabled:opacity-50"
            style={{ color: TEXT_HEADING }}
          >
            {tasks.map((t) => (
              <option key={t.taskId} value={t.taskId}>
                {t.description}
              </option>
            ))}
          </select>
          <ChevronDown className="w-4 h-4 absolute right-1 top-1/2 -translate-y-1/2 pointer-events-none" style={{ color: TEXT_BODY }} />
        </div>
        <span className="px-2 py-0.5 rounded-full text-caption font-label bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
        <div className="flex-1 min-w-[200px] flex items-center justify-end gap-3">
          <div className="flex-1 max-w-60 h-1.5 rounded-full overflow-hidden" style={{ background: "#E5E2D8" }}>
            <div className="h-full rounded-full transition-all duration-500" style={{ width: `${(recordedCount / scripts.length) * 100}%`, background: STATUS.recorded.solid }} />
          </div>
          <span className="text-meta font-label tabular-nums whitespace-nowrap" style={{ color: TEXT_HEADING }}>
            Đã ghi {recordedCount}/{scripts.length}
          </span>
          <span className="text-meta tabular-nums whitespace-nowrap" style={{ color: TEXT_BODY }}>Hạn {formatDate(task.deadline)}</span>
        </div>
      </div>

      <div className="flex-1 min-h-0 flex flex-col lg:flex-row gap-3">
        <SentenceList
          className="order-2 lg:order-1 h-96 lg:h-auto lg:w-[340px] shrink-0"
          scripts={scripts}
          items={items}
          index={index}
          drafts={recordings}
          filter={filter}
          onFilter={setFilter}
          query={query}
          onQuery={setQuery}
          onSelect={openSentence}
          disabled={isRecording}
        />

        {/* PHÒNG THU */}
        <section
          aria-label={`Câu ${index + 1}`}
          className="order-1 lg:order-2 flex-1 min-w-0 min-h-0 bg-white rounded-2xl flex flex-col overflow-hidden"
          style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 6px 20px rgba(16,17,20,0.05)" }}
        >
          <div className="shrink-0 h-12 pl-5 pr-3 flex items-center gap-2.5">
            <span className="text-ui font-label tabular-nums" style={{ color: TEXT_HEADING }}>Câu {index + 1}</span>
            <span className="px-2 py-0.5 rounded-full inline-flex items-center gap-1 text-caption font-label" style={{ color: status.color, background: status.bg }}>
              {status.Icon && <status.Icon className="w-3 h-3" strokeWidth={3} />}
              {status.label}
            </span>
            <span className="ml-auto" />
            {pending && (
              <button type="button" onClick={() => setShowReport(true)} disabled={isRecording} className={GHOST_BTN} style={{ color: TEXT_BODY }}>
                <Flag className="w-3.5 h-3.5" style={{ color: DANGER }} /> Báo lỗi
              </button>
            )}
            {sentence.status === "recorded" && (
              <button type="button" onClick={reopenSentence} className={GHOST_BTN} style={{ color: TEXT_BODY }}>
                <RotateCcw className="w-3.5 h-3.5" /> Ghi lại câu này
              </button>
            )}
          </div>

          {/* 2 thẻ chia đều chiều cao: câu ở giữa, âm thanh gắn liền đáy thẻ nên không có khoảng trống lơ lửng */}
          <div className="flex-1 min-h-0 overflow-y-auto px-4 flex flex-col gap-3">
            {PARTS.map((part, n) => {
              const live = recorder.part === part.key;
              // Phần đang cần đọc nổi lên, phần còn lại lùi về sau
              const focused = live || (pending && !isRecording && nextPart?.key === part.key);
              const dimmed = pending && !focused && Boolean(isRecording || nextPart);
              const url = takes[part.key];
              const done = Boolean(url) || sentence.status === "recorded";
              const tone = live ? DANGER : ACCENT;
              return (
                <div
                  key={part.key}
                  className="flex-1 min-h-fit rounded-2xl flex flex-col transition-all"
                  style={{
                    border: `1.5px solid ${focused ? tone : BORDER_LIGHT}`,
                    boxShadow: focused ? `0 0 0 4px ${tone}14` : "none",
                  }}
                >
                  <div className="shrink-0 px-4 pt-3 flex items-center gap-2 text-meta font-label" style={{ color: focused ? tone : TEXT_BODY }}>
                    <span
                      className="w-5 h-5 rounded-full inline-flex items-center justify-center text-caption tabular-nums"
                      style={done ? { background: STATUS.recorded.solid, color: "#FFFFFF" } : focused ? { background: tone, color: "#FFFFFF" } : { background: SURFACE_MUTED }}
                    >
                      {done ? <Check className="w-3 h-3" strokeWidth={3.5} /> : n + 1}
                    </span>
                    {part.title}
                  </div>

                  <div className={`flex-1 px-6 py-3 flex flex-col items-center justify-center text-center transition-opacity ${dimmed ? "opacity-45" : ""}`}>
                    <p className={`font-label text-[22px] leading-8 ${isLong ? "" : "sm:text-[28px] sm:leading-10"}`} style={{ color: TEXT_HEADING, textWrap: "balance" }}>
                      {part.key === "cs" ? <CodeSwitchText transcript={sentence.csContent} accent={ACCENT} /> : sentence.viPlain}
                    </p>
                    {/* Nhãn [vi]/[en] bắt buộc luôn hiện, nguyên chuỗi API trả về */}
                    <p className="text-ui mt-2 px-3 py-1 rounded-xl" style={{ background: SURFACE_PAGE, color: TEXT_HEADING }}>
                      {part.key === "cs" ? sentence.csContent : sentence.viContent}
                    </p>
                  </div>

                  <div className="shrink-0 h-12 pl-4 pr-2 rounded-b-2xl flex items-center" style={{ background: live ? `${DANGER}0F` : SURFACE_PAGE }}>
                    {live ? (
                      <div className="w-full pr-2"><LiveWave analyser={recorder.analyser} /></div>
                    ) : done ? (
                      <>
                        <WaveformInline src={url} label={part.label} demoSeed={`${sentence.scriptId}-${part.key}`} demoDuration={4} large className="flex-1 min-w-0" />
                        {pending && (
                          <button type="button" onClick={() => redoPart(part.key)} disabled={isRecording} aria-label={`Ghi lại ${part.name}`} className={`${GHOST_BTN} hover:bg-white`} style={{ color: TEXT_BODY }}>
                            <RotateCcw className="w-3.5 h-3.5" /> Ghi lại
                          </button>
                        )}
                      </>
                    ) : (
                      <p className="text-meta" style={{ color: TEXT_BODY }}>{focused ? "Đọc tự nhiên như đang nói chuyện" : "Chưa ghi"}</p>
                    )}
                  </div>
                </div>
              );
            })}
          </div>

          {/* NÚT CHÍNH: luôn một chỗ, đổi việc theo bước */}
          <div className="shrink-0 px-4 pt-3 pb-3 flex flex-col items-center gap-2">
            {primary ? (
              <button
                ref={primaryRef}
                type="button"
                autoFocus
                onClick={runPrimary}
                className="w-full h-13 rounded-2xl text-white text-body font-label inline-flex items-center justify-center gap-2 outline-none focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-[#3563C9] hover:opacity-90 active:scale-[0.99] transition-all"
                style={{ background: primary.color, boxShadow: `0 8px 20px ${primary.color}40` }}
              >
                <primary.Icon className="w-4 h-4" fill={primary.action === "stop" ? "currentColor" : "none"} /> {primary.label}
              </button>
            ) : (
              <p className="w-full h-13 rounded-2xl text-body font-label inline-flex items-center justify-center gap-2" style={{ background: STATUS.recorded.bg, color: STATUS.recorded.color }}>
                <Check className="w-4 h-4" strokeWidth={3} /> Không còn câu nào cần ghi
              </p>
            )}
            <p className="text-caption" style={{ color: TEXT_FAINT }}>
              {sentence.status === "reported" ? (
                "Câu này đang chờ Reviewer kiểm tra, bạn chưa cần ghi."
              ) : (
                <>
                  <kbd className="px-1.5 py-0.5 rounded border font-sans" style={{ borderColor: BORDER_LIGHT }}>Space</kbd> bấm nút chính
                  <span className="mx-2">·</span>
                  <kbd className="px-1.5 py-0.5 rounded border font-sans" style={{ borderColor: BORDER_LIGHT }}>↑ ↓</kbd> đổi câu
                </>
              )}
            </p>
          </div>
        </section>
      </div>

      {showReport && (
        <ReportDialog
          number={index + 1}
          onClose={closeReport}
          onSubmit={() => {
            closeReport();
            finishSentence("reported");
            toast.success(`Đã báo lỗi câu ${index + 1} (dữ liệu mẫu).`, { description: "Reviewer sẽ kiểm tra câu này." });
          }}
        />
      )}
    </div>
  );
}
