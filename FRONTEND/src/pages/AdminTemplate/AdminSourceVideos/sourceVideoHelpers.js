import { CheckCircle2, Clock, Loader2, XCircle } from "lucide-react";
import {
  ADMIN_ACCENT,
  CHIP_DANGER_BG,
  CHIP_DANGER_BORDER,
  CHIP_DANGER_TEXT,
  CHIP_SUCCESS_BG,
  CHIP_SUCCESS_BORDER,
  CHIP_SUCCESS_TEXT,
  CHIP_WARNING_BG,
  CHIP_WARNING_BORDER,
  CHIP_WARNING_TEXT,
} from "../../../constants/theme";

// Hàm dùng chung cho trang danh sách video hội thoại và trang chi tiết video
// Thứ tự trạng thái theo luồng xử lý của backend (SourceVideoStatus)
export const STATUSES = [
  { key: "Queued", aliases: ["queued", "pending", "0"], label: "Chờ xử lý", icon: Clock, bg: CHIP_WARNING_BG, border: CHIP_WARNING_BORDER, color: CHIP_WARNING_TEXT },
  { key: "Processing", aliases: ["processing", "downloading", "transcribing", "1"], label: "Đang xử lý", icon: Loader2, spin: true, bg: `${ADMIN_ACCENT}14`, border: `${ADMIN_ACCENT}40`, color: ADMIN_ACCENT },
  { key: "ReadyForTranscriptReview", aliases: ["readyfortranscriptreview", "readyforlabelreview", "readyforreview", "pendingreview", "2"], label: "Chờ duyệt", icon: Clock, bg: CHIP_WARNING_BG, border: CHIP_WARNING_BORDER, color: CHIP_WARNING_TEXT },
  { key: "InReview", aliases: ["inreview", "intranscriptreview", "inlabelreview", "reviewing", "3"], label: "Đang duyệt", icon: Clock, bg: `${ADMIN_ACCENT}14`, border: `${ADMIN_ACCENT}40`, color: ADMIN_ACCENT },
  { key: "Approved", aliases: ["approved", "completed", "4"], label: "Đã duyệt", icon: CheckCircle2, bg: CHIP_SUCCESS_BG, border: CHIP_SUCCESS_BORDER, color: CHIP_SUCCESS_TEXT },
  { key: "Failed", aliases: ["failed", "error", "5"], label: "Thất bại", icon: XCircle, bg: CHIP_DANGER_BG, border: CHIP_DANGER_BORDER, color: CHIP_DANGER_TEXT },
];

// Backend trả tên enum ("Failed"); phòng trường hợp trả số thì đổi theo thứ tự enum
export const statusInfo = (status) => {
  if (typeof status === "number") return STATUSES[status] || STATUSES[0];
  const raw = String(status ?? "").trim().toLowerCase();
  if (["transcriptinreview", "labelinreview", "combinedinreview"].includes(raw)) return STATUSES[3];
  return STATUSES.find((s) => s.key.toLowerCase() === raw || s.aliases?.includes(raw)) || STATUSES[0];
};

export const formatDuration = (sec) => {
  if (sec == null) return "–";
  const total = Math.round(Number(sec));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const pad = (n) => String(n).padStart(2, "0");
  return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`;
};

export const formatTimestamp = (sec) => {
  if (sec == null || !Number.isFinite(Number(sec)) || Number(sec) < 0) return "–";
  const totalMs = Math.round(Number(sec) * 1000);
  const hours = Math.floor(totalMs / 3_600_000);
  const minutes = Math.floor((totalMs % 3_600_000) / 60_000);
  const seconds = Math.floor((totalMs % 60_000) / 1000);
  const milliseconds = totalMs % 1000;
  const pad = (n) => String(n).padStart(2, "0");
  return (
    (hours > 0 ? pad(hours) + ":" : "") +
    pad(minutes) + ":" +
    pad(seconds) + "." +
    String(milliseconds).padStart(3, "0")
  );
};

export const formatDateTime = (iso) => {
  if (!iso) return "–";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "–";
  return d.toLocaleString("vi-VN", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });
};

export const problemMessage = (err, fallback) => {
  const data = err?.response?.data;
  return data?.errors?.YoutubeUrl?.[0] || data?.detail || data?.title || data?.message || fallback;
};

export const downloadResponse = (res, fallbackName) => {
  const blob = new Blob([res.data], { type: "application/zip" });
  const disposition = res.headers?.["content-disposition"] || "";
  const match = disposition.match(/filename\*?=(?:UTF-8'')?["']?([^;"']+)/i);
  const fileName = match ? decodeURIComponent(match[1]) : fallbackName;
  const href = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = href;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(href);
};

export const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";

