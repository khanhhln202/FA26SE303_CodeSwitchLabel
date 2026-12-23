import { ArrowRight } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import { Picture } from "../../../components/Guide/GuideParts";
import { AUDIO_PRIMARY, BORDER_LIGHT, TEXT_FAINT, TEXT_HEADING } from "../../../constants/theme";
import { DecisionBar, Label, RejectPopup, plain } from "./guidePieces";

/**
 * Hình minh hoạ của trang Hướng dẫn duyệt đóng góp: vẽ lại danh sách, khung câu, nút và popup của trang "Duyệt đề xuất câu".
 * Chỉ để xem, không bấm được. Trang thật đổi giao diện thì sửa lại ở đây.
 */

const WRITER = "Người viết #8";
const CS = "[vi]Bạn gửi [en]file [vi]này qua [en]email [vi]giúp mình nhé.";
const VI = "[vi]Bạn gửi tệp này qua thư điện tử giúp mình nhé.";
const WORDS = [["file", "tệp"], ["email", "thư điện tử"]];

const Mixed = ({ children }) => <CodeSwitchText transcript={children} accent={AUDIO_PRIMARY} />;

// Một câu: dòng câu thường + dòng có thẻ
function SentenceBox({ cs }) {
  const text = cs ? CS : VI;
  return (
    <div className="flex items-start gap-2.5">
      <span className="mt-3"><Label cs={cs} /></span>
      <div className="flex-1 min-w-0 rounded-xl overflow-hidden text-left" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
        <p className="px-3 py-2.5 bg-white text-body" style={{ color: TEXT_HEADING }}><Mixed>{text}</Mixed></p>
        <p className="px-3 py-2.5 bg-[#F9F8F4] font-mono text-[13px] leading-6 text-[#4A4C53]">{text}</p>
      </div>
    </div>
  );
}

const WordMeanings = () => (
  <div className="text-left">
    <p className="mb-2 text-meta font-label" style={{ color: TEXT_HEADING }}>Nghĩa từ</p>
    <div className="flex flex-wrap gap-2">
      {WORDS.map(([source, target]) => (
        <span key={source} className="h-8 px-2.5 rounded-md bg-[#F4F3EE] inline-flex items-center gap-1.5 text-ui" style={{ color: TEXT_HEADING }}>
          <span className="font-mono" style={{ color: AUDIO_PRIMARY }}>{source}</span>
          <ArrowRight className="w-3 h-3" style={{ color: TEXT_FAINT }} /> {target}
        </span>
      ))}
    </div>
  </div>
);

/* ---------- Các bước ---------- */

const QUEUE = [
  { id: 8, cs: CS, vi: VI, active: true },
  { id: 3, cs: "[vi]Chiều nay [en]team [vi]mình có [en]meeting [vi]nhé", vi: "[vi]Chiều nay nhóm mình có buổi họp nhé" },
  { id: 15, cs: "[vi]Mình cần [en]review [vi]tài liệu này", vi: "[vi]Mình cần xem lại tài liệu này" },
];

export const ScriptQueueScene = () => (
  <Picture label="Danh sách câu chờ duyệt có nhãn Đóng góp, câu của Người viết #8 đang được chọn">
    <div className="p-1.5 rounded-2xl bg-white flex flex-col gap-0.5" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
      {QUEUE.map((row) => (
        <div key={row.id} className="px-3 py-2 rounded-lg flex flex-col gap-1 text-left" style={row.active ? { background: "#EDF7F0", border: "1px solid #BFE3CB" } : { border: "1px solid transparent" }}>
          <span className="flex items-center gap-2">
            <span className="flex-1 text-meta font-label" style={{ color: TEXT_HEADING }}>Người viết #{row.id}</span>
            <span className="w-[76px] h-4 rounded text-caption inline-flex items-center justify-center" style={{ background: "#E6F0FE", color: "#1E40AF" }}>Đóng góp</span>
          </span>
          {[row.cs, row.vi].map((text, i) => (
            <span key={i} className="flex items-center gap-2 min-w-0">
              <Label cs={i === 0} />
              <span className="min-w-0 truncate text-meta text-[#6E7078]">{plain(text)}</span>
            </span>
          ))}
        </div>
      ))}
    </div>
  </Picture>
);

export const CheckScene = () => (
  <Picture label="Câu VI-EN, câu VI và mục Nghĩa từ: file là tệp, email là thư điện tử">
    <SentenceBox cs />
    <SentenceBox />
    <WordMeanings />
  </Picture>
);

export const DecideScriptScene = () => (
  <Picture label="Nút Từ chối và Duyệt ở góc phải khung chi tiết câu"><DecisionBar title="Đóng góp" sub={WRITER} /></Picture>
);

export const RejectScriptScene = () => (
  <Picture label="Popup Từ chối câu đóng góp: chọn lý do lỗi câu, mô tả thêm rồi bấm Xác nhận từ chối">
    <RejectPopup title="Từ chối câu đóng góp" reasonLabel="Lý do lỗi câu" noteLabel="Mô tả lý do từ chối" notePlaceholder="Ví dụ: Từ 'check-in' chưa gắn nhãn [en]..." />
  </Picture>
);
