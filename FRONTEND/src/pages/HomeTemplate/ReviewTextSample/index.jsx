import { useCallback, useEffect, useState } from "react";
import { toast } from "sonner";
import { ArrowRight, Check, Flag, Mic, RotateCcw, Send, Volume2 } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import {
  SPEAKER_ACCENT as ACCENT,
  SURFACE_PAGE,
  TEXT_HEADING,
  TEXT_BODY,
  BORDER_LIGHT,
  DANGER,
  WARNING,
} from "../../../constants/theme";
import { generatePeaks } from "../../../utils/audio";
import LiveWave from "../ReviewText/LiveWave";
import ReportDialog from "../ReviewText/ReportDialog";
import SentenceList from "../ReviewText/SentenceList";
import TakePlayer from "../ReviewText/TakePlayer";
import TaskHeader from "../ReviewText/TaskHeader";
import useRecorder from "../ReviewText/useRecorder";
import { STATUS, isPending, matchesFilter, nextPendingIndex, stripTags } from "../ReviewText/sentenceStatus";
import { DOT_TRACK } from "../ReviewText/waveBars";
import { MOCK_REPORT_REASONS, MOCK_TASKS } from "./mockData";

/**
 * TRANG MẪU "Ghi âm (mẫu)": bố cục và thanh ghi âm như trang Ghi âm thật (dùng chung file trong ReviewText).
 * Dữ liệu minh hoạ, không gọi API; bản ghi chỉ nằm trong trình duyệt, tải lại trang là mất.
 */

const PARTS = [
  { key: "cs", title: "Câu Việt-Anh", name: "câu Việt-Anh" },
  { key: "vi", title: "Câu tiếng Việt", name: "câu tiếng Việt" },
];

// Dài hơn mức này thì không vừa 1 dòng: câu chính và câu gán nhãn cùng xuống dòng
const LONG_SENTENCE = 60;
const CHAR_WIDTH = 0.54; // bề rộng trung bình 1 ký tự, tính theo cỡ chữ

// Câu dài: bó câu gán nhãn lại thành 2 dòng để không rộng hơn hẳn câu chính
const twoLineWidth = (length) => `min(100%, ${((length / 2) * CHAR_WIDTH + 4).toFixed(1)}em)`;

const firstPending = (scripts) => Math.max(0, scripts.findIndex(isPending));

// Màu nhãn ngôn ngữ: [en] xanh dương, [vi] xanh lá
const TAG_COLORS = { "[en]": ACCENT, "[vi]": STATUS.recorded.color };

// Giữ nguyên chuỗi API trả về, chỉ tô màu phần nhãn
const renderTagged = (content) =>
  content.split(/(\[(?:vi|en)\])/).map((piece, i) =>
    TAG_COLORS[piece] ? <span key={i} className="font-label" style={{ color: TAG_COLORS[piece] }}>{piece}</span> : piece,
  );

const ROUND_BTN = "shrink-0 whitespace-nowrap rounded-full inline-flex items-center gap-2.5 text-ui font-label bg-white transition-all hover:brightness-95 disabled:opacity-40";
const ROUND_ICON = "rounded-full inline-flex items-center justify-center text-white";
const OUTLINE_BTN = "shrink-0 whitespace-nowrap px-3.5 rounded-full inline-flex items-center gap-1.5 text-ui font-label bg-white transition-all hover:brightness-95 disabled:opacity-40";
// Micro, dừng và nút phát cùng một chỗ, cùng cỡ: tay không phải di chuột
const RECORD_BTN = `${ROUND_BTN} h-11 -ml-1 pl-1 pr-4`;
const RECORD_ICON = `${ROUND_ICON} w-9 h-9`;
// "Hủy" và "Ghi lại": phần bên phải sóng rộng bằng nhau lúc ghi và lúc nghe lại, để bấm dừng thì sóng đứng yên
const CANCEL_BTN = `${OUTLINE_BTN} h-9 justify-center ml-2 w-24 sm:ml-0 sm:w-14`;
const REDO_BTN = `${OUTLINE_BTN} h-9 justify-center w-24`;

// Câu mẫu "đã ghi" không có file âm thanh: sóng minh hoạ dài 4 giây, nút nghe tắt
const demoWave = (seed) => ({ peaks: generatePeaks(seed, 50).map((height) => 0.6 * height ** 2), position: 0 });

