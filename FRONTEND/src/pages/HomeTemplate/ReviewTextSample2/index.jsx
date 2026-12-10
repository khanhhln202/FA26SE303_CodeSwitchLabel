import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { toast } from "sonner";
import { ArrowRight, Check, ChevronDown, Flag, RotateCcw, Search } from "lucide-react";
import { SPEAKER_ACCENT as ACCENT, BORDER_LIGHT, SURFACE_PAGE, TEXT_BODY, TEXT_HEADING } from "../../../constants/theme";
// Dùng chung dữ liệu mẫu, ghi âm và popup báo lỗi với UI 1
import ReportDialog from "../ReviewTextSample/ReportDialog";
import useRecorder from "../ReviewTextSample/useRecorder";
import { STATUS, isPending, nextPendingIndex, stripTags } from "../ReviewTextSample/sentenceStatus";
import { MOCK_TASKS } from "../ReviewTextSample/mockData";
import PartRecorder from "./PartRecorder";

/**
 * TRANG MẪU "Câu chờ ghi âm (mẫu 2)": một danh sách duy nhất, câu đang chọn mở ra và ghi âm ngay tại chỗ.
 * Dữ liệu minh hoạ, không gọi API; bản ghi chỉ nằm trong trình duyệt, tải lại trang là mất.
 */

const PARTS = [
  { key: "cs", label: "VI-EN", title: "Câu Việt-Anh", name: "câu Việt-Anh" },
  { key: "vi", label: "VI", title: "Câu tiếng Việt", name: "câu tiếng Việt" },
];
const FILTERS = [
  { key: "all", label: "Tất cả" },
  { key: "pending", label: "Chưa ghi" },
  { key: "recorded", label: "Đã ghi" },
  { key: "reported", label: "Báo lỗi" },
];
const LONG_SENTENCE = 90;

const formatDate = (iso) => new Date(iso).toLocaleDateString("vi-VN");
const firstPending = (scripts) => Math.max(0, scripts.findIndex(isPending));
const plainText = (s) => `${stripTags(s.csContent)} ${s.viPlain}`.toLowerCase();

const GHOST_BTN = "h-8 px-2.5 rounded-lg inline-flex items-center gap-1.5 text-meta font-label transition-colors hover:bg-[#F7F5EF] disabled:opacity-40";
const SOLID_BTN =
  "h-11 px-5 rounded-xl inline-flex items-center gap-2 text-ui font-label text-white outline-none transition-opacity hover:opacity-90 focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-[#3563C9]";

