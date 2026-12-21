import { useEffect, useState } from "react";
import { ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { DONE, REVIEW } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { ArrowRight, Calendar, CalendarCheck, Check, Clapperboard, MessageSquarePlus, Mic, Minus, Plus, ShieldCheck, X } from "lucide-react";
import {
  CONTRIB_DAYS, DEFAULT_DAYS, addDays, advanceNote, buildContribSchedule, buildSchedule, dm, dmy, extendContrib, extendSchedule, fmt,
  isContribution, lastStage, nextLabel, rangeOf, reserveDays, stageNameOf, stagesOf, todayISO,
} from "./stageLogic";
import { CANCEL_BTN, INPUT, PRIMARY_BTN } from "./styles";

// Khung hộp thoại chung: đóng bằng Esc, bấm nền hoặc nút X
export function Dialog({ title, sub, width = "max-w-[480px]", onClose, children, footer }) {
  useEffect(() => {
    const esc = (e) => e.key === "Escape" && onClose();
    document.addEventListener("keydown", esc);
    return () => document.removeEventListener("keydown", esc);
  }, [onClose]);
  return (
    <div role="dialog" aria-modal="true" aria-label={title} className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/40" onClick={onClose}>
      <div className={`w-full ${width} max-h-[90vh] flex flex-col rounded-2xl bg-white dark:bg-[#1C1D22] border border-[#E5E2D8] dark:border-gray-800 shadow-[0_20px_60px_rgba(16,17,20,0.2)] dropdown-pop`} onClick={(e) => e.stopPropagation()}>
        <div className="shrink-0 px-5 pt-4 flex items-start justify-between gap-3">
          <div className="min-w-0">
            <p className="type-label font-label text-[#16171C] dark:text-gray-100">{title}</p>
            {sub && <p className="mt-0.5 type-caption text-[#6E7078] dark:text-gray-400 truncate">{sub}</p>}
          </div>
          <button type="button" onClick={onClose} aria-label="Đóng" className="p-1 rounded-lg text-[#6E7078] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer"><X className="w-4 h-4" /></button>
        </div>
        <div className="min-h-0 overflow-y-auto px-5 py-4 space-y-4">{children}</div>
        <div className="shrink-0 px-5 py-3 flex justify-end gap-2 border-t border-[#E5E2D8] dark:border-gray-800">
          <button type="button" onClick={onClose} className={CANCEL_BTN}>Huỷ</button>
          {footer}
        </div>
      </div>
    </div>
  );
}

const Choice = ({ name, checked, disabled, onChange, title, hint }) => (
  <label className={`flex items-start gap-3 px-3.5 py-3 rounded-xl border transition-colors ${disabled ? "opacity-50 cursor-not-allowed" : "cursor-pointer"} ${checked ? "border-[#15803D] bg-[#15803D]/[0.05]" : "border-[#E5E2D8] dark:border-gray-700"}`}>
    <input type="radio" name={name} checked={checked} disabled={disabled} onChange={onChange} className="mt-0.5 w-4 h-4 accent-[#15803D]" />
    <span>
      <span className="block type-ui text-[#16171C] dark:text-gray-100">{title}</span>
      <span className="block type-caption text-[#6E7078] dark:text-gray-400">{hint}</span>
    </span>
  </label>
);

function Stepper({ value, min = 1, max = 30, onChange, label }) {
  const btn = "w-8 h-8 rounded-lg inline-flex items-center justify-center text-[#4A4C53] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer disabled:opacity-30 disabled:cursor-not-allowed";
  return (
    <span className="inline-flex items-center rounded-lg border border-[#E5E2D8] dark:border-gray-700">
      <button type="button" aria-label={`Bớt ngày ${label}`} disabled={value <= min} onClick={() => onChange(value - 1)} className={btn}><Minus className="w-3.5 h-3.5" /></button>
      <span aria-live="polite" className="w-16 text-center type-ui tabular-nums text-[#16171C] dark:text-gray-100">{value} ngày</span>
      <button type="button" aria-label={`Thêm ngày ${label}`} disabled={value >= max} onClick={() => onChange(value + 1)} className={btn}><Plus className="w-3.5 h-3.5" /></button>
    </span>
  );
}

/* ---------- Gia hạn giai đoạn ---------- */
export function ExtendStageDialog({ task, onClose, onSave }) {
  const [days, setDays] = useState(2);
  const [mode, setMode] = useState("keep");
  const contrib = isContribution(task);
  const spare = contrib ? 0 : reserveDays(task.schedule);
  const isLast = task.stage === lastStage(task);
  const canKeep = !contrib && !isLast && days < spare;
  const keepEnd = canKeep && mode === "keep";
  const next = contrib ? extendContrib(task.schedule, task.stage, days) : extendSchedule(task.schedule, task.stage, days, keepEnd);
  return (
    <Dialog
      title={`Gia hạn giai đoạn ${stageNameOf(task)}`}
      sub={task.taskName}
      onClose={onClose}
      footer={<button type="button" onClick={() => onSave(next, days)} className={PRIMARY_BTN}><CalendarCheck className="w-4 h-4" /> Gia hạn {days} ngày</button>}
    >
      <div className="flex items-center justify-between gap-3">
        <span className="type-ui text-[#16171C] dark:text-gray-100">Thêm bao nhiêu ngày</span>
        <Stepper value={days} max={14} onChange={setDays} label="gia hạn" />
      </div>
      {!isLast && !contrib && (
        <div className="space-y-2" role="radiogroup" aria-label="Lấy ngày từ đâu">
          <Choice name="extend" checked={keepEnd} disabled={!canKeep} onChange={() => setMode("keep")} title="Lấy ngày từ Dự phòng" hint={canKeep ? `Ngày chốt vẫn là ${dmy(task.schedule.reserveEnd)}, Dự phòng còn ${spare - days} ngày.` : `Dự phòng chỉ có ${spare} ngày, không đủ để lấy.`} />
          <Choice name="extend" checked={!keepEnd} onChange={() => setMode("shift")} title="Lùi cả lịch" hint={`Ngày chốt dời sang ${dmy(addDays(task.schedule.reserveEnd, days))}.`} />
        </div>
      )}
      <ul className="rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] px-3.5 py-2">
        {stagesOf(task).filter((s) => s.key >= task.stage).map((s) => {
          const a = rangeOf(task, s.key);
          const b = rangeOf({ ...task, schedule: next }, s.key);
          const changed = a.from !== b.from || a.to !== b.to;
          return (
            <li key={s.key} className="py-1 flex items-center gap-2 type-meta tabular-nums text-[#6E7078] dark:text-gray-400">
              <span className="w-24 text-[#16171C] dark:text-gray-100">{s.name}</span>
              <span>{dm(a.from)} – {dm(a.to)}</span>
              {changed && <><ArrowRight className="w-3.5 h-3.5" /><span className="font-label text-[#16171C] dark:text-gray-100">{dm(b.from)} – {dm(b.to)}</span></>}
            </li>
          );
        })}
      </ul>
    </Dialog>
  );
}

/* ---------- Chuyển giai đoạn / chốt ---------- */
export function AdvanceDialog({ task, onClose, onConfirm }) {
  const label = nextLabel(task);
  return (
    <Dialog title={label} sub={task.taskName} width="max-w-[420px]" onClose={onClose} footer={<button type="button" onClick={onConfirm} className={PRIMARY_BTN}>{label}</button>}>
      <p className="type-ui text-[#16171C] dark:text-gray-100">{advanceNote(task)}</p>
    </Dialog>
  );
}

/* ---------- Chia việc câu đóng góp: giống hộp Chia việc của trang thật ----------
   Speaker và reviewer đều 1 hoặc nhiều người; mỗi bên chia đủ chỉ tiêu, thêm hay bỏ người thì tự chia đều lại. */
const evenQty = (rows, total) => rows.map((r, i) => ({ ...r, targetQty: String(Math.floor(total / rows.length) + (i < total % rows.length ? 1 : 0)) }));
const QTY_INPUT = "h-10 w-full px-3 text-right tabular-nums type-ui bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-lg outline-none focus:border-[#15803D]";
const REMOVE_BTN = "w-8 h-8 rounded-lg inline-flex items-center justify-center text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 hover:text-[#B42318] cursor-pointer disabled:opacity-30 disabled:cursor-not-allowed";
const sumQty = (rows) => rows.reduce((n, p) => n + (Number(p.targetQty) || 0), 0);
function sideError(rows, who, doneWord, total) {
  const sum = sumQty(rows);
  const low = rows.find((p) => (Number(p.targetQty) || 0) < (p.done || 0));
  if (!rows.length) return `Chọn ít nhất 1 ${who}.`;
  if (sum < total) return `Bên ${who} còn thiếu ${fmt(total - sum)} câu.`;
  if (sum > total) return `Bên ${who} đang chia dư ${fmt(sum - total)} câu.`;
  if (low) return `${low.fullName} đã ${doneWord} ${fmt(low.done)} câu, không giao thấp hơn được.`;
  return "";
}

function SplitSide({ title, Icon, color, who, doneWord, rows, setRows, pool, total, touched }) {
  const sum = sumQty(rows);
  const free = pool.filter((p) => !rows.some((r) => r.userId === p.userId));
  const error = sideError(rows, who, doneWord, total);
  return (
    <div className="min-w-0 rounded-xl border border-[#E5E2D8] dark:border-gray-700 px-5 py-4 flex flex-col h-[340px]">
      <p className="type-label font-label text-[#16171C] dark:text-gray-100 inline-flex items-center gap-2"><Icon className="w-4 h-4" style={{ color }} /> {title}</p>
      <div className="mt-2"><ProgressBar done={Math.min(sum, total)} target={total} color={color} /></div>
      <p className="mt-1.5 type-meta tabular-nums" style={{ color: sum === total ? "#1E7A4F" : sum > total ? "#B42318" : "#8B5E0F" }}>Đã chia {fmt(sum)} / {fmt(total)} câu</p>
      <div className="mt-4 -mr-2 pr-2 min-h-0 overflow-y-auto space-y-2">
        {rows.map((p) => (
          <div key={p.userId} className="grid grid-cols-[minmax(0,1fr)_120px_32px] items-center gap-3 type-ui">
            <span className="truncate text-[#16171C] dark:text-gray-200">{p.fullName}{p.done > 0 && <span className="ml-1.5 type-meta text-[#9A9CA3]">đã {doneWord} {fmt(p.done)}</span>}</span>
            <input inputMode="numeric" value={p.targetQty} placeholder="0" aria-label={`Số câu giao cho ${p.fullName}`} onChange={(e) => setRows((list) => list.map((x) => (x.userId === p.userId ? { ...x, targetQty: e.target.value.replace(/\D/g, "") } : x)))} className={QTY_INPUT} />
            <button type="button" disabled={p.done > 0} onClick={() => setRows((list) => evenQty(list.filter((x) => x.userId !== p.userId), total))} title={p.done > 0 ? `Người này đã ${doneWord}, không bỏ ra được` : `Bỏ ${p.fullName}`} aria-label={`Bỏ ${p.fullName}`} className={REMOVE_BTN}><X className="w-4 h-4" /></button>
          </div>
        ))}
      </div>
      {free.length > 0 && (
        <label className="mt-3 shrink-0 relative flex items-center h-10 px-3 rounded-lg border border-dashed border-[#D8D5CB] dark:border-gray-700 type-ui text-[#6E7078] dark:text-gray-400 hover:border-[#15803D] hover:text-[#15803D] cursor-pointer transition-colors">
          <Plus className="w-4 h-4 mr-2" /> Thêm {who}
          <select value="" aria-label={`Thêm ${who}`} onChange={(e) => { const u = free.find((x) => x.userId === Number(e.target.value)); if (u) setRows((list) => evenQty([...list, { userId: u.userId, fullName: u.fullName, done: 0 }], total)); }} className="absolute inset-0 opacity-0 cursor-pointer">
            <option value="">Chọn {who}</option>
            {free.map((u) => <option key={u.userId} value={u.userId}>{u.fullName}</option>)}
          </select>
        </label>
      )}
      {touched && error && <p className="shrink-0 pt-2 type-meta text-[#B42318]">{error}</p>}
    </div>
  );
}

const toRows = (people) => people.map((p) => ({ ...p, targetQty: String(p.targetQty ?? 0), done: p.done || 0 }));
const fromRows = (rows) => rows.map((p) => ({ userId: p.userId, fullName: p.fullName, targetQty: Number(p.targetQty), done: p.done || 0 }));

export function ContributionSplitDialog({ task, speakersPool, reviewersPool, topics = [], onClose, onSave }) {
  const total = task.progress.targetQty;
  const resplit = task.assignees.length > 0 || task.reviewers.length > 0;
  const [speakers, setSpeakers] = useState(() => toRows(task.assignees));
  const [reviewers, setReviewers] = useState(() => toRows(task.reviewers));
  const [touched, setTouched] = useState(false);
  const error = sideError(speakers, "speaker", "viết", total) || sideError(reviewers, "reviewer", "duyệt", total);
  const topic = topics.find((t) => t.code === task.domain)?.name || task.domain;
  const save = () => {
    setTouched(true);
    if (!error) onSave(task.taskId, { assignees: fromRows(speakers), reviewers: fromRows(reviewers) });
  };
  useEffect(() => {
    const esc = (e) => e.key === "Escape" && onClose();
    document.addEventListener("keydown", esc);
    return () => document.removeEventListener("keydown", esc);
  }, [onClose]);

  return (
    <div role="dialog" aria-modal="true" aria-label="Chia việc" className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/40" onClick={onClose}>
      <div className="w-full max-w-5xl max-h-[90vh] overflow-y-auto rounded-2xl bg-white dark:bg-[#1C1D22] border border-[#E5E2D8] dark:border-gray-800 shadow-[0_20px_60px_rgba(16,17,20,0.2)] dropdown-pop" onClick={(e) => e.stopPropagation()}>
        <div className="px-6 pt-5 flex items-start justify-between gap-3">
          <div className="min-w-0">
            <p className="type-card-title text-[#16171C] dark:text-gray-100">{resplit ? "Chia lại" : "Chia việc"} · {task.taskName}</p>
            <p className="mt-0.5 type-caption text-[#9A9CA3] truncate">Câu đóng góp · {topic} · {fmt(total)} câu · {dm(task.schedule.start)} → {dm(task.schedule.reviewEnd)}</p>
          </div>
          <button type="button" onClick={onClose} aria-label="Đóng" className="p-1 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer"><X className="w-4 h-4" /></button>
        </div>
        <div className="px-6 py-5 grid gap-4 md:grid-cols-2">
          <SplitSide title="Speaker viết câu" Icon={Mic} color={DONE} who="speaker" doneWord="viết" rows={speakers} setRows={setSpeakers} pool={speakersPool} total={total} touched={touched} />
          <SplitSide title="Reviewer duyệt" Icon={ShieldCheck} color={REVIEW} who="reviewer" doneWord="duyệt" rows={reviewers} setRows={setReviewers} pool={reviewersPool} total={total} touched={touched} />
        </div>
        <div className="px-6 py-4 flex flex-wrap items-center justify-end gap-2 border-t border-[#E5E2D8] dark:border-gray-800">
          <p className={`mr-auto type-meta ${touched && error ? "text-[#B42318]" : "text-[#9A9CA3]"}`}>
            {touched && error ? error : `Mỗi bên chia đủ ${fmt(total)} câu (Speaker: ${fmt(sumQty(speakers))}/${fmt(total)} · Reviewer: ${fmt(sumQty(reviewers))}/${fmt(total)}).`}
          </p>
          <button type="button" onClick={save} className={`${PRIMARY_BTN} h-10 px-6`}><Check className="w-4 h-4" /> Xong</button>
        </div>
      </div>
    </div>
  );
}

/* ---------- Tạo nhiệm vụ ---------- */
const TYPES = [
  { key: "Recording", label: "Ghi âm", Icon: Mic },
  { key: "Contribution", label: "Câu đóng góp", Icon: MessageSquarePlus },
  { key: "Video", label: "Video hội thoại", Icon: Clapperboard },
];
const CONTRIB_PARTS = [
  { key: "write", name: "1. Đóng góp", from: "start", to: "writeEnd" },
  { key: "review", name: "2. Kiểm duyệt", from: "writeEnd", to: "reviewEnd" },
];
const PARTS = [
  { key: "record", name: "1. Ghi âm", from: "start", to: "recordEnd" },
  { key: "review", name: "2. Kiểm duyệt", from: "recordEnd", to: "reviewEnd" },
  { key: "redo", name: "3. Ghi bù: ghi lại", from: "reviewEnd", to: "redoEnd" },
  { key: "redoReview", name: "3. Ghi bù: duyệt lại", from: "redoEnd", to: "redoReviewEnd" },
  { key: "reserve", name: "4. Dự phòng", from: "redoReviewEnd", to: "reserveEnd" },
];
const Label = ({ text, error, children }) => (
  <label className="block">
    <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">{text}</span>
    <span className="mt-1 block">{children}</span>
    {error && <span className="mt-1 block type-caption text-[#B42318]">{error}</span>}
  </label>
);
const DateField = ({ value, min, onChange, label }) => (
  <span className={`${INPUT} relative flex items-center justify-between tabular-nums`}>
    {dmy(value)} <Calendar className="w-4 h-4 text-[#6E7078]" aria-hidden="true" />
    <input type="date" aria-label={label} min={min} value={value} onClick={(e) => e.currentTarget.showPicker?.()} onChange={(e) => e.target.value && onChange(e.target.value)} className="absolute inset-0 w-full h-full opacity-0 cursor-pointer" />
  </span>
);

export function CreateTaskDialog({ warehouses, topics, videos, onClose, onCreate }) {
  const today = todayISO();
  const [type, setType] = useState("Recording");
  const [name, setName] = useState("");
  const [waveId, setWaveId] = useState("");
  const [topic, setTopic] = useState("");
  const [qty, setQty] = useState("100");
  const [videoIds, setVideoIds] = useState([]);
  const [start, setStart] = useState(today);
  const [end, setEnd] = useState(addDays(today, 13));
  const [days, setDays] = useState(DEFAULT_DAYS);
  const [cdays, setCdays] = useState(CONTRIB_DAYS);
  const [touched, setTouched] = useState(false);

  const isRecording = type === "Recording";
  const wave = warehouses.find((w) => String(w.waveId) === waveId);
  const target = Number(qty);
  const isContrib = type === "Contribution";
  const staged = isRecording || isContrib;
  const schedule = isContrib ? buildContribSchedule(start, cdays) : buildSchedule(start, days);
  const parts = isContrib ? CONTRIB_PARTS : PARTS;
  const partDays = isContrib ? cdays : days;
  const setPartDays = isContrib ? setCdays : setDays;
  const totalDays = Object.values(partDays).reduce((a, b) => a + b, 0);
  const lastDay = isContrib ? schedule.reviewEnd : schedule.reserveEnd;
  const qtyOk = Number.isInteger(target) && target > 0;
  const errors = {
    name: name.trim() ? "" : "Nhập tên nhiệm vụ.",
    source: isRecording ? (wave ? "" : "Chọn kho.") : type === "Contribution" ? (topic ? "" : "Chọn chủ đề.") : videoIds.length ? "" : "Chọn ít nhất 1 video.",
    qty: type === "Video" ? "" : !qtyOk ? "Nhập số câu." : isRecording && wave && target > wave.available ? `Kho chỉ còn ${fmt(wave.available)} câu.` : "",
    end: !staged && end <= start ? "Ngày kết thúc phải sau ngày bắt đầu." : "",
  };
  const show = (k) => (touched ? errors[k] : "");
  const submit = () => {
    setTouched(true);
    if (Object.values(errors).some(Boolean)) return;
    onCreate({ type, name: name.trim(), wave, topic, target, videoIds, start, end, schedule });
  };

  return (
    <Dialog title="Tạo nhiệm vụ mới" width="max-w-2xl" onClose={onClose} footer={<button type="button" onClick={submit} className={PRIMARY_BTN}><Check className="w-4 h-4" /> Tạo và chia việc</button>}>
      <div role="radiogroup" aria-label="Loại nhiệm vụ" className="grid grid-cols-3 gap-2">
        {TYPES.map(({ key, label, Icon }) => (
          <button key={key} type="button" role="radio" aria-checked={type === key} onClick={() => { setType(key); setTouched(false); }} className={`h-10 px-3 rounded-xl border type-ui inline-flex items-center justify-center gap-2 cursor-pointer ${type === key ? "border-[#15803D] bg-[#15803D]/[0.05] text-[#15803D] dark:text-[#86EFAC] font-label" : "border-[#E5E2D8] dark:border-gray-700 text-[#4A4C53] dark:text-gray-300"}`}>
            <Icon className="w-4 h-4" /> {label}
          </button>
        ))}
      </div>
      <Label text="Tên nhiệm vụ" error={show("name")}>
        <input value={name} maxLength={255} onChange={(e) => setName(e.target.value)} placeholder={isContrib ? "Câu đóng góp về công nghệ tháng 1" : type === "Video" ? "Duyệt video hội thoại tháng 1" : "Ghi âm công nghệ tháng 1"} className={INPUT} />
      </Label>
      {type === "Video" ? (
        <div>
          <p className="type-meta font-label text-[#6E7078] dark:text-gray-400">Chọn video</p>
          {videos.map((v) => (
            <label key={v.sourceVideoId} className="mt-2 flex items-center gap-2.5 type-ui text-[#16171C] dark:text-gray-100 cursor-pointer">
              <input type="checkbox" checked={videoIds.includes(v.sourceVideoId)} onChange={() => setVideoIds((ids) => (ids.includes(v.sourceVideoId) ? ids.filter((x) => x !== v.sourceVideoId) : [...ids, v.sourceVideoId]))} className="w-4 h-4 accent-[#15803D]" />
              {v.title} <span className="type-meta text-[#6E7078]">{v.sentenceCount} câu</span>
            </label>
          ))}
          {show("source") && <p className="mt-1 type-caption text-[#B42318]">{errors.source}</p>}
        </div>
      ) : (
        <div className="grid grid-cols-[minmax(0,1fr)_160px] gap-3">
          {isRecording ? (
            <Label text="Lấy câu từ kho" error={show("source")}>
              <select value={waveId} onChange={(e) => setWaveId(e.target.value)} className={`${INPUT} cursor-pointer`}>
                <option value="">Chọn kho</option>
                {warehouses.map((w) => <option key={w.waveId} value={w.waveId}>{w.waveName} · {fmt(w.available)} câu sẵn sàng</option>)}
              </select>
            </Label>
          ) : (
            <Label text="Chủ đề" error={show("source")}>
              <select value={topic} onChange={(e) => setTopic(e.target.value)} className={`${INPUT} cursor-pointer`}>
                <option value="">Chọn chủ đề</option>
                {topics.map((t) => <option key={t.code} value={t.code}>{t.name}</option>)}
              </select>
            </Label>
          )}
          <Label text="Chỉ tiêu (câu)" error={show("qty")}>
            <input inputMode="numeric" value={qty} onChange={(e) => setQty(e.target.value.replace(/\D/g, ""))} className={`${INPUT} tabular-nums`} />
          </Label>
        </div>
      )}
      {isRecording && wave && qtyOk && target <= wave.available && (
        <p className={`type-meta ${wave.available - target < target * 0.1 ? "text-[#8B5E0F] dark:text-[#F4C46A]" : "text-[#6E7078] dark:text-gray-400"}`}>
          Còn {fmt(wave.available - target)} câu dự trữ để thay câu hỏng.{wave.available - target < target * 0.1 && " Nên chừa khoảng 10% chỉ tiêu."}
        </p>
      )}
      <div className={staged ? "" : "grid grid-cols-2 gap-3"}>
        <Label text="Bắt đầu"><DateField label="Ngày bắt đầu" min={today} value={start} onChange={setStart} /></Label>
        {!staged && <Label text="Kết thúc" error={show("end")}><DateField label="Ngày kết thúc" min={addDays(start, 1)} value={end} onChange={setEnd} /></Label>}
      </div>
      {staged && (
        <div>
          <div className="flex items-baseline justify-between gap-3">
            <p className="type-meta font-label text-[#6E7078] dark:text-gray-400">Lịch từng giai đoạn</p>
            <p className="type-meta tabular-nums text-[#16171C] dark:text-gray-100">{totalDays} ngày, chốt {dmy(lastDay)}</p>
          </div>
          <ul className="mt-1 rounded-xl border border-[#E5E2D8] dark:border-gray-700 divide-y divide-[#EFEDE6] dark:divide-gray-800">
            {parts.map((p, i) => (
              <li key={p.key} className="px-3.5 py-1.5 flex items-center gap-3 type-ui">
                <span className="text-[#16171C] dark:text-gray-100">{p.name}</span>
                <span className="ml-auto type-meta tabular-nums text-[#6E7078] dark:text-gray-400">{dm(i ? addDays(schedule[p.from], 1) : schedule[p.from])} – {dm(schedule[p.to])}</span>
                <Stepper value={partDays[p.key]} onChange={(v) => setPartDays((d) => ({ ...d, [p.key]: v }))} label={p.name} />
              </li>
            ))}
          </ul>
        </div>
      )}
    </Dialog>
  );
}
