import { Check, Flag, SkipForward } from "lucide-react";
import { CHIP_DANGER_BG, DANGER, SURFACE_MUTED, TEXT_BODY } from "../../../constants/theme";

// Mỗi trạng thái khác nhau cả màu lẫn icon, không chỉ dựa vào màu
export const STATUS = {
  pending: { label: "Chưa ghi", Icon: null, color: TEXT_BODY, bg: SURFACE_MUTED, solid: "#B7B4A9" },
  recorded: { label: "Đã ghi", Icon: Check, color: "#1E7A4F", bg: "#E3F4EA", solid: "#2E9E6B" },
  reported: { label: "Báo lỗi", Icon: Flag, color: "#B42318", bg: CHIP_DANGER_BG, solid: DANGER },
  // Đã bỏ qua: vẫn ghi được bất cứ lúc nào, tính chung nhóm "Chưa ghi"
  skipped: { label: "Đã bỏ qua", Icon: SkipForward, color: TEXT_BODY, bg: SURFACE_MUTED, solid: "#B7B4A9" },
};

export const stripTags = (text) => text.replace(/\[(vi|en)\]/g, "");

// Câu còn phải ghi: chưa ghi hoặc đã bỏ qua
export const isPending = (s) => s.status === "pending" || s.status === "skipped";

// Câu thuộc tab lọc nào: tab "Chưa ghi" gồm cả câu đã bỏ qua
export const matchesFilter = (s, filter) => filter === "all" || (filter === "pending" ? isPending(s) : s.status === filter);

// Câu chưa ghi gần nhất phía sau, hết thì vòng lại từ đầu; -1 = không còn câu nào
export const nextPendingIndex = (scripts, from) => {
  const after = scripts.findIndex((s, i) => i > from && isPending(s));
  return after !== -1 ? after : scripts.findIndex(isPending);
};
