// Đổi reviewer của nhiệm vụ ghi âm khi đang Kiểm duyệt: cùng kiểu hộp Chia việc ở giai đoạn 1 nhưng chỉ có reviewer.
// BE tự tính số câu của từng người khi danh sách đổi (bỏ qua targetQty gửi lên), nên ở đây không cho nhập số.
import { useState } from "react";
import { Check, Plus, ShieldCheck, X } from "lucide-react";
import { REVIEW } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { Dialog } from "./StageDialogs";
import { fmt } from "./stageModel";
import { PRIMARY_BTN } from "./styles";

export default function ReviewerDialog({ task, pool, minimum, busy, onClose, onSave }) {
  const [ids, setIds] = useState(() => task.reviewers.map((p) => p.userId));
  const current = new Map(task.reviewers.map((p) => [p.userId, p]));
  const active = new Map(pool.map((p) => [p.userId, p]));
  const rows = ids.map((id) => ({ userId: id, fullName: (current.get(id) || active.get(id))?.fullName || `Reviewer #${id}`, saved: current.get(id), blocked: !active.has(id) }));
  const free = pool.filter((p) => !ids.includes(p.userId));
  const added = ids.filter((id) => !current.has(id)).length;
  const removed = task.reviewers.filter((p) => !ids.includes(p.userId)).length;
  const changed = added + removed > 0;
  const blocked = rows.find((r) => r.blocked);
  const error = blocked ? `${blocked.fullName} không còn nhận việc được, hãy bỏ ra.` : ids.length < minimum ? `Cần ít nhất ${minimum} reviewer, đang có ${ids.length}.` : "";
  return (
    <Dialog
      title={`Đổi reviewer · ${task.taskName}`} sub={`Giai đoạn Kiểm duyệt · ${fmt(task.target)} câu`} width="max-w-[560px]" onClose={onClose}
      footer={<button type="button" disabled={busy || !changed || Boolean(error)} onClick={() => onSave(ids)} className={PRIMARY_BTN}><Check className="w-4 h-4" /> Xong</button>}
    >
      <div className="rounded-xl border border-[#E5E2D8] dark:border-gray-700 px-5 py-4 flex flex-col h-[340px]">
        <p className="type-label font-label text-[#16171C] dark:text-gray-100 inline-flex items-center gap-2"><ShieldCheck className="w-4 h-4" style={{ color: REVIEW }} /> Reviewer duyệt</p>
        <p className={`mt-1.5 type-meta tabular-nums ${error ? "text-[#B42318] dark:text-[#F59B9B]" : "text-[#1E7A4F] dark:text-[#7FD3A6]"}`} aria-live="polite">
          {error || `${ids.length} reviewer${changed ? ` (${[added && `thêm ${added}`, removed && `bớt ${removed}`].filter(Boolean).join(", ")})` : ""}`}
        </p>
        <ul aria-label="Reviewer được giao" className="mt-4 -mr-2 pr-2 min-h-0 overflow-y-auto space-y-2">
          {rows.map((r) => (
            <li key={r.userId} className="grid grid-cols-[minmax(0,1fr)_auto_32px] items-center gap-3 min-h-10 type-ui">
              <span className="truncate text-[#16171C] dark:text-gray-200" title={r.fullName}>
                {r.fullName}
                {r.saved?.done > 0 && <span className="ml-1.5 type-meta text-[#6E7078] dark:text-gray-400">đã duyệt {fmt(r.saved.done)}</span>}
              </span>
              <span className="type-meta tabular-nums text-[#6E7078] dark:text-gray-400">{changed ? "tự chia khi lưu" : `${fmt(r.saved.targetQty)} câu`}</span>
              <button type="button" disabled={busy} onClick={() => setIds(ids.filter((id) => id !== r.userId))} title={`Bỏ ${r.fullName}`} aria-label={`Bỏ ${r.fullName}`} className="w-8 h-8 rounded-lg inline-flex items-center justify-center text-[#6E7078] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 hover:text-[#B42318] cursor-pointer disabled:opacity-30">
                <X className="w-4 h-4" />
              </button>
            </li>
          ))}
        </ul>
        {free.length > 0 && (
          <label className="mt-3 shrink-0 relative flex items-center h-10 px-3 rounded-lg border border-dashed border-[#D8D5CB] dark:border-gray-700 type-ui text-[#6E7078] dark:text-gray-400 hover:border-[#15803D] hover:text-[#15803D] focus-within:border-[#15803D] cursor-pointer transition-colors">
            <Plus className="w-4 h-4 mr-2" /> Thêm reviewer
            {/* select trong suốt phủ lên để dùng danh sách chọn gốc của trình duyệt, giống hộp Chia việc */}
            <select value="" disabled={busy} aria-label="Thêm reviewer" onChange={(e) => e.target.value && setIds([...ids, Number(e.target.value)])} className="absolute inset-0 opacity-0 cursor-pointer">
              <option value="">Chọn reviewer</option>
              {free.map((p) => <option key={p.userId} value={p.userId}>{p.fullName}</option>)}
            </select>
          </label>
        )}
      </div>
      <p className="type-meta text-[#6E7078] dark:text-gray-400">Câu đã duyệt được giữ nguyên. Hệ thống tự chia phần còn lại cho danh sách mới.</p>
    </Dialog>
  );
}
