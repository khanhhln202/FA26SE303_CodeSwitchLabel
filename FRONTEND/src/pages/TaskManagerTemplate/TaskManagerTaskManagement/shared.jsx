// Mảnh giao diện dùng chung cho các giai đoạn
import { ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { REVIEW } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { Count } from "./StageTimeline";
import { BAR, dm, fmt, rangeOf, timeLeft, weekday } from "./stageModel";
import { PANEL, TONE } from "./styles";

export const Head = ({ title, children }) => (
  <div className="px-4 py-3 flex flex-wrap items-center gap-x-4 gap-y-1">
    <p className="type-ui font-label text-[#16171C] dark:text-gray-100 mr-auto">{title}</p>
    {children}
  </div>
);
export const Note = ({ children }) => <p className="px-4 py-3 type-meta text-[#6E7078] dark:text-gray-400">{children}</p>;

const CHIP_TONE = {
  plain: "!px-0 !font-normal text-[#6E7078] dark:text-gray-400",
  good: "bg-[#E3F4EA] text-[#1E7A4F] dark:bg-[#173326] dark:text-[#7FD3A6]",
  warn: "bg-[#FEF6E7] text-[#8B5E0F] dark:bg-[#332710] dark:text-[#F4C46A]",
  bad: "bg-[#FDECEC] text-[#B42318] dark:bg-[#3A1A1A] dark:text-[#F59B9B]",
  info: "bg-[#0052CC]/[0.08] text-[#0B4FB3] dark:text-[#9DBDF2]",
};
export const Chip = ({ tone = "plain", children }) => (
  <span className={`inline-flex items-center px-2 py-0.5 rounded-full type-caption font-label whitespace-nowrap ${CHIP_TONE[tone]}`}>{children}</span>
);

// Mốc thời gian đặt ngay cạnh tiêu đề: ngày + còn bao lâu. Manager chuyển sớm được nên theo giai đoạn thật, không theo ngày
export function PhaseTag({ task, stage }) {
  const { from, to } = rangeOf(task, stage);
  const left = stage === task.stage && !task.cancelled ? timeLeft(to) : null;
  return (
    <span className="ml-2 type-meta font-normal tabular-nums text-[#6E7078] dark:text-gray-400 whitespace-nowrap">
      {weekday(from)} {dm(from)} – {weekday(to)} {dm(to)}
      {left ? <span className={`font-label ${TONE[left.tone]}`}> · {left.text}</span> : stage < task.stage && " · đã xong"}
    </span>
  );
}

// Khung duyệt: xong bao nhiêu -> kết quả (thanh màu + chú thích) -> ai đang duyệt
export function ReviewCard({ title, hint, value, total, unit, parts, wide, children }) {
  const shown = parts.filter((p) => p.value > 0);
  return (
    <div className={`${PANEL} min-w-0 px-4 py-3.5 type-meta ${wide ? "grid gap-x-8 gap-y-3 lg:grid-cols-2" : ""}`}>
      <div>
        <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
          <p className="type-ui font-label text-[#16171C] dark:text-gray-100" title={hint}>{title}</p>
          <Count value={value} label={`/ ${fmt(total)} ${unit}`} />
        </div>
        <div className="mt-3 h-2 flex gap-0.5 rounded-full overflow-hidden bg-[#EFEDE6] dark:bg-gray-800" role="img" aria-label={shown.map((p) => `${p.label} ${fmt(p.value)}`).join(", ") || "Chưa có câu nào"}>
          {shown.filter((p) => p.color !== BAR.wait).map((p) => <span key={p.label} style={{ width: `${(p.value / Math.max(1, total)) * 100}%`, background: p.color }} />)}
        </div>
        <ul className="mt-2.5 flex flex-wrap gap-x-4 gap-y-1 text-[#6E7078] dark:text-gray-400">
          {shown.map((p) => (
            <li key={p.label} className="inline-flex items-center gap-1.5 whitespace-nowrap">
              <span className="w-2 h-2 rounded-full" style={{ background: p.color }} /> {p.label}
              <span className="tabular-nums font-label text-[#16171C] dark:text-gray-100">{fmt(p.value)}</span>
            </li>
          ))}
        </ul>
      </div>
      <div className={wide ? "lg:border-l border-[#EFEDE6] dark:border-gray-800 lg:pl-8" : "mt-3 pt-2 border-t border-[#EFEDE6] dark:border-gray-800"}>{children}</div>
    </div>
  );
}

// Một dòng cho mỗi reviewer: tên (hoặc ô chọn), thanh tiến độ, số đã duyệt / được giao
export const PersonRow = ({ name, done, total, children }) => (
  <li className="min-h-8 grid grid-cols-[minmax(110px,150px)_minmax(48px,1fr)_auto] items-center gap-3">
    {typeof name === "string" ? <span className="truncate text-[#16171C] dark:text-gray-100" title={name}>{name}</span> : name}
    <ProgressBar done={done} target={total} color={REVIEW} />
    <span className="min-w-[68px] inline-flex items-center justify-end gap-1 tabular-nums text-[#6E7078] dark:text-gray-400">{fmt(done)} / {fmt(total)}{children}</span>
  </li>
);
export function ReviewerList({ people, unit, action }) {
  if (!people.length) return <p className="py-1.5 text-[#6E7078] dark:text-gray-400">Chưa có reviewer nào.</p>;
  return (
    <>
      <div className="pt-1 flex items-center justify-between gap-3 text-[#6E7078] dark:text-gray-400">Reviewer, tính theo {unit}{action}</div>
      <ul>{people.map((p) => <PersonRow key={p.userId} name={p.fullName} done={p.done} total={p.targetQty} />)}</ul>
    </>
  );
}
