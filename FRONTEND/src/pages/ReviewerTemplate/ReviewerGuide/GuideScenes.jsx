import { CheckCircle2, ChevronDown, XCircle } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import WaveformInline from "../../../components/AudioPlayer/WaveformInline";
import { Example, Examples, Picture } from "../../../components/Guide/GuideParts";
import { AUDIO_PRIMARY, BORDER_LIGHT, REVIEWER_ACCENT as ACCENT, TEXT_BODY, TEXT_FAINT, TEXT_HEADING } from "../../../constants/theme";

/**
 * Hình minh hoạ của trang Hướng dẫn duyệt ghi âm: vẽ lại đúng danh sách, khối câu, nút và popup của trang "Duyệt ghi âm".
 * Chỉ để xem, không bấm được (nút là <span>, sóng âm không có file). Trang thật đổi giao diện thì sửa lại ở đây.
 */

const SPEAKER = "Người đọc #12";
const CS = "[vi]Em nhớ [en]upload [vi]tài liệu trước [en]deadline [vi]nhé";
const VI = "[vi]Em nhớ tải tài liệu lên trước hạn chót nhé";
const plain = (text) => text.replace(/\[(vi|en)\]/g, "");

const REJECT = "#C63B3B";
const APPROVE = "#2F855A";
const BTN = "h-7 px-2.5 rounded-lg text-meta font-label inline-flex items-center gap-1";

// Nhãn VI-EN / VI giống trang duyệt
function Label({ cs }) {
  return (
    <span
      className="text-tag font-emphasis w-9 h-4 shrink-0 rounded inline-flex items-center justify-center"
      style={cs ? { background: `${AUDIO_PRIMARY}1A`, color: AUDIO_PRIMARY } : { background: "#F0EEE6", color: "#6E7078" }}
    >
      {cs ? "VI-EN" : "VI"}
    </span>
  );
}

// Khối một bản: nhãn + câu + câu gắn nhãn + sóng âm. focus = bản đang nghe, dim = bản chưa tới lượt
function Variant({ cs, focus = false, dim = false }) {
  const text = cs ? CS : VI;
  return (
    <div
      className="rounded-xl px-4 py-3.5 bg-white text-left transition-opacity"
      style={{ border: `1.5px solid ${focus ? ACCENT : BORDER_LIGHT}`, boxShadow: focus ? `0 0 0 4px ${ACCENT}1A` : "none", opacity: dim ? 0.45 : 1 }}
    >
      <Label cs={cs} />
      <p className="mt-2.5 text-title" style={{ color: TEXT_HEADING }}><CodeSwitchText transcript={text} accent={AUDIO_PRIMARY} /></p>
      <code className="block mt-3 pt-3 border-t border-dashed font-mono text-[14px] leading-6" style={{ borderColor: BORDER_LIGHT, color: "#4A4C53" }}>{text}</code>
      <div className="mt-3 pointer-events-none"><WaveformInline large label={cs ? "VI-EN" : "VI"} demoSeed={cs ? "guide-cs" : "guide-vi"} demoDuration={cs ? 3 : 4} /></div>
    </div>
  );
}

