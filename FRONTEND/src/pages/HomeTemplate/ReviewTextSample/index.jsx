import { useCallback, useEffect, useState } from "react";
import { toast } from "sonner";
import { ArrowRight, Check, Flag, Mic, RotateCcw, Send, Square } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import WaveformInline from "../../../components/AudioPlayer/WaveformInline";
import {
  SPEAKER_ACCENT as ACCENT,
  SURFACE_PAGE,
  TEXT_HEADING,
  TEXT_BODY,
  BORDER_LIGHT,
  DANGER,
} from "../../../constants/theme";
import LiveWave from "../ReviewText/LiveWave";
import ReportDialog from "../ReviewText/ReportDialog";
import SentenceList from "../ReviewText/SentenceList";
import TaskHeader from "../ReviewText/TaskHeader";
import useRecorder from "../ReviewText/useRecorder";
import { STATUS, isPending, matchesFilter, nextPendingIndex, stripTags } from "../ReviewText/sentenceStatus";
import { MOCK_REPORT_REASONS, MOCK_TASKS } from "./mockData";

/**
 * TRANG MẪU "Câu chờ ghi âm (mẫu)" kiểu phòng thu: danh sách câu bên trái, đọc và ghi âm ngay bên phải.
 * Gộp 3 trang Duyệt văn bản -> Ghi âm -> Gửi của luồng thật vào 1 màn hình: mỗi thẻ tự ghi / dừng / ghi lại, nút lớn chỉ để gửi.
 * Dữ liệu minh hoạ, không gọi API; bản ghi chỉ nằm trong trình duyệt, tải lại trang là mất.
 */

