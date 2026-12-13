import { Check, X } from "lucide-react";
import { BORDER_LIGHT, DANGER, TEXT_HEADING } from "../../constants/theme";

/** Phần dựng sẵn cho hình minh hoạ của trang Hướng dẫn (Speaker, Reviewer). */

// Màu "đạt / đã qua" và "không đạt": khác cả icon lẫn màu, không chỉ dựa vào màu
export const DONE_COLOR = "#1E7A4F";
export const DONE_SOLID = "#2E9E6B";
export const BAD_COLOR = "#B42318";

// Khối hình: trình đọc màn hình đọc một câu mô tả thay vì đọc từng nút giả
export function Picture({ label, children }) {
  return <div role="img" aria-label={label} className="w-full max-w-xl flex flex-col gap-3 select-none">{children}</div>;
}

// Một dòng ví dụ đúng / sai
export function Example({ ok = false, note, children }) {
  const Icon = ok ? Check : X;
  return (
    <li className="py-3.5 flex items-start gap-3 border-b last:border-b-0" style={{ borderColor: BORDER_LIGHT }}>
      <span
        role="img"
        aria-label={ok ? "Đúng" : "Sai"}
        className="w-6 h-6 mt-0.5 shrink-0 rounded-full inline-flex items-center justify-center text-white"
        style={{ background: ok ? DONE_SOLID : DANGER }}
      >
        <Icon className="w-3.5 h-3.5" strokeWidth={3} />
      </span>
      <div className="min-w-0">
        <div className="text-title font-label" style={{ color: TEXT_HEADING }}>{children}</div>
        <p className="mt-0.5 text-ui" style={{ color: ok ? DONE_COLOR : BAD_COLOR }}>{note}</p>
      </div>
    </li>
  );
}

export const Examples = ({ children }) => <ul className="w-full max-w-xl">{children}</ul>;
