import { ChevronDown } from "lucide-react";
import { BORDER_LIGHT, TEXT_BODY, TEXT_HEADING } from "../../../constants/theme";
import { STATUS } from "./sentenceStatus";

const formatDate = (iso) => (iso ? new Date(iso).toLocaleDateString("vi-VN") : "—");

/**
 * Đầu cột danh sách: đang làm nhiệm vụ nào, tới đâu, hạn khi nào. Bấm vào tên để đổi nhiệm vụ.
 * tasks = [{ taskId, description }]; recorded / total = số cặp câu đã ghi đủ / chỉ tiêu cá nhân.
 */
export default function TaskHeader({ tasks, taskId, title, deadline, recorded, total, onChange }) {

  return (
    <div className="shrink-0 px-2 pt-2 pb-3 border-b" style={{ borderColor: BORDER_LIGHT }}>
      {tasks.length === 0 ? (
        <p className="h-10 px-2 flex items-center type-section" style={{ color: TEXT_BODY }}>
          Chưa có nhiệm vụ
        </p>
      ) : (
      <div className="relative rounded-lg transition-colors hover:bg-[#F7F5EF] focus-within:ring-2 focus-within:ring-[#3563C9]">
        <select
          value={taskId}
          onChange={onChange}
          aria-label="Chọn nhiệm vụ"
          title={title}
          className="w-full h-10 pl-2 pr-9 appearance-none bg-transparent type-section outline-none cursor-pointer truncate"
          style={{ color: TEXT_HEADING }}
        >
          {tasks.map((t) => (
            <option key={t.taskId} value={t.taskId}>
              {t.description}
            </option>
          ))}
        </select>
        <ChevronDown className="w-4 h-4 absolute right-2.5 top-1/2 -translate-y-1/2 pointer-events-none" style={{ color: TEXT_BODY }} />
      </div>
      )}
      <div className="px-2 mt-1.5">
        <div className="h-1.5 rounded-full overflow-hidden" style={{ background: "#E5E2D8" }}>
          <div className="h-full rounded-full transition-all duration-500" style={{ width: `${total ? (recorded / total) * 100 : 0}%`, background: STATUS.recorded.solid }} />
        </div>
        <div className="mt-2 flex items-center justify-between gap-3 text-meta tabular-nums whitespace-nowrap">
          <span className="font-label" style={{ color: TEXT_HEADING }}>Đã ghi {recorded}/{total}</span>
          <span style={{ color: TEXT_BODY }}>Hạn {formatDate(deadline)}</span>
        </div>
      </div>
    </div>
  );
}
