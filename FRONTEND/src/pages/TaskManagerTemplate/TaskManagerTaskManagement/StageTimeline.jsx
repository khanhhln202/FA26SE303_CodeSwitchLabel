import { Check } from "lucide-react";
import { TASK_MANAGER_ACCENT as ACCENT } from "../../../constants/theme";
import { dm, fmt, rangeOf, stageNameOf, stagesOf, timeLeft, todayISO } from "./stageModel";
import { TONE } from "./styles";

// 4 vạch nhỏ ở hàng danh sách: liếc là biết nhiệm vụ đang ở đâu và còn bao lâu
export function StageMini({ task }) {
  const left = task.closed || task.cancelled || !task.schedule ? null : timeLeft(rangeOf(task, task.stage).to);
  const stages = stagesOf(task);
  return (
    <div className="min-w-0">
      <p className="type-meta whitespace-nowrap truncate text-[#16171C] dark:text-gray-100">
        <span className="font-label">{task.closed ? "Đã chốt" : stageNameOf(task)}</span>
        {left && <span className={TONE[left.tone]}> · {left.text}</span>}
      </p>
      <div className="mt-1.5 grid gap-1" style={{ gridTemplateColumns: `repeat(${stages.length}, minmax(0, 1fr))` }} role="img" aria-label={task.closed ? `Đã xong ${stages.length} giai đoạn` : `Giai đoạn ${task.stage} trên ${stages.length}`}>
        {stages.map(({ key }) => (
          <span
            key={key}
            className="h-1 rounded-full bg-[#E5E2D8] dark:bg-gray-700"
            style={key < task.stage ? { backgroundColor: `${ACCENT}66` } : key === task.stage ? { backgroundColor: ACCENT } : undefined}
          />
        ))}
      </div>
    </div>
  );
}

// Dòng thời gian trong phần mở rộng: bấm vào giai đoạn nào thì xem giai đoạn đó
export default function StageTimeline({ task, selected, onSelect }) {
  return (
    <div role="tablist" aria-label="Các giai đoạn" className="grid gap-2" style={{ gridTemplateColumns: `repeat(${stagesOf(task).length}, minmax(0, 1fr))` }}>
      {stagesOf(task).map(({ key, name, who }) => {
        const range = rangeOf(task, key);
        const state = key < task.stage ? "past" : key === task.stage ? "now" : "next";
        const active = key === selected;
        const left = state === "now" && !task.cancelled ? timeLeft(range.to) : null;
        const skipped = task.closed && range.from > todayISO();
        return (
          <button
            key={key}
            type="button"
            role="tab"
            aria-selected={active}
            onClick={() => onSelect(key)}
            className={`min-w-0 px-3 py-2.5 rounded-xl border text-left cursor-pointer transition-colors outline-none focus-visible:shadow-[0_0_0_4px_rgba(22,163,74,0.18)] ${
              active
                ? "border-[#15803D] bg-white dark:bg-[#1C1D22]"
                : "border-transparent hover:bg-white/80 dark:hover:bg-[#1C1D22]/60"
            }`}
          >
            <span className="flex items-center gap-2 min-w-0">
              <span
                className={`w-5 h-5 shrink-0 rounded-full inline-flex items-center justify-center type-caption font-label ${
                  state === "now"
                    ? "bg-[#15803D] text-white"
                    : state === "past" && !skipped
                      ? "bg-[#15803D]/[0.14] text-[#15803D] dark:text-[#86EFAC]"
                      : "border border-[#C9C6BB] dark:border-gray-600 text-[#6E7078] dark:text-gray-400"
                }`}
              >
                {state === "past" && !skipped ? <Check className="w-3 h-3" /> : key}
              </span>
              <span className={`type-ui truncate ${state === "next" ? "text-[#6E7078] dark:text-gray-400" : "font-label text-[#16171C] dark:text-gray-100"}`}>{name}</span>
              <span className={`ml-auto type-caption whitespace-nowrap ${left ? `font-label ${TONE[left.tone]}` : "text-[#6E7078] dark:text-gray-400"}`}>
                {left ? left.text : skipped ? "không cần" : state === "past" ? "xong" : ""}
              </span>
            </span>
            <span className="mt-1 block pl-7 type-caption text-[#6E7078] dark:text-gray-400 tabular-nums truncate">
              {dm(range.from)} – {dm(range.to)} · {who}
            </span>
          </button>
        );
      })}
    </div>
  );
}

export const Count = ({ value, label, color }) => (
  <span className="type-meta text-[#6E7078] dark:text-gray-400 whitespace-nowrap">
    <b className="font-label tabular-nums text-[#16171C] dark:text-gray-100" style={color ? { color } : undefined}>{fmt(value)}</b> {label}
  </span>
);