export default function ReviewTextSample() {
  const [tasks, setTasks] = useState(MOCK_TASKS);
  const [taskId, setTaskId] = useState(MOCK_TASKS[0].taskId);
  const [index, setIndex] = useState(() => firstPending(MOCK_TASKS[0].scripts));
  const [filter, setFilter] = useState("all");
  const [recordings, setRecordings] = useState({}); // { [scriptId]: { cs?: { url, wave }, vi?: { url, wave } } }
  const [readyPart, setReadyPart] = useState(null); // câu đã bấm "Sẵn sàng ghi", chờ bấm "Bắt đầu ghi" ("cs" | "vi")
  const [showReport, setShowReport] = useState(false);
  const recorder = useRecorder();

  const task = tasks.find((t) => t.taskId === taskId);
  const { scripts } = task;
  const sentence = scripts[index];
  const status = STATUS[sentence.status];
  const flagged = Boolean(sentence.pronunciationFlagged);
  const textLength = Math.max(stripTags(sentence.csContent).length, sentence.viPlain.length);
  const pending = isPending(sentence);
  const takes = recordings[sentence.scriptId] ?? {};
  const isRecording = recorder.part !== null;
  const missing = PARTS.filter((p) => !takes[p.key]); // rỗng = đủ 2 bản, gửi được
  const canSubmit = pending && !isRecording && missing.length === 0;
  const nextPending = nextPendingIndex(scripts, index);

  const items = scripts
    .map((s, i) => ({ ...s, i }))
    .filter((s) => matchesFilter(s, filter));

  // Mở câu xong bỏ chọn nút vừa bấm -> phím Space / Enter dùng được ngay
  const openSentence = (i) => {
    setIndex(i);
    setReadyPart(null);
    document.activeElement?.blur();
  };

  const handleTaskChange = (e) => {
    const next = tasks.find((t) => t.taskId === Number(e.target.value));
    setTaskId(next.taskId);
    setIndex(firstPending(next.scripts));
    setReadyPart(null);
    setFilter("all");
    e.target.blur();
  };

  // Đổi trạng thái câu đang mở rồi sang câu chưa ghi kế tiếp
  const finishSentence = (newStatus) => {
    const updated = scripts.map((s, i) => (i === index ? { ...s, status: newStatus } : s));
    setTasks((prev) => prev.map((t) => (t.taskId === taskId ? { ...t, scripts: updated } : t)));
    const next = nextPendingIndex(updated, index);
    if (next !== -1) openSentence(next);
  };

  const toggleFlag = () =>
    setTasks((prev) =>
      prev.map((t) =>
        t.taskId === taskId
          ? { ...t, scripts: t.scripts.map((s, i) => (i === index ? { ...s, pronunciationFlagged: !s.pronunciationFlagged } : s)) }
          : t,
      ),
    );

  const setTake = (key, take) => {
    if (takes[key]) URL.revokeObjectURL(takes[key].url);
    setRecordings((prev) => ({ ...prev, [sentence.scriptId]: { ...prev[sentence.scriptId], [key]: take } }));
  };

  // Ghi lại: bỏ bản cũ rồi chờ bấm "Bắt đầu ghi"
  const redoPart = (key) => {
    setTake(key, undefined);
    setReadyPart(key);
  };

  // Hai bước: "Sẵn sàng ghi" (chưa mở micro) -> "Bắt đầu ghi". Ghi câu nào trước cũng được; "Hủy" luôn đưa về "Sẵn sàng ghi"
  const startPart = async (key) => {
    const ok = await recorder.start(key);
    if (!ok) toast.error("Không mở được micro.", { description: "Cho phép trình duyệt dùng micro rồi thử lại." });
  };

  const stopPart = async ({ keep }) => {
    const key = recorder.part;
    const take = await recorder.stop();
    setReadyPart(null);
    if (!take) return;
    if (keep) setTake(key, take);
    else URL.revokeObjectURL(take.url);
  };

  const submit = () => {
    finishSentence("recorded");
    toast.success(`Đã gửi câu ${index + 1} (dữ liệu mẫu).`);
  };

  const goToNextPending = () => {
    if (filter !== "all") setFilter("pending");
    openSentence(nextPending);
  };

  // Nút lớn chỉ để gửi; câu đã xong thì để đi tới câu chưa ghi
  let primary = null;
  if (pending) {
    let label = nextPending === index ? "Gửi bản ghi" : "Gửi và sang câu tiếp";
    if (isRecording) label = "Đang ghi âm";
    else if (missing.length === 2) label = "Ghi đủ 2 câu để gửi";
    else if (missing.length === 1) label = `Còn ${missing[0].name} chưa ghi`;
    primary = { run: submit, enabled: canSubmit, label, Icon: isRecording ? Mic : Send, color: STATUS.recorded.solid };
  } else if (nextPending !== -1) {
    primary = { run: goToNextPending, enabled: true, label: `Tới câu ${nextPending + 1} chưa ghi`, Icon: ArrowRight, color: ACCENT };
  }

  // Phím tắt khi không chọn nút nào: Space = sẵn sàng / bắt đầu / dừng, Enter = nút lớn (tách phím để không gửi nhầm); ↑ ↓ = đổi câu
  useEffect(() => {
    const onKeyDown = (e) => {
      if (showReport || e.target.closest?.("input, select, textarea")) return;
      if (e.target === document.body && (e.code === "Space" || e.key === "Enter")) {
        e.preventDefault();
        if (e.repeat) return;
        if (e.key === "Enter") {
          if (primary?.enabled) primary.run();
        } else if (isRecording) stopPart({ keep: true });
        else if (pending && readyPart) startPart(readyPart);
        else if (pending && missing.length > 0) setReadyPart(missing[0].key);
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

  // Bấm nút bằng chuột xong thì nhả nút ra, không thì Space / Enter bấm lại nút đó (detail = 0 là bấm bằng phím, giữ nguyên)
  const releaseButton = (e) => {
    if (e.detail > 0 && e.target.closest("button")) document.activeElement?.blur();
  };

  const closeReport = useCallback(() => setShowReport(false), []);

  return (
    // Màn lớn: 2 cột cao đúng phần còn lại của màn hình, chỉ danh sách câu cuộn
    <div className="text-left max-w-6xl mx-auto font-sans flex flex-col gap-3 lg:h-full">
      <div className="flex-1 min-h-0 flex flex-col lg:flex-row gap-3" onClick={releaseButton}>
        <SentenceList
          className="order-2 lg:order-1 h-[480px] lg:h-auto lg:w-[340px] shrink-0"
          header={
            <TaskHeader
              tasks={tasks}
              taskId={task.taskId}
              title={task.description}
              deadline={task.deadline}
              recorded={scripts.filter((s) => s.status === "recorded").length}
              total={scripts.length}
              onChange={handleTaskChange}
            />
          }
          scripts={scripts}
          items={items}
          index={index}
          drafts={recordings}
          filter={filter}
          onFilter={setFilter}
          onSelect={openSentence}
          disabled={isRecording}
        />

        {/* PHÒNG THU */}
        <section
          aria-label={`Câu ${index + 1}`}
          className="order-1 lg:order-2 flex-1 min-w-0 min-h-0 bg-white rounded-2xl flex flex-col overflow-hidden"
          style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 6px 20px rgba(16,17,20,0.05)" }}
        >
          <div className="shrink-0 h-12 pl-5 pr-4 flex items-center gap-2.5">
            <span className="shrink-0 whitespace-nowrap text-ui font-label tabular-nums" style={{ color: TEXT_HEADING }}>Câu {index + 1}</span>
            <span className="shrink-0 whitespace-nowrap px-2 py-0.5 rounded-full inline-flex items-center gap-1 text-caption font-label" style={{ color: status.color, background: status.bg }}>
              {status.Icon && <status.Icon className="w-3 h-3" strokeWidth={3} />}
              {status.label}
            </span>
            <span className="max-sm:hidden shrink-0 whitespace-nowrap px-2 py-0.5 rounded-full text-caption font-label bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
            <span className="ml-auto" />
            <button
              type="button"
              onClick={toggleFlag}
              disabled={isRecording}
              aria-pressed={flagged}
              aria-label={flagged ? "Bỏ đánh dấu phát âm" : "Đánh dấu phát âm"}
              className={`${OUTLINE_BTN} h-8`}
              style={flagged ? { color: "#8A6100", background: "#FFF8E6", border: `1px solid ${WARNING}66` } : { color: TEXT_BODY, border: `1px solid ${BORDER_LIGHT}` }}
            >
              <Volume2 className="w-4 h-4" />
              <span className="max-sm:hidden">{flagged ? "Đã đánh dấu phát âm" : "Đánh dấu phát âm"}</span>
            </button>
            {pending && (
              <button
                type="button"
                onClick={() => setShowReport(true)}
                disabled={isRecording}
                className={`${ROUND_BTN} h-9 pl-1 pr-3`}
                style={{ color: STATUS.reported.color, border: `1px solid ${BORDER_LIGHT}` }}
              >
                <span className={`${ROUND_ICON} w-7 h-7`} style={{ background: DANGER }}><Flag className="w-3.5 h-3.5" /></span>
                Báo lỗi
              </button>
            )}
          </div>

          {/* 2 thẻ chia đều chiều cao: câu ở giữa, âm thanh gắn liền đáy thẻ */}
          <div className="flex-1 min-h-0 overflow-y-auto px-4 flex flex-col gap-3">
            {/* Nhiệm vụ ghi âm lại: nhắc lần trước sai gì để lần này sửa đúng chỗ */}
            {pending && sentence.redo?.reason && (
              <div className="shrink-0 px-3 py-2 rounded-xl flex items-start gap-2 text-meta bg-[#FFF8EE] text-[#8B5E0F] border border-[#F5DFC0]">
                <RotateCcw className="w-4 h-4 mt-0.5 shrink-0" />
                <p><span className="font-label">Lý do lần trước bị từ chối: {sentence.redo.reason}. </span>{sentence.redo.comment}</p>
              </div>
            )}
            {PARTS.map((part) => {
              const live = recorder.part === part.key;
              const dimmed = isRecording && !live;
              const take = takes[part.key];
              const done = !live && (Boolean(take) || sentence.status === "recorded");
              const ready = pending && !live && readyPart === part.key;
              const tone = live ? DANGER : ready ? ACCENT : null; // chỉ nổi viền khi đã bấm "Sẵn sàng ghi" hoặc đang ghi
              const tagged = part.key === "cs" ? sentence.csContent : sentence.viContent;
              return (
                <div
                  key={part.key}
                  className="flex-1 min-h-fit rounded-2xl flex flex-col transition-all"
                  style={{
                    border: `1.5px solid ${tone ?? BORDER_LIGHT}`,
                    boxShadow: tone ? `0 0 0 4px ${tone}14` : "none",
                  }}
                >
                  <div className="shrink-0 px-4 pt-3 flex items-center gap-2 text-meta font-label" style={{ color: tone ?? TEXT_BODY }}>
                    <span
                      className="w-5 h-5 rounded-full inline-flex items-center justify-center text-caption tabular-nums"
                      style={done ? { background: STATUS.recorded.solid, color: "#FFFFFF" } : { border: `1.5px solid ${tone ?? "#C7C4B8"}` }}
                    >
                      {done && <Check className="w-3 h-3" strokeWidth={3.5} />}
                    </span>
                    {part.title}
                    {take && <span className="text-caption" style={{ color: ACCENT }}>· Chưa gửi</span>}
                  </div>

                  <div className={`flex-1 px-3 py-2 flex flex-col items-center justify-center gap-2 text-center transition-opacity ${dimmed ? "opacity-45" : ""}`}>
                    {/* Mọi câu chung một cỡ chữ (24px, câu gán nhãn 16px) để đổi câu không bị nhảy chữ */}
                    <p className="font-label text-[24px] leading-[34px]" style={{ color: TEXT_HEADING, textWrap: "balance" }}>
                      {part.key === "cs" ? <CodeSwitchText transcript={sentence.csContent} accent={ACCENT} /> : sentence.viPlain}
                    </p>
                    {/* Nhãn [vi]/[en] bắt buộc luôn hiện, nguyên chuỗi API trả về */}
                    <p
                      className="px-3 py-1 rounded-xl text-[16px] leading-6"
                      style={{ background: SURFACE_PAGE, color: TEXT_HEADING, textWrap: "balance", maxWidth: textLength > LONG_SENTENCE ? twoLineWidth(tagged.length) : undefined }}
                    >
                      {renderTagged(tagged)}
                    </p>
                  </div>

                  {/* Ghi, dừng, nghe lại đều nằm ngay dưới câu đang đọc. Chiều cao cố định để câu không nhảy khi đổi trạng thái */}
                  <div className="shrink-0 h-14 pl-4 pr-3 rounded-b-2xl flex items-center gap-2 sm:gap-3 transition-colors" style={{ background: tone ? `${tone}0F` : "transparent" }}>
                    {live ? (
                      <>
                        <LiveWave meter={recorder.meter} name={part.name} onStop={() => stopPart({ keep: true })} />
                        <button key="cancel" type="button" onClick={() => stopPart({ keep: false })} aria-label={`Hủy bản đang ghi ${part.name}`} className={CANCEL_BTN} style={{ color: TEXT_BODY, border: `1px solid ${BORDER_LIGHT}` }}>
                          Hủy
                        </button>
                      </>
                    ) : ready ? (
                      <>
                        {/* detail > 1 là bấm đúp "Sẵn sàng ghi": không ghi ngay */}
                        <button
                          key="start"
                          type="button"
                          onClick={(e) => e.detail <= 1 && startPart(part.key)}
                          aria-label={`Bắt đầu ghi ${part.name}`}
                          className={RECORD_BTN}
                          style={{ background: ACCENT, color: "#FFFFFF" }}
                        >
                          <span className={RECORD_ICON} style={{ background: "#FFFFFF", color: ACCENT }}><Mic className="w-4 h-4" /></span>
                          Bắt đầu ghi
                        </button>
                        <span className="flex-1 min-w-0" style={DOT_TRACK} aria-hidden="true" />
                        <button key="unready" type="button" onClick={() => setReadyPart(null)} aria-label={`Hủy ghi ${part.name}`} className={CANCEL_BTN} style={{ color: TEXT_BODY, border: `1px solid ${BORDER_LIGHT}` }}>
                          Hủy
                        </button>
                      </>
                    ) : done ? (
                      <>
                        <TakePlayer key={take?.url ?? sentence.scriptId} src={take?.url} wave={take ? take.wave : demoWave(`${sentence.scriptId}-${part.key}`)} name={part.name} />
                        {pending && (
                          <button key="redo" type="button" onClick={() => redoPart(part.key)} disabled={isRecording} aria-label={`Ghi lại ${part.name}`} className={REDO_BTN} style={{ color: ACCENT, border: `1px solid ${ACCENT}66` }}>
                            <RotateCcw className="w-4 h-4" /> Ghi lại
                          </button>
                        )}
                      </>
                    ) : pending ? (
                      <button type="button" onClick={() => setReadyPart(part.key)} disabled={isRecording} aria-label={`Sẵn sàng ghi ${part.name}`} className={RECORD_BTN} style={{ color: ACCENT, background: `${ACCENT}1A` }}>
                        <span className={RECORD_ICON} style={{ background: ACCENT }}><Mic className="w-4 h-4" /></span>
                        Sẵn sàng ghi
                      </button>
                    ) : (
                      <p className="text-meta" style={{ color: TEXT_BODY }}>Chưa ghi</p>
                    )}
                  </div>
                </div>
              );
            })}
          </div>

          {/* NÚT LỚN: chỉ để gửi, chưa đủ 2 bản thì nhạt màu và nói còn thiếu gì */}
          <div className="shrink-0 px-4 pt-3 pb-4 flex flex-col items-center gap-2">
            {primary ? (
              <button
                type="button"
                onClick={primary.run}
                disabled={!primary.enabled}
                className="w-full h-13 rounded-2xl text-body font-label inline-flex items-center justify-center gap-2 outline-none focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-[#3563C9] enabled:hover:opacity-90 enabled:active:scale-[0.99] disabled:cursor-not-allowed transition-all"
                style={primary.enabled ? { background: primary.color, color: "#FFFFFF", boxShadow: `0 8px 20px ${primary.color}40` } : { background: STATUS.recorded.bg, color: STATUS.recorded.color }}
              >
                <primary.Icon className="w-4 h-4" /> {primary.label}
              </button>
            ) : (
              <p className="w-full h-13 rounded-2xl text-body font-label inline-flex items-center justify-center gap-2" style={{ background: STATUS.recorded.bg, color: STATUS.recorded.color }}>
                <Check className="w-4 h-4" strokeWidth={3} /> Không còn câu nào cần ghi
              </p>
            )}
            {sentence.status === "reported" && (
              <p className="text-caption" style={{ color: TEXT_BODY }}>Câu này đang chờ Reviewer kiểm tra, bạn chưa cần ghi.</p>
            )}
          </div>
        </section>
      </div>

      {showReport && (
        <ReportDialog
          number={index + 1}
          reasons={MOCK_REPORT_REASONS}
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
