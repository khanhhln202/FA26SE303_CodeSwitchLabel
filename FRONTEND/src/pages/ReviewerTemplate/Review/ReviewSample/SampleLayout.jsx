import { useEffect } from "react";
import { AlertTriangle, CheckCircle2, ChevronDown, ClipboardCheck, FolderKanban, X } from "lucide-react";
import Pagination from "../../../../components/Pagination/Pagination";
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT } from "../../../../constants/theme";
import { InlineLabel } from "./SentenceParts";

// Khung chung của 2 trang mẫu: thanh chọn nhiệm vụ, cột trái (tiến độ + danh sách), khung chi tiết, hộp thoại. Cùng kiểu với trang thật.
const PAGE_SIZE = 10;
const BTN = "h-7 px-2.5 rounded-lg type-label inline-flex items-center gap-1 border whitespace-nowrap transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed";
const BTN_TONE = {
  primary: "bg-[#2F855A] border-[#2F855A] text-white hover:bg-[#276749]",
  danger: "bg-white border-[#E5E2D8] text-[#C63B3B] hover:bg-[#FDEAEA] hover:border-[#F3C9C9]",
  plain: "bg-white border-[#E5E2D8] text-[#4A4C53] hover:bg-[#F7F5EF]",
};
export const ActionButton = ({ tone, Icon, children, ...rest }) => (
  <button type="button" className={`${BTN} ${BTN_TONE[tone]}`} {...rest}><Icon className="w-3.5 h-3.5" /> {children}</button>
);

