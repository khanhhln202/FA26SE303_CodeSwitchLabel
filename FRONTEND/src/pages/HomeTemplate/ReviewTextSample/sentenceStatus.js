import { Check, Flag } from "lucide-react";
import { CHIP_DANGER_BG, DANGER, SURFACE_MUTED, TEXT_BODY } from "../../../constants/theme";

// Mỗi trạng thái khác nhau cả màu lẫn icon, không chỉ dựa vào màu
export const STATUS = {
  pending: { label: "Chưa ghi", Icon: null, color: TEXT_BODY, bg: SURFACE_MUTED, solid: "#B7B4A9" },
  recorded: { label: "Đã ghi", Icon: Check, color: "#1E7A4F", bg: "#E3F4EA", solid: "#2E9E6B" },
  reported: { label: "Báo lỗi", Icon: Flag, color: "#B42318", bg: CHIP_DANGER_BG, solid: DANGER },
};

export const stripTags = (text) => text.replace(/\[(vi|en)\]/g, "");

export const isPending = (s) => s.status === "pending";

// Câu chưa ghi gần nhất phía sau, hết thì vòng lại từ đầu; -1 = không còn câu nào
export const nextPendingIndex = (scripts, from) => {
  const after = scripts.findIndex((s, i) => i > from && isPending(s));
  return after !== -1 ? after : scripts.findIndex(isPending);
};
