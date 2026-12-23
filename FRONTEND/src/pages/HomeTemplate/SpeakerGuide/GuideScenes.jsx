import { ArrowRight, Check, Flag, Mic, Play, RotateCcw, Send, Square } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import {
  SPEAKER_ACCENT as ACCENT,
  SPEAKER_ACCENT_ACTIVE_ICON as BRAND,
  BORDER_LIGHT, DANGER, SURFACE_PAGE, TEXT_BODY, TEXT_HEADING,
  TEXT_FAINT,
} from "../../../constants/theme";
import { generatePeaks } from "../../../utils/audio";
import { STATUS } from "../ReviewText/sentenceStatus";
import { Picture } from "../../../components/Guide/GuideParts";

/**
 * Hình minh hoạ của trang Hướng dẫn: vẽ lại đúng thẻ câu và nút của trang ghi âm / trang đóng góp.
 * Chỉ để xem, không bấm được (nút là <span>). Trang thật đổi giao diện thì sửa lại ở đây.
 */

const OK = STATUS.recorded.color;
const BAD = STATUS.reported.color;
const SAMPLE_CS = "[vi]Bạn [en]check [vi]giúp mình giờ bay với";
const CONTRIBUTE_CS = "[vi]Bạn gửi [en]file [vi]này qua [en]email [vi]giúp mình nhé.";
const CONTRIBUTE_VI = "Bạn gửi tệp này qua thư điện tử giúp mình nhé.";
const TAG_COLORS = { "[en]": ACCENT, "[vi]": OK };

const PILL = "shrink-0 h-9 pl-1 pr-3 rounded-full inline-flex items-center gap-2.5 text-ui font-label";
const PILL_ICON = "w-7 h-7 rounded-full inline-flex items-center justify-center";

function SentenceCard({ tone, report = false, children }) {
  return (
    <div className="rounded-2xl bg-white" style={{ border: `1.5px solid ${tone ?? BORDER_LIGHT}`, boxShadow: tone ? `0 0 0 4px ${tone}14` : "none" }}>
      <div className="px-4 pt-3 min-h-12 flex items-center justify-between text-meta font-label" style={{ color: tone ?? TEXT_BODY }}>
        Câu Việt-Anh
        {report && (
          <span className={PILL} style={{ color: BAD, border: `1px solid ${BORDER_LIGHT}`, boxShadow: `0 0 0 4px ${DANGER}1F` }}>
            <span className={PILL_ICON} style={{ background: DANGER, color: "#FFFFFF" }}><Flag className="w-3.5 h-3.5" /></span>
            Báo lỗi
          </span>
        )}
      </div>
      <div className="px-3 py-5 flex flex-col items-center gap-2 text-center">
        <p className="font-label text-[24px] leading-[34px]" style={{ color: TEXT_HEADING, textWrap: "balance" }}>
          <CodeSwitchText transcript={SAMPLE_CS} accent={ACCENT} />
        </p>
        <p className="px-3 py-1 rounded-xl text-[16px] leading-6" style={{ background: SURFACE_PAGE, color: TEXT_HEADING }}>
          {SAMPLE_CS.split(/(\[(?:vi|en)\])/).map((piece, i) =>
            TAG_COLORS[piece] ? <span key={i} className="font-label" style={{ color: TAG_COLORS[piece] }}>{piece}</span> : piece,
          )}
        </p>
      </div>
      {children && (
        <div className="h-12 px-3 rounded-b-2xl flex items-center gap-2" style={{ background: tone ? `${tone}0F` : "transparent" }}>{children}</div>
      )}
    </div>
  );
}

const ReadyPill = () => (
  <span className={PILL} style={{ color: ACCENT, background: `${ACCENT}1A` }}>
    <span className={PILL_ICON} style={{ background: ACCENT, color: "#FFFFFF" }}><Mic className="w-3.5 h-3.5" /></span>
    Sẵn sàng ghi
  </span>
);

const StartPill = () => (
  <span className={PILL} style={{ color: "#FFFFFF", background: ACCENT }}>
    <span className={PILL_ICON} style={{ background: "#FFFFFF", color: ACCENT }}><Mic className="w-3.5 h-3.5" /></span>
    Bắt đầu ghi
  </span>
);

const StopPill = () => (
  <span className={`${PILL} bg-white`} style={{ color: BAD }}>
    <span className={PILL_ICON} style={{ background: DANGER, color: "#FFFFFF" }}><Square className="w-3 h-3" fill="currentColor" /></span>
    Dừng
  </span>
);

// silence = số vạch im lặng ở mỗi đầu
function Wave({ silence = 4, color = `${ACCENT}80`, bars = 56 }) {
  const peaks = generatePeaks("huong-dan", bars * 2).slice(bars / 2, bars * 1.5);
  return (
    <span className="flex-1 min-w-0 h-7 flex items-center gap-x-[0.7%]">
      {peaks.map((peak, i) => (
        <span
          key={i}
          className="flex-1 rounded-full"
          style={{ height: i < silence || i >= bars - silence ? 2 : `${Math.max(20, Math.sqrt(peak) * 100)}%`, background: color }}
        />
      ))}
    </span>
  );
}