export default function ReviewTextSample2() {
  const [tasks, setTasks] = useState(MOCK_TASKS);
  const [taskId, setTaskId] = useState(MOCK_TASKS[0].taskId);
  const [index, setIndex] = useState(() => firstPending(MOCK_TASKS[0].scripts));
  const [filter, setFilter] = useState("all");
  const [query, setQuery] = useState("");
  const [recordings, setRecordings] = useState({}); // { [scriptId]: { cs?: url, vi?: url } }
  const [showReport, setShowReport] = useState(false);
  const [announce, setAnnounce] = useState(""); // chỉ cho trình đọc màn hình
  const recorder = useRecorder();
  const scrollRef = useRef(null);
  const openRef = useRef(null);
  const primaryRef = useRef(null); // nút của bước hiện tại: micro, gửi hoặc sang câu chưa ghi
  const scrolledTaskRef = useRef(null);

  const task = tasks.find((t) => t.taskId === taskId);
  const { scripts } = task;
  const sentence = scripts[index];
  const pending = isPending(sentence);
  const takes = recordings[sentence.scriptId] ?? {};
  const isRecording = recorder.part !== null;
  const nextPart = PARTS.find((p) => !takes[p.key]);
  const nextPending = nextPendingIndex(scripts, index);
  const countOf = (key) => (key === "all" ? scripts.length : scripts.filter((s) => s.status === key).length);
  const recordedCount = countOf("recorded");

  // Gõ số thì tìm theo số câu, gõ chữ thì tìm trong nội dung 2 câu
  const q = query.trim().toLowerCase();
  const items = scripts
    .map((s, i) => ({ ...s, i }))
    .filter((s) => filter === "all" || s.status === filter)
    .filter((s) => !q || (/^\d+$/.test(q) ? String(s.i + 1).startsWith(q) : plainText(s).includes(q)));

  const changeFilter = (key) => {
    setFilter(key);
    setQuery("");
    // Câu đang mở không thuộc bộ lọc thì mở câu đầu của bộ lọc
    if (key !== "all" && sentence.status !== key) {
      const first = scripts.findIndex((s) => s.status === key);
      if (first !== -1) setIndex(first);
    }
  };

  const handleTaskChange = (e) => {
    const next = tasks.find((t) => t.taskId === Number(e.target.value));
    setTaskId(next.taskId);
    setIndex(firstPending(next.scripts));
    setFilter("all");
    setQuery("");
  };

  const setStatus = (status) => {
    const updated = scripts.map((s, i) => (i === index ? { ...s, status } : s));
    setTasks((prev) => prev.map((t) => (t.taskId === taskId ? { ...t, scripts: updated } : t)));
    return updated;
  };

  // Mở câu chưa ghi kế tiếp; bỏ tìm kiếm để câu đó chắc chắn có trong danh sách
  const goToPending = (list) => {
    const next = nextPendingIndex(list, index);
    if (next === -1) return;
    setIndex(next);
    setQuery("");
    if (filter !== "all") setFilter("pending");
  };

  const setTake = (key, url) => {
    if (takes[key]) URL.revokeObjectURL(takes[key]);
    setRecordings((prev) => ({ ...prev, [sentence.scriptId]: { ...prev[sentence.scriptId], [key]: url } }));
  };

  const startPart = async (key) => {
    const ok = await recorder.start(key);
    if (!ok) toast.error("Không mở được micro.", { description: "Cho phép trình duyệt dùng micro rồi thử lại." });
  };

  const toggleMic = async (key) => {
    if (!isRecording) {
      startPart(key);
      return;
    }
    const url = await recorder.stop();
    if (url) setTake(key, url);
  };

  // Ghi lại 1 phần: bỏ bản cũ rồi ghi ngay
  const redoPart = (key) => {
    setTake(key, undefined);
    startPart(key);
  };

  // Không hiện toast khi gửi: dòng vừa gửi đã đổi thành "Đã ghi" ngay trước mắt
  const submit = () => {
    setAnnounce(`Đã gửi câu ${index + 1}`);
    goToPending(setStatus("recorded"));
  };

  // Ghi lại câu đã gửi: đưa câu về "Chưa ghi"
  const reopenSentence = () => {
    PARTS.forEach((p) => takes[p.key] && URL.revokeObjectURL(takes[p.key]));
    setRecordings((prev) => ({ ...prev, [sentence.scriptId]: {} }));
    setStatus("pending");
    if (filter !== "all") setFilter("pending");
  };

  // Sang bước mới thì đưa con trỏ tới nút của bước đó -> chỉ cần bấm Space liên tục
  useEffect(() => {
    primaryRef.current?.focus({ preventScroll: true });
  }, [taskId, index, sentence.status, recorder.part, nextPart?.key]);

  // Giữ câu đang mở ở giữa danh sách; mới vào nhiệm vụ thì nhảy thẳng tới, sau đó cuộn mượt
  useLayoutEffect(() => {
    const box = scrollRef.current;
    const row = openRef.current;
    if (!box || !row) return;
    const smooth = scrolledTaskRef.current === taskId && !window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    scrolledTaskRef.current = taskId;
    box.scrollTo({ top: row.offsetTop - (box.clientHeight - row.offsetHeight) / 2, behavior: smooth ? "smooth" : "instant" });
  }, [taskId, index, filter]);

  // Space khi chưa chọn nút nào = nút của bước hiện tại; ↑ ↓ = đổi câu
  useEffect(() => {
    const onKeyDown = (e) => {
      if (showReport || e.target.closest?.("input, select, textarea")) return;
      if (e.code === "Space" && !e.target.closest?.("button, a")) {
        e.preventDefault();
        if (!e.repeat) primaryRef.current?.click();
      }
      if ((e.key === "ArrowDown" || e.key === "ArrowUp") && !isRecording) {
        e.preventDefault();
        const pos = items.findIndex((s) => s.i === index);
        const target = items[pos === -1 ? 0 : pos + (e.key === "ArrowDown" ? 1 : -1)];
        if (target) setIndex(target.i);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  });

  const closeReport = useCallback(() => setShowReport(false), []);

  const partState = (key) => {
    if (recorder.part === key) return "live";
    if (takes[key] || sentence.status === "recorded") return "done";
    return pending && !isRecording && nextPart?.key === key ? "next" : "wait";
  };

  const renderOpen = () => (
    <section
      key={sentence.scriptId}
      ref={openRef}
      aria-label={`Câu ${index + 1}`}
      className="my-2 mx-2 px-5 pt-3 pb-4 bg-white rounded-2xl"
      style={{ border: `2px solid ${pending ? ACCENT : "#C7C4B8"}` }}
    >
      <div className="h-9 flex items-center gap-2">
        <span className="text-body font-label tabular-nums" style={{ color: TEXT_HEADING }}>Câu {index + 1}</span>
        {!pending && (
          <span className="px-2 py-0.5 rounded-full text-caption font-label" style={{ color: STATUS[sentence.status].color, background: STATUS[sentence.status].bg }}>
            {STATUS[sentence.status].label}
          </span>
        )}
        <span className="ml-auto" />
        {pending && (
          <button type="button" onClick={() => setShowReport(true)} disabled={isRecording} className={GHOST_BTN} style={{ color: TEXT_BODY }}>
            <Flag className="w-3.5 h-3.5" /> Báo lỗi
          </button>
        )}
        {sentence.status === "recorded" && (
          <button type="button" onClick={reopenSentence} className={GHOST_BTN} style={{ color: TEXT_BODY }}>
            <RotateCcw className="w-3.5 h-3.5" /> Ghi lại câu này
          </button>
        )}
      </div>

      <div className="mt-2 grid md:grid-cols-2 gap-x-8 gap-y-6">
        {PARTS.map((part) => {
          const state = partState(part.key);
          return (
            <PartRecorder
              key={part.key}
              part={part}
              sentence={sentence}
              state={state}
              url={takes[part.key]}
              analyser={recorder.analyser}
              long={sentence.viPlain.length > LONG_SENTENCE}
              micRef={state === "next" || state === "live" ? primaryRef : undefined}
              onMic={() => toggleMic(part.key)}
              onRedo={pending ? () => redoPart(part.key) : undefined}
              redoDisabled={isRecording}
            />
          );
        })}
      </div>

      {/* Luôn chừa sẵn chỗ cho nút gửi để khung không giật khi ghi xong */}
      <div className="mt-4 min-h-11 flex flex-wrap items-center justify-between gap-3">
        <p className="text-meta" style={{ color: TEXT_BODY }}>
          {sentence.status === "reported" ? "Câu này đang chờ Reviewer kiểm tra, bạn chưa cần ghi." : nextPending === -1 ? "Bạn đã ghi hết câu trong nhiệm vụ này." : "Phím Space để ghi, dừng và gửi. Phím ↑ ↓ để đổi câu."}
        </p>
        {pending && !nextPart && !isRecording && (
          <button ref={primaryRef} type="button" onClick={submit} className={SOLID_BTN} style={{ background: "#1E7A4F" }}>
            {nextPending === index ? "Gửi bản ghi" : "Gửi và sang câu tiếp"} <ArrowRight className="w-4 h-4" />
          </button>
        )}
        {!pending && nextPending !== -1 && (
          <button ref={primaryRef} type="button" onClick={() => goToPending(scripts)} className={SOLID_BTN} style={{ background: ACCENT }}>
            Tới câu {nextPending + 1} chưa ghi <ArrowRight className="w-4 h-4" />
          </button>
        )}
      </div>
    </section>
  );

  const renderRow = (s) => {
    const draft = recordings[s.scriptId];
    const hasDraft = isPending(s) && Boolean(draft?.cs || draft?.vi);
    const { Icon, color } = STATUS[s.status];
    const label = hasDraft ? (draft.cs && draft.vi ? "Chưa gửi" : "Ghi dở") : STATUS[s.status].label;
    return (
      <button
        key={s.scriptId}
        type="button"
        onClick={() => setIndex(s.i)}
        disabled={isRecording}
        aria-label={`Mở câu ${s.i + 1}, ${label.toLowerCase()}: ${stripTags(s.csContent)}`}
        className="w-full h-12 px-5 flex items-center gap-4 text-left border-b transition-colors outline-none hover:bg-[#FBFAF6] focus-visible:bg-[#F0F4FC] disabled:opacity-50"
        style={{ borderColor: "#F0EEE6" }}
      >
        <span className="w-8 shrink-0 text-ui tabular-nums" style={{ color: TEXT_BODY }}>{s.i + 1}</span>
        <span className="flex-1 min-w-0 truncate text-body" style={{ color: isPending(s) ? TEXT_HEADING : TEXT_BODY }}>{stripTags(s.csContent)}</span>
        <span className="w-20 shrink-0 inline-flex items-center gap-1.5 text-meta font-label whitespace-nowrap" style={{ color: hasDraft ? ACCENT : color }}>
          {Icon ? <Icon className="w-3.5 h-3.5" strokeWidth={3} /> : <span className="w-3.5 h-3.5 rounded-full border-[1.5px]" style={{ borderColor: hasDraft ? ACCENT : "#B7B4A9" }} />}
          {label}
        </span>
      </button>
    );
  };

  return (
    <div className="text-left max-w-6xl mx-auto font-sans flex flex-col gap-3 h-full min-h-[560px]">
      <p role="status" className="sr-only">{announce}</p>

      {/* NHIỆM VỤ */}
      <div className="shrink-0 px-1 flex flex-wrap items-center gap-x-5 gap-y-2">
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
              <option key={t.taskId} value={t.taskId}>{t.description}</option>
            ))}
          </select>
          <ChevronDown className="w-4 h-4 absolute right-1 top-1/2 -translate-y-1/2 pointer-events-none" style={{ color: TEXT_BODY }} />
        </div>
        <span className="px-2 py-0.5 rounded-full text-caption font-label bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
        <span className="ml-auto text-ui tabular-nums" style={{ color: TEXT_BODY }}>Hạn {formatDate(task.deadline)}</span>
        <div className="w-40 h-1.5 rounded-full overflow-hidden" style={{ background: BORDER_LIGHT }} aria-hidden="true">
          <div className="h-full rounded-full transition-all duration-500" style={{ width: `${(recordedCount / scripts.length) * 100}%`, background: STATUS.recorded.solid }} />
        </div>
        <span className="inline-flex items-center gap-1.5 text-ui font-label tabular-nums" style={{ color: TEXT_HEADING }}>
          {recordedCount === scripts.length && <Check className="w-4 h-4" strokeWidth={3} style={{ color: STATUS.recorded.color }} />}
          Đã ghi {recordedCount}/{scripts.length}
        </span>
      </div>

      <div className="flex-1 min-h-0 bg-white rounded-2xl flex flex-col overflow-hidden" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
        <div className={`shrink-0 px-3 py-2.5 flex flex-wrap items-center gap-2 border-b ${isRecording ? "opacity-50" : ""}`} style={{ borderColor: BORDER_LIGHT }} inert={isRecording}>
          <div className="flex flex-wrap gap-1">
            {FILTERS.map((f) => {
              const active = filter === f.key;
              return (
                <button
                  key={f.key}
                  type="button"
                  aria-pressed={active}
                  onClick={() => changeFilter(f.key)}
                  className="h-9 px-3 rounded-lg text-ui font-label whitespace-nowrap tabular-nums transition-colors hover:bg-[#F7F5EF]"
                  style={active ? { color: ACCENT, background: `${ACCENT}14` } : { color: TEXT_BODY }}
                >
                  {`${f.label} ${countOf(f.key)}`}
                </button>
              );
            })}
          </div>
          <label className="ml-auto h-9 w-full sm:w-64 px-3 rounded-lg flex items-center gap-2 focus-within:ring-2 focus-within:ring-[#3563C9]/40" style={{ background: SURFACE_PAGE }}>
            <Search className="w-4 h-4 shrink-0" style={{ color: TEXT_BODY }} />
            <input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              onKeyDown={(e) => {
                if (e.key !== "Enter" || items.length === 0) return;
                e.preventDefault(); // mở câu sẽ chuyển con trỏ sang micro, không chặn thì Enter bấm luôn micro
                setIndex(items[0].i);
                e.currentTarget.blur();
              }}
              placeholder="Tìm số câu hoặc nội dung"
              aria-label="Tìm câu"
              className="flex-1 min-w-0 bg-transparent outline-none text-ui"
              style={{ color: TEXT_HEADING }}
            />
          </label>
        </div>

        <div ref={scrollRef} className="relative flex-1 min-h-0 overflow-y-auto">
          {items.length === 0 && <p className="py-16 text-center text-ui" style={{ color: TEXT_BODY }}>Không có câu nào.</p>}
          {items.map((s) => (s.i === index ? renderOpen() : renderRow(s)))}
        </div>
      </div>

      {showReport && (
        <ReportDialog
          number={index + 1}
          onClose={closeReport}
          onSubmit={() => {
            closeReport();
            goToPending(setStatus("reported"));
            toast.success(`Đã báo lỗi câu ${index + 1} (dữ liệu mẫu).`, { description: "Reviewer sẽ kiểm tra câu này." });
          }}
        />
      )}
    </div>
  );
}
