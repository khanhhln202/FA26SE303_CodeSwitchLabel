import { useEffect, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { ArrowRight, Calendar, CalendarCheck, Check, Clapperboard, MessageSquarePlus, Mic, Minus, Plus, X } from "lucide-react";
import { WAREHOUSE_KEYS, warehouseService } from "../../../services/warehouseService";
import {
  CONTRIB_DAYS, RECORD_DAYS, addDays, advanceNote, canExtend, dm, dmy, extendRaw, fmt, isContribution, lastStage, nextLabel, previewSchedule,
  rangeOf, reserveDays, spareOf, stageNameOf, stagesOf, todayISO, withRaw,
} from "./stageModel";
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
          <button type="button" onClick={onClose} className={CANCEL_BTN}>Đóng</button>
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
export function ExtendStageDialog({ task, busy, onClose, onSave }) {
  const [days, setDays] = useState(2);
  const [mode, setMode] = useState("keep");
  const contrib = isContribution(task);
  const spare = contrib ? 0 : reserveDays(task);
  const isLast = task.stage === lastStage(task);
  const canKeep = !contrib && !isLast && days < spare;
  const keepEnd = canKeep && mode === "keep";
  const raw = extendRaw(task, days, keepEnd);
  const next = withRaw(task, raw);
  const open = canExtend(task);
  return (
    <Dialog
      title={`Gia hạn giai đoạn ${stageNameOf(task)}`}
      sub={task.taskName}
      onClose={onClose}
      footer={<button type="button" disabled={busy || !open} onClick={() => onSave(raw, days)} className={PRIMARY_BTN}><CalendarCheck className="w-4 h-4" /> Gia hạn {days} ngày</button>}
    >
      {!open && <p className="type-ui text-[#B42318]">Giai đoạn này đã hết hạn nên không gia hạn được nữa.</p>}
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
          const b = rangeOf(next, s.key);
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

/* ---------- Chuyển giai đoạn ---------- */
export function AdvanceDialog({ task, busy, onClose, onConfirm }) {
  const label = nextLabel(task);
  return (
    <Dialog title={label} sub={task.taskName} width="max-w-[420px]" onClose={onClose} footer={<button type="button" disabled={busy} onClick={onConfirm} className={PRIMARY_BTN}>{label}</button>}>
      <p className="type-ui text-[#16171C] dark:text-gray-100">{advanceNote(task)}</p>
      <p className="type-meta text-[#6E7078] dark:text-gray-400">Đã chuyển thì không quay lại giai đoạn trước được.</p>
    </Dialog>
  );
}

/* ---------- Tạo nhiệm vụ ---------- */
const TYPES = [
  { key: "Recording", label: "Ghi âm", Icon: Mic },
  { key: "Contribution", label: "Câu đóng góp", Icon: MessageSquarePlus },
  { key: "Video", label: "Video hội thoại", Icon: Clapperboard },
];
const CONTRIB_PARTS = { write: "1. Đóng góp", review: "2. Kiểm duyệt" };
const RECORD_PARTS = { record: "1. Ghi âm", review: "2. Kiểm duyệt", redo: "3. Ghi bù: ghi lại", redoReview: "3. Ghi bù: duyệt lại", reserve: "4. Dự phòng" };
const MAX_VIDEOS = 3; // backend nhận tối đa 3 video cho 1 nhiệm vụ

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

export function CreateTaskDialog({ managerId, topics, busy, onClose, onCreate }) {
  const today = todayISO();
  const [type, setType] = useState("Recording");
  const [name, setName] = useState("");
  const [waveId, setWaveId] = useState("");
  const [topic, setTopic] = useState("");
  const [qty, setQty] = useState("100");
  const [videoIds, setVideoIds] = useState([]);
  const [start, setStart] = useState(today);
  const [end, setEnd] = useState(addDays(today, 13));
  const [recordDays, setRecordDays] = useState(RECORD_DAYS);
  const [contribDays, setContribDays] = useState(CONTRIB_DAYS);
  const [touched, setTouched] = useState(false);

  const waves = useQuery({ queryKey: WAREHOUSE_KEYS.waves, queryFn: warehouseService.getAllWaves, staleTime: 0 });
  const videos = useQuery({ queryKey: [...WAREHOUSE_KEYS.videos, "assignable"], queryFn: warehouseService.getAssignableVideos, enabled: type === "Video", staleTime: 0 });
  // Backend chỉ cho lấy câu từ kho đang giao cho chính mình
  const warehouses = (waves.data || []).filter((w) => w.assignedTo === managerId && (w.counts?.available || 0) > 0);

  const isRecording = type === "Recording";
  const isContrib = type === "Contribution";
  const staged = isRecording || isContrib;
  const wave = warehouses.find((w) => String(w.waveId) === waveId);
  const available = wave?.counts.available || 0;
  const target = Number(qty);
  const parts = isContrib ? CONTRIB_PARTS : RECORD_PARTS;
  const days = isContrib ? contribDays : recordDays;
  const setDays = isContrib ? setContribDays : setRecordDays;
  const ranges = previewSchedule(start, days);
  const totalDays = Object.values(days).reduce((a, b) => a + b, 0);
  const lastDay = addDays(start, totalDays - 1);
  const qtyOk = Number.isInteger(target) && target > 0;
  const spare = spareOf(target, available);
  const errors = {
    name: name.trim() ? "" : "Nhập tên nhiệm vụ.",
    source: isRecording ? (wave ? "" : "Chọn kho.") : isContrib ? (topic ? "" : "Chọn chủ đề.") : videoIds.length ? "" : "Chọn ít nhất 1 video.",
    qty: !staged ? "" : !qtyOk ? "Nhập số câu." : isRecording && wave && target > available ? `Kho chỉ còn ${fmt(available)} câu.` : "",
    end: !staged && end <= start ? "Ngày kết thúc phải sau ngày bắt đầu." : "",
  };
  const show = (k) => (touched ? errors[k] : "");
  const submit = () => {
    setTouched(true);
    if (busy || Object.values(errors).some(Boolean)) return;
    onCreate({ type, name: name.trim(), wave, topic, target, spare, videoIds, start, end, days, ranges, lastDay });
  };

  return (
    <Dialog title="Tạo nhiệm vụ mới" width="max-w-2xl" onClose={onClose} footer={<button type="button" disabled={busy} onClick={submit} className={PRIMARY_BTN}><Check className="w-4 h-4" /> {busy ? "Đang tạo..." : "Tạo và chia việc"}</button>}>
      <div role="radiogroup" aria-label="Loại nhiệm vụ" className="grid grid-cols-3 gap-2">
        {TYPES.map(({ key, label, Icon }) => (
          <button key={key} type="button" role="radio" aria-checked={type === key} onClick={() => { setType(key); setTouched(false); }} className={`h-10 px-3 rounded-xl border type-ui inline-flex items-center justify-center gap-2 cursor-pointer ${type === key ? "border-[#15803D] bg-[#15803D]/[0.05] text-[#15803D] dark:text-[#86EFAC] font-label" : "border-[#E5E2D8] dark:border-gray-700 text-[#4A4C53] dark:text-gray-300"}`}>
            <Icon className="w-4 h-4" /> {label}
          </button>
        ))}
      </div>
      <Label text="Tên nhiệm vụ" error={show("name")}>
        <input value={name} maxLength={255} onChange={(e) => setName(e.target.value)} placeholder={isContrib ? "Câu đóng góp về công nghệ tháng 1" : isRecording ? "Ghi âm công nghệ tháng 1" : "Duyệt video hội thoại tháng 1"} className={INPUT} />
      </Label>
      {type === "Video" ? (
        <div>
          <p className="type-meta font-label text-[#6E7078] dark:text-gray-400">Chọn video (tối đa {MAX_VIDEOS})</p>
          {videos.isPending && <p className="mt-2 type-meta text-[#6E7078]">Đang tải danh sách video...</p>}
          {videos.isError && <p className="mt-2 type-meta text-[#B42318]">Không tải được danh sách video.</p>}
          {videos.data?.length === 0 && <p className="mt-2 type-meta text-[#6E7078]">Chưa có video nào sẵn sàng để giao.</p>}
          <div className="max-h-52 overflow-y-auto">
            {videos.data?.map((v) => {
              const picked = videoIds.includes(v.sourceVideoId);
              return (
                <label key={v.sourceVideoId} className="mt-2 flex items-center gap-2.5 type-ui text-[#16171C] dark:text-gray-100 cursor-pointer">
                  <input type="checkbox" checked={picked} disabled={!picked && videoIds.length >= MAX_VIDEOS} onChange={() => setVideoIds((ids) => (picked ? ids.filter((x) => x !== v.sourceVideoId) : [...ids, v.sourceVideoId]))} className="w-4 h-4 shrink-0 accent-[#15803D]" />
                  <span className="truncate">{v.title || "(chưa có tiêu đề)"}</span>
                </label>
              );
            })}
          </div>
          {show("source") && <p className="mt-1 type-caption text-[#B42318]">{errors.source}</p>}
        </div>
      ) : (
        <div className="grid grid-cols-[minmax(0,1fr)_160px] gap-3">
          {isRecording ? (
            <Label text="Lấy câu từ kho" error={waves.isError ? "Không tải được danh sách kho." : show("source")}>
              <select value={waveId} onChange={(e) => setWaveId(e.target.value)} className={`${INPUT} cursor-pointer`}>
                <option value="">{waves.isPending ? "Đang tải kho..." : warehouses.length ? "Chọn kho" : "Chưa có kho nào giao cho bạn còn câu"}</option>
                {warehouses.map((w) => <option key={w.waveId} value={w.waveId}>{w.waveName} · {fmt(w.counts.available)} câu sẵn sàng</option>)}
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
      {isRecording && wave && qtyOk && target <= available && (
        <p className={`type-meta ${spare ? "text-[#6E7078] dark:text-gray-400" : "text-[#8B5E0F] dark:text-[#F4C46A]"}`}>
          {spare ? `Giữ thêm ${fmt(spare)} câu dự trữ để thay câu bị báo lỗi.` : "Kho không còn câu dự trữ để thay câu bị báo lỗi. Nên chừa khoảng 10% chỉ tiêu."}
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
            {Object.entries(parts).map(([key, label]) => (
              <li key={key} className="px-3.5 py-1.5 flex items-center gap-3 type-ui">
                <span className="text-[#16171C] dark:text-gray-100">{label}</span>
                <span className="ml-auto type-meta tabular-nums text-[#6E7078] dark:text-gray-400">{dm(ranges[key].from)} – {dm(ranges[key].to)}</span>
                <Stepper value={days[key]} onChange={(v) => setDays((d) => ({ ...d, [key]: v }))} label={label} />
              </li>
            ))}
          </ul>
        </div>
      )}
    </Dialog>
  );
}
