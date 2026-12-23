import { useEffect, useState } from "react";
import { Check, Mic, Plus, ShieldCheck, X } from "lucide-react";
import { ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { DONE, REVIEW } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { dm, fmt } from "./stageModel";
import { PRIMARY_BTN } from "./styles";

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
  if (rows.some((p) => !Number(p.targetQty))) return `Nhập số câu cho từng ${who}.`;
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

export function ContributionSplitDialog({ task, speakersPool, reviewersPool, topics = [], busy, onClose, onSave }) {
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
            <p className="mt-0.5 type-caption text-[#9A9CA3] truncate">Câu đóng góp · {topic} · {fmt(total)} câu · {dm(task.startDate)} → {dm(task.deadline)}</p>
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
          <button type="button" disabled={busy} onClick={save} className={`${PRIMARY_BTN} h-10 px-6`}><Check className="w-4 h-4" /> Xong</button>
        </div>
      </div>
    </div>
  );
}
