import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import WaveformInline from "../../../components/AudioPlayer/WaveformInline";
import { Picture } from "../../../components/Guide/GuideParts";
import { AUDIO_PRIMARY, BORDER_LIGHT, TEXT_FAINT, TEXT_HEADING } from "../../../constants/theme";
import { DecisionBar, Label, RejectPopup, plain } from "./guidePieces";

/**
 * Hình minh hoạ của trang Hướng dẫn duyệt ghi âm: vẽ lại đúng danh sách, khối câu, nút và popup của trang "Duyệt ghi âm".
 * Chỉ để xem, không bấm được (nút là <span>, sóng âm không có file). Trang thật đổi giao diện thì sửa lại ở đây.
 */

const SPEAKER = "Người đọc #12";
const CS = "[vi]Em nhớ [en]upload [vi]tài liệu trước [en]deadline [vi]nhé";
const VI = "[vi]Em nhớ tải tài liệu lên trước hạn chót nhé";

// Khối một bản: nhãn + câu + câu gắn nhãn + sóng âm
function Variant({ cs }) {
  const text = cs ? CS : VI;
  return (
    <div
      className="rounded-xl px-4 py-3.5 bg-white text-left"
      style={{ border: `1.5px solid ${BORDER_LIGHT}` }}
    >
      <Label cs={cs} />
      <p className="mt-2.5 text-title" style={{ color: TEXT_HEADING }}><CodeSwitchText transcript={text} accent={AUDIO_PRIMARY} /></p>
      <code className="block mt-3 pt-3 border-t border-dashed font-mono text-[14px] leading-6" style={{ borderColor: BORDER_LIGHT, color: "#4A4C53" }}>{text}</code>
      <div className="mt-3 pointer-events-none"><WaveformInline large label={cs ? "VI-EN" : "VI"} demoSeed={cs ? "guide-cs" : "guide-vi"} demoDuration={cs ? 3 : 4} /></div>
    </div>
  );
}

/* ---------- Các bước ---------- */

const QUEUE = [
  { id: 12, cs: CS, vi: VI, active: true },
  { id: 7, cs: "[vi]Chiều nay team mình có [en]meeting [vi]với khách", vi: "[vi]Chiều nay nhóm mình có buổi họp với khách" },
  { id: 31, cs: "[vi]Mình cần [en]review [vi]lại phần mã nguồn này", vi: "[vi]Mình cần xem lại phần mã nguồn này" },
];

export const QueueScene = () => (
  <Picture label="Danh sách cặp câu chờ duyệt, cặp của Người đọc #12 đang được chọn">
    <div className="p-1.5 rounded-2xl bg-white flex flex-col gap-0.5" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
      {QUEUE.map((row) => (
        <div
          key={row.id}
          className="px-3 py-2 rounded-lg flex flex-col gap-1 text-left"
          style={row.active ? { background: "#EDF7F0", border: "1px solid #BFE3CB" } : { border: "1px solid transparent" }}
        >
          <span className="flex items-center gap-2">
            <span className="flex-1 text-meta font-label" style={{ color: TEXT_HEADING }}>Người đọc #{row.id}</span>
            <span className="text-caption tabular-nums" style={{ color: TEXT_FAINT }}>0/2</span>
          </span>
          {[row.cs, row.vi].map((text, i) => (
            <span key={i} className="flex items-center gap-2 min-w-0">
              <Label cs={i === 0} />
              <span className="min-w-0 truncate text-meta" style={{ color: "#6E7078" }}>{plain(text)}</span>
            </span>
          ))}
        </div>
      ))}
    </div>
  </Picture>
);

export const ListenScene = () => (
  <Picture label={`Bản VI-EN: ${plain(CS)}. Bản VI: ${plain(VI)}. Mỗi bản có nút phát riêng`}>
    <Variant cs />
    <Variant />
  </Picture>
);

export const DecideScene = () => (
  <Picture label="Nút Từ chối và Duyệt ở góc phải khung duyệt"><DecisionBar title={SPEAKER} sub="Lượt duyệt 0/2" /></Picture>
);

export const RejectScene = () => (
  <Picture label="Popup Từ chối cặp câu: chọn lý do, mô tả thêm rồi bấm Xác nhận từ chối">
    <RejectPopup title={`Từ chối cặp câu · ${SPEAKER}`} reasonLabel="Lý do từ chối" noteLabel="Mô tả chi tiết" notePlaceholder="Ví dụ: Phát âm từ 'deadline' chưa rõ, bị nuốt âm đuôi..." />
  </Picture>
);