const Player = () => (
  <span className="flex-1 min-w-0 h-9 pl-1 pr-4 rounded-full flex items-center gap-2.5" style={{ background: `${ACCENT}1A` }}>
    <span className={`${PILL_ICON} shrink-0`} style={{ background: ACCENT, color: "#FFFFFF" }}><Play className="w-3.5 h-3.5 ml-0.5" fill="currentColor" /></span>
    <Wave silence={3} />
  </span>
);

/* ---------- Ghi âm ---------- */

export const ReadScene = () => (
  <Picture label="Thẻ câu cần đọc: câu Việt-Anh và câu có gắn nhãn bên dưới, nút Báo lỗi ở góc trên bên phải"><SentenceCard report /></Picture>
);

// Ba nút hiện lần lượt ở cùng một chỗ trong thẻ câu
export const RecordScene = () => (
  <Picture label="Ba nút bấm lần lượt: Sẵn sàng ghi, Bắt đầu ghi, Dừng">
    <div className="p-4 rounded-2xl flex flex-wrap items-center justify-center gap-3" style={{ border: `1.5px solid ${BORDER_LIGHT}` }}>
      <ReadyPill />
      <ArrowRight className="w-4 h-4" style={{ color: TEXT_FAINT }} />
      <StartPill />
      <ArrowRight className="w-4 h-4" style={{ color: TEXT_FAINT }} />
      <span className="rounded-full" style={{ border: `1px solid ${DANGER}66` }}><StopPill /></span>
    </div>
  </Picture>
);

export const ListenScene = () => (
  <Picture label="Thanh nghe lại bản ghi, bên phải có nút Ghi lại">
    <div className="p-3 rounded-2xl flex items-center gap-2" style={{ border: `1.5px solid ${BORDER_LIGHT}` }}>
      <Player />
      <span className="shrink-0 h-8 px-3.5 rounded-full inline-flex items-center gap-1.5 text-ui font-label" style={{ color: ACCENT, border: `1px solid ${ACCENT}66` }}>
        <RotateCcw className="w-4 h-4" /> Ghi lại
      </span>
    </div>
  </Picture>
);

export const SubmitScene = () => (
  <Picture label="Hai câu đều có dấu tích xanh và nút Gửi và sang câu tiếp">
    {["Câu Việt-Anh", "Câu tiếng Việt"].map((title) => (
      <div key={title} className="p-3 rounded-2xl" style={{ border: `1.5px solid ${BORDER_LIGHT}` }}>
        <p className="mb-2.5 flex items-center gap-2 text-meta font-label" style={{ color: TEXT_BODY }}>
          <span className="w-5 h-5 rounded-full inline-flex items-center justify-center text-white" style={{ background: STATUS.recorded.solid }}><Check className="w-3 h-3" strokeWidth={3.5} /></span>
          {title}
        </p>
        <div className="flex"><Player /></div>
      </div>
    ))}
    <span className="h-13 rounded-2xl inline-flex items-center justify-center gap-2 text-body font-label text-white" style={{ background: STATUS.recorded.solid }}>
      <Send className="w-4 h-4" /> Gửi và sang câu tiếp
    </span>
  </Picture>
);

/* ---------- Đóng góp câu ---------- */

const Field = ({ label, children }) => (
  <div>
    <p className="mb-1.5 text-meta font-label" style={{ color: TEXT_HEADING }}>{label}</p>
    <div className="px-3.5 py-3 rounded-xl text-title" style={{ color: TEXT_HEADING, background: SURFACE_PAGE, border: `1.5px solid ${BORDER_LIGHT}` }}>{children}</div>
  </div>
);

export const WriteCsScene = () => (
  <Picture label="Ô Câu Việt-Anh: Bạn gửi file này qua email giúp mình nhé.">
    <Field label="Câu Việt-Anh"><CodeSwitchText transcript={CONTRIBUTE_CS} accent={ACCENT} /></Field>
  </Picture>
);

export const WriteViScene = () => (
  <Picture label={`Ô Câu tiếng Việt tương đương: ${CONTRIBUTE_VI}`}>
    <Field label="Câu tiếng Việt tương đương">{CONTRIBUTE_VI}</Field>
  </Picture>
);

export const SendScene = () => (
  <Picture label="Nút Gửi đóng góp để duyệt">
    <span className="self-center px-4 py-2.5 rounded-xl inline-flex items-center gap-2 text-ui font-label text-white" style={{ background: BRAND }}>
      <Send className="w-4 h-4" /> Gửi đóng góp để duyệt
    </span>
  </Picture>
);
