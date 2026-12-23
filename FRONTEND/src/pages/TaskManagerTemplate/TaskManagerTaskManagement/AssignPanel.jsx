// Giao phần câu còn thiếu cho người khác: dùng ở Dự phòng (ghi âm) và Kiểm duyệt (đóng góp bổ sung)
import { useState } from "react";
import { Plus, Send, Undo2, X } from "lucide-react";
import { ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { DONE } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { Head } from "./shared";
import { Count } from "./StageTimeline";
import { canWithdraw, deadlineDays, dm, evenSplit, fmt, lastDayOf, weekday } from "./stageModel";
import { PANEL, PRIMARY_BTN, SELECT } from "./styles";

const rateOf = (p) => (p.passRate == null ? "chưa có tỉ lệ đạt" : `đạt ${Math.round(p.passRate)}%`);
const GRID = "grid grid-cols-[20px_minmax(150px,1fr)_minmax(300px,1.6fr)_120px] items-start gap-3";

// Mỗi người một dòng (chọn người + số câu), thêm/bớt thì chia đều lại
function SplitEditor({ total, splits, others, disabled, onChange }) {
  const ids = splits.map((p) => p.toId);
  const free = others.filter((p) => !ids.includes(p.userId));
  const sum = splits.reduce((n, p) => n + (p.count || 0), 0);
  const setAt = (i, patch) => onChange(splits.map((p, j) => (j === i ? { ...p, ...patch } : p)));
  if (!others.length) return <p className="py-1.5 type-meta text-[#B42318]">Không có speaker nào khác để giao.</p>;
  return (
    <div className="min-w-0 space-y-1.5">
      {splits.map((p, i) => (
        <div key={p.toId} className="grid grid-cols-[minmax(0,1fr)_72px_24px] items-center gap-1.5">
          <select value={p.toId} disabled={disabled} onChange={(e) => setAt(i, { toId: Number(e.target.value) })} aria-label={`Người nhận thứ ${i + 1}`} className={SELECT}>
            {others.filter((o) => o.userId === p.toId || !ids.includes(o.userId)).map((o) => <option key={o.userId} value={o.userId}>{o.fullName} · {rateOf(o)}</option>)}
          </select>
          <input inputMode="numeric" disabled={disabled} value={p.count || ""} onChange={(e) => setAt(i, { count: Math.min(total, Number(e.target.value.replace(/\D/g, "")) || 0) })} aria-label={`Số câu giao cho người thứ ${i + 1}`} className={`${SELECT} text-right tabular-nums cursor-text`} />
          {splits.length > 1 ? (
            <button type="button" disabled={disabled} onClick={() => onChange(evenSplit(ids.filter((_, j) => j !== i), total))} aria-label="Bỏ người này" title="Bỏ người này, chia đều lại" className="w-6 h-6 rounded inline-flex items-center justify-center text-[#6E7078] hover:text-[#B42318] cursor-pointer"><X className="w-3.5 h-3.5" /></button>
          ) : <span />}
        </div>
      ))}
      <div className="flex items-center gap-3 type-caption">
        {free.length > 0 && total > splits.length && (
          <button type="button" disabled={disabled} onClick={() => onChange(evenSplit([...ids, free[0].userId], total))} className="inline-flex items-center gap-1 font-label text-[#15803D] dark:text-[#86EFAC] hover:underline cursor-pointer disabled:opacity-50"><Plus className="w-3.5 h-3.5" /> Thêm người</button>
        )}
        {(splits.length > 1 || sum !== total) && (
          <span className={`ml-auto tabular-nums ${sum === total ? "text-[#6E7078] dark:text-gray-400" : "text-[#B42318] font-label"}`}>
            {sum === total ? `Chia ${splits.length} người, đủ ${fmt(total)} câu` : `Đã chia ${fmt(sum)} / ${fmt(total)} câu`}
          </span>
        )}
      </div>
    </div>
  );
}

// groups: [{ key, name, sub, count, fromUserId?, ids? }]; onAssign nhận [{ ...group, splits, day }]
export function AssignPanel({ task, title, hint, groups, pool, busy, onAssign }) {
  const [edits, setEdits] = useState({}); // key -> { off, splits, day }: chỉ giữ chỗ manager đã đổi
  const edit = (key, patch) => setEdits((e) => ({ ...e, [key]: { ...e[key], ...patch } }));
  const dates = deadlineDays(task);
  const defaultDay = dates[Math.max(0, dates.length - 3)]; // chừa 2 ngày cuối để duyệt
  const rows = groups.map((g, i) => {
    const others = pool.filter((p) => p.userId !== g.fromUserId);
    const saved = edits[g.key]?.splits;
    // Số câu có thể đổi sau khi tải lại, khi đó lựa chọn cũ không còn đúng
    const usable = saved && edits[g.key].count === g.count ? saved : null;
    const best = others.slice(0, 3);
    return {
      ...g, others,
      on: !edits[g.key]?.off,
      splits: usable ?? (best.length ? [{ toId: best[i % best.length].userId, count: g.count }] : []),
      day: dates.includes(edits[g.key]?.day) ? edits[g.key].day : defaultDay,
    };
  });
  const picked = rows.filter((r) => r.on);
  const total = picked.reduce((n, r) => n + r.count, 0);
  const bad = picked.some((r) => !r.splits.length || r.splits.some((p) => !p.count) || r.splits.reduce((n, p) => n + p.count, 0) !== r.count);

  return (
    <div className={PANEL}>
      <Head title={title}><span className="type-meta text-[#6E7078] dark:text-gray-400">{hint}</span></Head>
      <div className={`${GRID} px-4 py-1.5 border-y border-[#EFEDE6] dark:border-gray-800 bg-[#F7F5EF]/60 dark:bg-[#25272E]/60 type-caption text-[#6E7078] dark:text-gray-400`}>
        <input type="checkbox" aria-label="Chọn tất cả" checked={picked.length === rows.length} onChange={(e) => rows.forEach((r) => edit(r.key, { off: !e.target.checked }))} className="w-4 h-4 accent-[#15803D] cursor-pointer" />
        <span>Phần còn thiếu</span><span>Giao cho ai</span><span>Hạn xong</span>
      </div>
      <ul className="divide-y divide-[#EFEDE6] dark:divide-gray-800">
        {rows.map((r) => (
          <li key={r.key} className={`px-4 py-2 ${GRID} ${r.on ? "" : "opacity-55"}`}>
            <input type="checkbox" aria-label={`Chọn ${r.name}`} checked={r.on} onChange={(e) => edit(r.key, { off: !e.target.checked })} className="mt-2.5 w-4 h-4 accent-[#15803D] cursor-pointer" />
            <span className="min-w-0">
              <span className="block truncate type-ui text-[#16171C] dark:text-gray-100">{r.name}</span>
              <span className="block truncate type-caption text-[#6E7078] dark:text-gray-400">{r.sub}</span>
            </span>
            <SplitEditor total={r.count} splits={r.splits} others={r.others} disabled={!r.on} onChange={(splits) => edit(r.key, { splits, count: r.count })} />
            <select value={r.day || ""} disabled={!r.on || !dates.length} onChange={(e) => edit(r.key, { day: e.target.value })} aria-label={`Hạn của ${r.name}`} className={`${SELECT} tabular-nums`}>
              {!dates.length && <option value="">Hết hạn</option>}
              {dates.map((d) => <option key={d} value={d}>{weekday(d)}, {dm(d)}</option>)}
            </select>
          </li>
        ))}
      </ul>
      <div className="px-4 py-3 border-t border-[#EFEDE6] dark:border-gray-800 flex flex-wrap items-center gap-3">
        <p className={`mr-auto type-meta ${dates.length ? "text-[#6E7078] dark:text-gray-400" : "text-[#B42318]"}`}>
          {dates.length ? "Reviewer của nhiệm vụ duyệt tiếp phần này." : "Giai đoạn đã hết hạn nên không giao thêm được."}
        </p>
        <button type="button" disabled={busy || !total || bad || !dates.length} onClick={() => onAssign(picked)} className={PRIMARY_BTN}>
          <Send className="w-4 h-4" /> {total ? `Giao ${fmt(total)} câu` : "Chọn phần để giao"}
        </button>
      </div>
    </div>
  );
}

// Các phần đã giao; chưa ai nộp gì thì rút lại được
export function AssignedChildren({ title = "Đã giao", rows, live, busy, onWithdraw, doneLabel }) {
  if (!rows.length) return null;
  const sum = (key) => rows.reduce((n, r) => n + r[key], 0);
  return (
    <div className={PANEL}>
      <Head title={title}><Count value={sum("recorded")} label={`/ ${fmt(sum("total"))} câu ${doneLabel}`} /><Count value={sum("passed")} label="câu đạt" color="#1E7A4F" /></Head>
      <ul className="border-t border-[#EFEDE6] dark:border-gray-800 divide-y divide-[#EFEDE6] dark:divide-gray-800">
        {rows.map((r) => (
          <li key={r.child.taskId} className="px-4 py-2 grid grid-cols-[minmax(170px,1.4fr)_minmax(80px,1fr)_70px_120px_80px] items-center gap-3 type-meta">
            <span className="truncate text-[#16171C] dark:text-gray-100" title={r.child.assignees.map((a) => `${a.fullName}: ${a.targetQty} câu`).join("\n")}>{r.child.assignees.map((a) => a.fullName).join(", ")}</span>
            <ProgressBar done={r.recorded} target={r.total} color={DONE} />
            <span className="tabular-nums text-right text-[#4A4C53] dark:text-gray-300">{fmt(r.recorded)} / {fmt(r.total)}</span>
            <span className={`tabular-nums whitespace-nowrap ${r.state === "late" ? "text-[#B42318] dark:text-[#F59B9B]" : "text-[#6E7078] dark:text-gray-400"}`}>{r.state === "late" ? "quá hạn" : "hạn"} {dm(lastDayOf(r.child.deadline))}</span>
            <span className="text-right">
              {live && canWithdraw(r) && (
                <button type="button" disabled={busy} onClick={() => onWithdraw(r.child.taskId)} className="text-[#6E7078] dark:text-gray-400 hover:text-[#15803D] inline-flex items-center gap-1 cursor-pointer disabled:opacity-50"><Undo2 className="w-3.5 h-3.5" /> Rút lại</button>
              )}
            </span>
          </li>
        ))}
      </ul>
    </div>
  );
}
