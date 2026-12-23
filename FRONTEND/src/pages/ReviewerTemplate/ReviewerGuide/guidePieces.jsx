/* eslint-disable react-refresh/only-export-components -- hình tĩnh, kèm vài hằng số dùng chung */
import { CheckCircle2, ChevronDown, XCircle } from "lucide-react";
import { AUDIO_PRIMARY, BORDER_LIGHT, TEXT_BODY, TEXT_FAINT, TEXT_HEADING } from "../../../constants/theme";

/** Mảnh hình dùng chung cho hai trang hướng dẫn của Reviewer (duyệt ghi âm, duyệt đóng góp). */

const REJECT = "#C63B3B";
const APPROVE = "#2F855A";
const BTN = "h-7 px-2.5 rounded-lg text-meta font-label inline-flex items-center gap-1";

export const plain = (text) => text.replace(/\[(vi|en)\]/g, "");

// Nhãn VI-EN / VI giống trang duyệt
export function Label({ cs }) {
  return (
    <span
      className="text-tag font-emphasis w-9 h-4 shrink-0 rounded inline-flex items-center justify-center"
      style={cs ? { background: `${AUDIO_PRIMARY}1A`, color: AUDIO_PRIMARY } : { background: "#F0EEE6", color: "#6E7078" }}
    >
      {cs ? "VI-EN" : "VI"}
    </span>
  );
}

// Thanh tiêu đề khung duyệt với hai nút được tô nổi
export function DecisionBar({ title, sub }) {
  return (
    <div className="px-4 py-3 rounded-xl bg-white flex items-center justify-between gap-3" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
      <p className="min-w-0 text-left">
        <span className="text-ui font-label" style={{ color: TEXT_HEADING }}>{title}</span>
        <span className="text-meta ml-2" style={{ color: TEXT_FAINT }}>{sub}</span>
      </p>
      <span className="shrink-0 flex items-center gap-3">
        <span className={`${BTN} bg-white`} style={{ color: REJECT, border: `1px solid ${BORDER_LIGHT}`, boxShadow: `0 0 0 4px ${REJECT}1F` }}>
          <XCircle className="w-3.5 h-3.5" /> Từ chối
        </span>
        <span className={`${BTN} text-white`} style={{ background: APPROVE, boxShadow: `0 0 0 4px ${APPROVE}29` }}>
          <CheckCircle2 className="w-3.5 h-3.5" /> Duyệt
        </span>
      </span>
    </div>
  );
}

// Ô nhập giả trong popup từ chối
function Field({ label, placeholder, optional }) {
  return (
    <div className="text-left">
      <p className="mb-1.5 text-meta font-label" style={{ color: TEXT_HEADING }}>
        {label} {optional && <span className="font-regular" style={{ color: TEXT_FAINT }}>· tuỳ chọn</span>}
      </p>
      <span className="h-10 px-3 rounded-xl bg-white flex items-center justify-between text-meta" style={{ border: `1px solid ${BORDER_LIGHT}`, color: TEXT_FAINT }}>
        {placeholder} {!optional && <ChevronDown className="w-4 h-4" />}
      </span>
    </div>
  );
}

export function RejectPopup({ title, reasonLabel, noteLabel, notePlaceholder }) {
  return (
    <div className="p-5 rounded-2xl bg-white flex flex-col gap-4" style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 12px 32px rgba(16,17,20,0.10)" }}>
      <p className="text-ui font-label text-left" style={{ color: REJECT }}>{title}</p>
      <Field label={reasonLabel} placeholder="Chọn lý do..." />
      <Field label={noteLabel} optional placeholder={notePlaceholder} />
      <span className="flex gap-2">
        <span className="flex-1 py-2.5 rounded-xl text-ui font-label text-center" style={{ border: `1px solid ${BORDER_LIGHT}`, color: TEXT_BODY }}>Hủy bỏ</span>
        <span className="flex-1 py-2.5 rounded-xl text-ui font-label text-center text-white" style={{ background: REJECT }}>Xác nhận từ chối</span>
      </span>
    </div>
  );
}