// tasks: [{ taskId, description, done, targetQty }]; items = câu còn phải duyệt; meta(item) = { name, tag } của mỗi dòng
export default function SampleLayout({ tasks, task, onTask, items, current, onSelect, page, onPage, meta, empty, children }) {
  const totalPages = Math.max(1, Math.ceil(items.length / PAGE_SIZE));
  const at = Math.min(page, totalPages);
  const rows = items.slice((at - 1) * PAGE_SIZE, at * PAGE_SIZE);
  return (
    <div className="h-full min-h-0 flex flex-col gap-2.5 text-left font-sans">
      <div className="shrink-0 bg-white rounded-2xl border border-[#E5E2D8] px-3.5 py-2.5 flex flex-wrap items-center gap-2">
        <div className="w-6 h-6 rounded-lg flex items-center justify-center shrink-0" style={{ background: `${ACCENT}1A` }}>
          <ClipboardCheck className="w-3.5 h-3.5" style={{ color: ACCENT }} />
        </div>
        <FolderKanban className="w-3.5 h-3.5 text-[#9A9CA3] shrink-0" />
        <div className="relative w-[320px] max-w-[60vw]">
          <select value={task.taskId} onChange={(e) => onTask(Number(e.target.value))} aria-label="Chọn nhiệm vụ" title={task.description} className="w-full appearance-none truncate type-label border border-[#E5E2D8] rounded-lg pl-2 pr-7 py-1 bg-white text-[#16171C] outline-none focus:border-[#16A34A] cursor-pointer">
            {tasks.map((t) => <option key={t.taskId} value={t.taskId}>{t.description}</option>)}
          </select>
          <ChevronDown className="w-3.5 h-3.5 absolute right-2 top-1/2 -translate-y-1/2 pointer-events-none text-[#6E7078]" />
        </div>
        <span className="ml-auto px-2 py-0.5 rounded-full type-caption font-label bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
      </div>

      <div className="flex-1 min-h-0 grid grid-cols-1 lg:grid-cols-[minmax(280px,0.34fr)_minmax(0,0.66fr)] gap-2.5">
        <aside className="min-h-[300px] bg-white rounded-2xl border border-[#E5E2D8] flex flex-col overflow-hidden">
          <div className="shrink-0 px-3.5 py-3 border-b border-[#F0EEE6]">
            <div className="flex items-baseline justify-between">
              <p className="type-label text-[#6E7078]">Tiến độ</p>
              <p className="type-meta text-[#6E7078] tabular-nums"><span className="font-emphasis text-[#16171C]">{task.done}</span>/{task.targetQty} đã xử lý</p>
            </div>
            <div className="mt-2 h-1.5 bg-[#F0EEE6] rounded-full overflow-hidden">
              <div className="h-full rounded-full transition-all duration-300" style={{ width: `${(task.done / task.targetQty) * 100}%`, background: ACCENT }} />
            </div>
          </div>
          <ul className="flex-1 min-h-0 grid grid-cols-[minmax(0,1fr)] gap-0.5 p-1.5 overflow-y-auto" style={{ gridTemplateRows: `repeat(${PAGE_SIZE}, minmax(56px, 1fr))` }} aria-label="Danh sách chờ duyệt">
            {rows.map((it) => {
              const { name, tag } = meta(it);
              const active = current?.scriptId === it.scriptId;
              return (
                <li key={it.scriptId} className="min-h-0 min-w-0">
                  <button type="button" aria-current={active || undefined} onClick={() => onSelect(it.scriptId)} className={`w-full h-full text-left px-2.5 rounded-lg border transition-colors cursor-pointer outline-none focus-visible:ring-2 focus-visible:ring-[#16A34A]/30 flex flex-col justify-center overflow-hidden ${active ? "bg-[#EDF7F0] border-[#BFE3CB]" : "border-transparent hover:bg-[#F7F5EF]"}`}>
                    <span className="flex items-center gap-2">
                      <span className="text-meta font-label leading-4 text-[#16171C] truncate flex-1">{name}</span>
                      <span className="type-caption leading-4 text-[#6E7078] tabular-nums shrink-0">{tag}</span>
                    </span>
                    {[["cs", it.csPlain], ["vi", it.viPlain]].map(([variant, text]) => (
                      <span key={variant} className="flex items-center gap-2 min-w-0">
                        <InlineLabel variant={variant} />
                        <span className="min-w-0 text-meta leading-4 truncate text-[#6E7078]">{text}</span>
                      </span>
                    ))}
                  </button>
                </li>
              );
            })}
          </ul>
          <div className="shrink-0 border-t border-[#F0EEE6] px-2 flex justify-center">
            <Pagination currentPage={at} totalPages={totalPages} onPageChange={onPage} accent={ACCENT} variant="soft" showPageSize={false} compact />
          </div>
        </aside>
        <section className="min-h-[420px] bg-white rounded-2xl border border-[#E5E2D8] flex flex-col overflow-hidden" aria-label="Chi tiết câu đang duyệt">
          {current ? children : (
            <div className="flex-1 flex flex-col items-center justify-center gap-2 text-center p-6">
              <CheckCircle2 className="w-9 h-9 text-[#3FA66B]" />
              <p className="type-card-title text-[#16171C]">{empty}</p>
              <p className="type-meta text-[#6E7078]">Chọn nhiệm vụ khác ở phía trên để duyệt tiếp.</p>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}

export function DetailHead({ title, sub, children }) {
  return (
    <div className="shrink-0 px-5 py-3 border-b border-[#F0EEE6] flex flex-wrap items-center justify-between gap-3">
      <div className="min-w-0">
        <p className="type-card-title text-[#16171C]">{title}</p>
        <p className="type-meta text-[#6E7078]">{sub}</p>
      </div>
      <div className="shrink-0 flex items-center gap-1.5">{children}</div>
    </div>
  );
}

export const Notice = ({ children }) => <div className="rounded-xl border border-[#F5DFC0] bg-[#FFF8EE] px-3 py-2 type-meta text-[#8B5E0F]">{children}</div>;

export function ConfirmDialog({ title, confirmLabel, disabled, onClose, onConfirm, children }) {
  useEffect(() => {
    const esc = (e) => e.key === "Escape" && onClose();
    document.addEventListener("keydown", esc);
    return () => document.removeEventListener("keydown", esc);
  }, [onClose]);
  return (
    <div role="dialog" aria-modal="true" aria-label={title} className="fixed inset-0 z-50 flex items-center justify-center p-4 lg:pl-64 bg-[#16171C]/55">
      <form onSubmit={(e) => { e.preventDefault(); if (!disabled) onConfirm(); }} className="bg-white rounded-[24px] w-full max-w-md max-h-[90vh] flex flex-col overflow-hidden shadow-[0_20px_50px_rgba(16,17,20,0.25)]">
        <div className="h-1.5 shrink-0 bg-[#C63B3B]" />
        <div className="p-6 overflow-y-auto space-y-4">
          <div className="flex items-center gap-2.5">
            <span className="w-9 h-9 rounded-full flex items-center justify-center bg-[#FDEAEA] shrink-0"><AlertTriangle className="w-[18px] h-[18px] text-[#C63B3B]" /></span>
            <p className="type-section text-[#16171C] flex-1">{title}</p>
            <button type="button" onClick={onClose} aria-label="Đóng" className="w-8 h-8 rounded-full flex items-center justify-center hover:bg-[#F0EEE6] cursor-pointer"><X className="w-[18px] h-[18px] text-[#6E7078]" /></button>
          </div>
          {children}
          <div className="flex gap-2.5">
            <button type="button" onClick={onClose} className="flex-1 py-2.5 border border-[#E5E2D8] text-[#55565B] rounded-xl type-button hover:bg-[#F7F5EF] cursor-pointer">Hủy bỏ</button>
            <button type="submit" disabled={disabled} className="flex-1 py-2.5 bg-[#C63B3B] text-white rounded-xl type-button hover:opacity-90 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed">{confirmLabel}</button>
          </div>
        </div>
      </form>
    </div>
  );
}

export function CommentField({ required, value, onChange, placeholder }) {
  return (
    <label className="block">
      <span className="block text-meta font-label text-[#16171C] mb-1.5">Mô tả chi tiết <span className="font-regular text-[#6E7078]">· {required ? "bắt buộc" : "tuỳ chọn"}</span></span>
      <textarea rows={3} value={value} onChange={(e) => onChange(e.target.value)} placeholder={placeholder} className="w-full text-meta border border-[#E5E2D8] rounded-xl p-3 outline-none resize-none focus:border-[#C63B3B] focus:ring-4 focus:ring-[#C63B3B]/10" />
    </label>
  );
}