const PARTS = [
  { key: "cs", label: "VI-EN", title: "Câu Việt-Anh", name: "câu Việt-Anh" },
  { key: "vi", label: "VI", title: "Câu tiếng Việt", name: "câu tiếng Việt" },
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

const OUTLINE_BTN = "shrink-0 h-8 px-3.5 rounded-full inline-flex items-center gap-1.5 text-ui font-label transition-all hover:brightness-95 disabled:opacity-40";
// Micro, dừng và nút phát lại cùng một chỗ, cùng cỡ: tay không phải di chuột
const ROUND_BTN = "shrink-0 h-9 -ml-1 pl-1 pr-3 rounded-full inline-flex items-center gap-2.5 text-ui font-label bg-white transition-all hover:brightness-95 disabled:opacity-40";
// Thanh nghe lại: cùng chiều cao và màu nền với nút "Sẵn sàng ghi"; sóng âm và thời gian đậm hơn để rõ trên nền xanh
const PLAYER_PILL = "flex-1 min-w-0 h-9 -ml-1 pl-1 pr-2 rounded-full flex items-center";
const PLAYER_TONE = "w-full [&>div]:brightness-[0.82] [&>div]:saturate-200 [&>span]:text-[#3563C9]! [&>span]:text-right";
const ROUND_ICON = "w-7 h-7 rounded-full inline-flex items-center justify-center text-white";

export default function ReviewTextSample() {
  const [tasks, setTasks] = useState(MOCK_TASKS);
  const [taskId, setTaskId] = useState(MOCK_TASKS[0].taskId);
  const [index, setIndex] = useState(() => firstPending(MOCK_TASKS[0].scripts));
  const [filter, setFilter] = useState("all");
  const [recordings, setRecordings] = useState({}); // { [scriptId]: { cs?: url, vi?: url } }
  const [readyPart, setReadyPart] = useState(null); // câu đã bấm "Sẵn sàng ghi", chờ bấm "Bắt đầu ghi" ("cs" | "vi")
  const [showReport, setShowReport] = useState(false);
  const recorder = useRecorder();

  const task = tasks.find((t) => t.taskId === taskId);
  const { scripts } = task;
  const sentence = scripts[index];
  const status = STATUS[sentence.status];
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

  const setTake = (key, url) => {
    if (takes[key]) URL.revokeObjectURL(takes[key]);
    setRecordings((prev) => ({ ...prev, [sentence.scriptId]: { ...prev[sentence.scriptId], [key]: url } }));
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
    const url = (await recorder.stop())?.url;
    setReadyPart(null);
    if (!url) return;
    if (keep) setTake(key, url);
    else URL.revokeObjectURL(url);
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
            <span className="text-ui font-label tabular-nums" style={{ color: TEXT_HEADING }}>Câu {index + 1}</span>
            <span className="px-2 py-0.5 rounded-full inline-flex items-center gap-1 text-caption font-label" style={{ color: status.color, background: status.bg }}>
              {status.Icon && <status.Icon className="w-3 h-3" strokeWidth={3} />}
              {status.label}
            </span>
            <span className="px-2 py-0.5 rounded-full text-caption font-label bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
            {sentence.redo && <span className="px-2 py-0.5 rounded-full text-caption font-label bg-[#FEF6E7] text-[#8B5E0F]">Ghi âm lại</span>}
            <span className="ml-auto" />
            {pending && (
              <button
                type="button"
                onClick={() => setShowReport(true)}
                disabled={isRecording}
                className={ROUND_BTN}
                style={{ color: STATUS.reported.color, border: `1px solid ${BORDER_LIGHT}` }}
              >
                <span className={ROUND_ICON} style={{ background: DANGER }}><Flag className="w-3.5 h-3.5" /></span>
                Báo lỗi
              </button>
            )}
          </div>

          {/* Nhiệm vụ ghi âm lại: nói rõ lần trước sai gì để lần này sửa đúng chỗ */}
          {sentence.redo && pending && (
            <div className="shrink-0 mx-4 mb-3 px-3 py-2 rounded-xl flex items-start gap-2 text-meta bg-[#FFF8EE] text-[#8B5E0F]" style={{ border: "1px solid #F5DFC0" }}>
              <RotateCcw className="w-4 h-4 mt-0.5 shrink-0" />
              {sentence.redo.reason ? (
                <p><span className="font-label">Lần trước bị từ chối: {sentence.redo.reason}.</span> {sentence.redo.comment}. Ghi lại cả hai câu.</p>
              ) : (
                <p><span className="font-label">Câu này chưa ghi kịp hạn trước.</span> Ghi bổ sung cả hai câu.</p>
              )}
            </div>
          )}

          {/* 2 thẻ chia đều chiều cao: câu ở giữa, âm thanh gắn liền đáy thẻ nên không có khoảng trống lơ lửng */}
          <div className="flex-1 min-h-0 overflow-y-auto px-4 flex flex-col gap-3">
            {PARTS.map((part) => {
              const live = recorder.part === part.key;
              const dimmed = isRecording && !live;
              const url = takes[part.key];
              const done = !live && (Boolean(url) || sentence.status === "recorded");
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
                  </div>

                  <div className={`flex-1 px-3 py-3 flex flex-col items-center justify-center gap-2 text-center transition-opacity ${dimmed ? "opacity-45" : ""}`}>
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

                  {/* Ghi, dừng, nghe lại, ghi lại đều nằm ngay dưới câu đang đọc; chỉ có màu nền khi sẵn sàng (xanh) hoặc đang ghi (đỏ) */}
                  <div className="shrink-0 h-12 pl-4 pr-2 rounded-b-2xl flex items-center gap-2" style={{ background: tone ? `${tone}0F` : "transparent" }}>
                    {live ? (
                      <>
                        <button key="stop" type="button" onClick={() => stopPart({ keep: true })} className={ROUND_BTN} style={{ color: STATUS.reported.color }}>
                          <span className={ROUND_ICON} style={{ background: DANGER }}><Square className="w-3 h-3" fill="currentColor" /></span>
                          Dừng
                        </button>
                        <div className="flex-1 min-w-0 pr-2"><LiveWave analyser={recorder.analyser} /></div>
                        <button key="cancel" type="button" onClick={() => stopPart({ keep: false })} aria-label={`Hủy bản đang ghi ${part.name}`} className={OUTLINE_BTN} style={{ color: TEXT_BODY, background: "#FFFFFF", border: `1px solid ${BORDER_LIGHT}` }}>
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
                          className={ROUND_BTN}
                          style={{ background: ACCENT, color: "#FFFFFF" }}
                        >
                          <span className={ROUND_ICON} style={{ background: "#FFFFFF", color: ACCENT }}><Mic className="w-3.5 h-3.5" /></span>
                          Bắt đầu ghi
                        </button>
                        <button key="unready" type="button" onClick={() => setReadyPart(null)} aria-label={`Hủy ghi ${part.name}`} className={`ml-auto ${OUTLINE_BTN}`} style={{ color: TEXT_BODY, background: "#FFFFFF", border: `1px solid ${BORDER_LIGHT}` }}>
                          Hủy
                        </button>
                      </>
                    ) : done ? (
                      <>
                        <div className={PLAYER_PILL} style={{ background: `${ACCENT}1A` }}>
                          <WaveformInline src={url} label={part.label} demoSeed={`${sentence.scriptId}-${part.key}`} demoDuration={4} large className={PLAYER_TONE} />
                        </div>
                        {pending && (
                          <button key="redo" type="button" onClick={() => redoPart(part.key)} disabled={isRecording} aria-label={`Ghi lại ${part.name}`} className={OUTLINE_BTN} style={{ color: ACCENT, background: "#FFFFFF", border: `1px solid ${ACCENT}66` }}>
                            <RotateCcw className="w-4 h-4" /> Ghi lại
                          </button>
                        )}
                      </>
                    ) : pending ? (
                      <button type="button" onClick={() => setReadyPart(part.key)} disabled={isRecording} aria-label={`Sẵn sàng ghi ${part.name}`} className={ROUND_BTN} style={{ color: ACCENT, background: `${ACCENT}1A` }}>
                        <span className={ROUND_ICON} style={{ background: ACCENT }}><Mic className="w-3.5 h-3.5" /></span>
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