// Thanh tiêu đề khung duyệt: người đọc + lượt duyệt + nút. mark = tô nổi hai nút
function PairHeader({ mark = false }) {
  return (
    <div className="px-4 py-3 rounded-xl bg-white flex items-center justify-between gap-3" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
      <p className="min-w-0 text-left">
        <span className="text-ui font-label" style={{ color: TEXT_HEADING }}>{SPEAKER}</span>
        <span className="text-meta ml-2" style={{ color: TEXT_FAINT }}>Lượt duyệt 0/2</span>
      </p>
      <span className="shrink-0 flex items-center gap-1.5">
        <span className={`${BTN} bg-white`} style={{ color: REJECT, border: `1px solid ${BORDER_LIGHT}`, boxShadow: mark ? `0 0 0 4px ${REJECT}1F` : "none" }}>
          <XCircle className="w-3.5 h-3.5" /> Từ chối
        </span>
        <span className={`${BTN} text-white`} style={{ background: APPROVE, boxShadow: mark ? `0 0 0 4px ${APPROVE}29` : "none" }}>
          <CheckCircle2 className="w-3.5 h-3.5" /> Duyệt
        </span>
      </span>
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

export const ListenCsScene = () => (
  <Picture label={`Bản VI-EN đang được nghe: ${plain(CS)}`}>
    <Variant cs focus />
    <Variant dim />
  </Picture>
);

export const ListenViScene = () => (
  <Picture label={`Bản VI đang được nghe: ${plain(VI)}`}>
    <Variant cs dim />
    <Variant focus />
  </Picture>
);

export const DecideScene = () => (
  <Picture label="Nút Từ chối và Duyệt ở góc phải khung duyệt">
    <PairHeader mark />
    <Examples>
      <Example ok note="Bấm “Duyệt”.">Cả hai bản đều đọc đúng, nghe rõ</Example>
      <Example note="Bấm “Từ chối”: cả cặp bị từ chối, kể cả bản còn lại đọc tốt.">Một bản có lỗi</Example>
    </Examples>
  </Picture>
);

// Ô chọn giả trong popup từ chối
function Select({ label, placeholder, hint }) {
  return (
    <div className="text-left">
      <p className="mb-1.5 text-meta font-label" style={{ color: TEXT_HEADING }}>
        {label} {hint && <span className="font-regular" style={{ color: TEXT_FAINT }}>· {hint}</span>}
      </p>
      <span className="h-10 px-3 rounded-xl bg-white flex items-center justify-between text-meta" style={{ border: `1px solid ${BORDER_LIGHT}`, color: TEXT_FAINT }}>
        {placeholder} {!hint && <ChevronDown className="w-4 h-4" />}
      </span>
    </div>
  );
}

export const RejectScene = () => (
  <Picture label="Popup Từ chối cặp câu: chọn lý do, mô tả thêm rồi bấm Xác nhận từ chối">
    <div className="p-5 rounded-2xl bg-white flex flex-col gap-4" style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 12px 32px rgba(16,17,20,0.10)" }}>
      <p className="text-ui font-label text-left" style={{ color: REJECT }}>Từ chối cặp câu · {SPEAKER}</p>
      <Select label="Lý do từ chối" placeholder="Chọn lý do..." />
      <Select label="Mô tả chi tiết" hint="tuỳ chọn" placeholder="Ví dụ: Phát âm từ 'deadline' chưa rõ, bị nuốt âm đuôi..." />
      <span className="flex gap-2">
        <span className="flex-1 py-2.5 rounded-xl text-ui font-label text-center" style={{ border: `1px solid ${BORDER_LIGHT}`, color: TEXT_BODY }}>Hủy bỏ</span>
        <span className="flex-1 py-2.5 rounded-xl text-ui font-label text-center text-white" style={{ background: REJECT }}>Xác nhận từ chối</span>
      </span>
    </div>
  </Picture>
);

/* ---------- Từ chối khi ---------- */

// Gạch dưới chỗ người đọc nói khác câu chữ
const Diff = ({ children }) => <span className="font-label underline decoration-2 underline-offset-4" style={{ textDecorationColor: REJECT }}>{children}</span>;

export const WordsScene = () => (
  <Examples>
    <Example ok note="Đúng từng từ với câu trên màn hình.">“Em nhớ upload tài liệu trước deadline nhé”</Example>
    <Example note="Thiếu từ “trước”.">“Em nhớ upload tài liệu deadline nhé”</Example>
    <Example note="Dư từ “hạn”.">“Em nhớ upload tài liệu trước <Diff>hạn</Diff> deadline nhé”</Example>
    <Example note="Đổi từ, dù cùng nghĩa.">“Em nhớ <Diff>gửi</Diff> tài liệu trước deadline nhé”</Example>
    <Example note="Đọc thành tiếng nhãn [vi], [en] là dư từ.">“<Diff>vi</Diff> Em nhớ <Diff>en</Diff> upload…”</Example>
  </Examples>
);

export const EnglishScene = () => (
  <Examples>
    <Example ok note="Phát âm chuẩn tiếng Anh.">deploy, review, Docker, Microsoft</Example>
    <Example ok note="Đọc theo cách phổ biến trong giới công nghệ.">API → “ây-pi-ai”, C# → “xi sáp”</Example>
    <Example ok note="Có nhiều cách đọc phổ biến thì cách nào cũng được.">GPT-4 → “gi-pi-ti four” hoặc “gi-pi-ti bốn”</Example>
    <Example note="Đọc theo kiểu đánh vần tiếng Việt.">deploy → “đê-ploi”</Example>
  </Examples>
);

export const SoundScene = () => (
  <Examples>
    <Example note="Phải tăng âm lượng mới nghe được.">Nói quá nhỏ</Example>
    <Example note="Quạt, điều hoà, xe cộ, chuông điện thoại, tiếng vang.">Có tiếng ồn nền</Example>
    <Example note="Âm rè, mất tiếng giữa chừng, to quá bị vỡ tiếng.">Lỗi thu âm</Example>
    <Example note="Có từ bị nuốt, nghe không ra là từ gì.">Một từ nghe không rõ</Example>
  </Examples>
);

export const FlowScene = () => (
  <Examples>
    <Example ok note="Đọc liền mạch như đang trò chuyện.">Chuyển sang tiếng Anh mượt, không ngắt hơi</Example>
    <Example note="Ngập ngừng, nói lắp, đọc lại giữa câu.">Đọc vấp</Example>
    <Example note="Dừng hẳn trước từ tiếng Anh, hoặc ngắt quãng bất thường.">Ngắt quãng</Example>
    <Example note="“ừm”, “à”, “thì” không có trong câu.">Thêm từ đệm</Example>
  </Examples>
);

export const PairScene = () => (
  <Examples>
    <Example ok note="Duyệt cả cặp.">Bản VI-EN đạt, bản VI đạt</Example>
    <Example note="Từ chối cả cặp.">Bản VI-EN có lỗi, bản VI đạt</Example>
    <Example note="Từ chối cả cặp.">Bản VI-EN đạt, bản VI có lỗi</Example>
  </Examples>
);
