import { Check, Flag, Mic, Play, RotateCcw, Send, Square, User } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import {
  SPEAKER_ACCENT as ACCENT,
  SPEAKER_ACCENT_ACTIVE_ICON as BRAND,
  BORDER_LIGHT, DANGER, SURFACE_PAGE, TEXT_BODY, TEXT_HEADING,
  TEXT_FAINT,
} from "../../../constants/theme";
import { generatePeaks } from "../../../utils/audio";
import { STATUS } from "../ReviewText/sentenceStatus";
import { Example, Examples, Picture } from "../../../components/Guide/GuideParts";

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

// silence = số vạch im lặng ở mỗi đầu; mark = màu tô nền hai đoạn im lặng đó
function Wave({ silence = 4, mark, color = `${ACCENT}80`, bars = 56 }) {
  const peaks = generatePeaks("huong-dan", bars * 2).slice(bars / 2, bars * 1.5);
  return (
    <span className="relative flex-1 min-w-0 h-7 flex items-center gap-x-[0.7%]">
      {mark && ["left-0", "right-0"].map((side) => (
        <span key={side} className={`absolute inset-y-0.5 ${side} rounded-md`} style={{ width: `${(silence / bars) * 100}%`, background: `${mark}2E` }} />
      ))}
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

const Player = ({ silence, mark }) => (
  <span className="flex-1 min-w-0 h-9 pl-1 pr-4 rounded-full flex items-center gap-2.5" style={{ background: `${ACCENT}1A` }}>
    <span className={`${PILL_ICON} shrink-0`} style={{ background: ACCENT, color: "#FFFFFF" }}><Play className="w-3.5 h-3.5 ml-0.5" fill="currentColor" /></span>
    <Wave silence={silence} mark={mark} />
  </span>
);

const Pair = ({ cs, vi }) => (
  <>
    <p><CodeSwitchText transcript={cs} accent={ACCENT} /></p>
    <p>{vi}</p>
  </>
);

/* ---------- Ghi âm ---------- */

export const ReadScene = () => (
  <Picture label="Thẻ câu cần đọc, bên dưới có nút Sẵn sàng ghi"><SentenceCard><ReadyPill /></SentenceCard></Picture>
);

export const RecordScene = () => (
  <Picture label="Nút Bắt đầu ghi trong thẻ câu viền xanh; khi đang ghi thì chuyển thành nút Dừng kèm sóng âm">
    <SentenceCard tone={ACCENT}><StartPill /></SentenceCard>
    <div className="h-12 px-3 rounded-2xl flex items-center gap-3" style={{ border: `1.5px solid ${DANGER}`, background: `${DANGER}0F` }}>
      <StopPill /><Wave silence={0} color={DANGER} />
    </div>
  </Picture>
);

export const ListenScene = () => (
  <Picture label="Thanh nghe lại bản ghi, bên phải có nút Ghi lại">
    <SentenceCard>
      <Player silence={3} />
      <span className="shrink-0 h-8 px-3.5 rounded-full inline-flex items-center gap-1.5 text-ui font-label" style={{ color: ACCENT, border: `1px solid ${ACCENT}66` }}>
        <RotateCcw className="w-4 h-4" /> Ghi lại
      </span>
    </SentenceCard>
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
        <div className="flex"><Player silence={3} /></div>
      </div>
    ))}
    <span className="h-13 rounded-2xl inline-flex items-center justify-center gap-2 text-body font-label text-white" style={{ background: STATUS.recorded.solid }}>
      <Send className="w-4 h-4" /> Gửi và sang câu tiếp
    </span>
  </Picture>
);

export const ReadingScene = () => (
  <Examples>
    <Example ok note="Đúng từng từ, liền hơi">Bạn check giúp mình giờ bay với</Example>
    <Example note="Thêm từ, ngắt trước từ tiếng Anh">Bạn… ừm… check giúp mình giờ bay với</Example>
    <Example note="Tự đổi từ">Bạn kiểm tra giúp mình giờ bay với</Example>
  </Examples>
);

export const SilenceScene = () => (
  <div className="w-full max-w-xl flex flex-col gap-6">
    {[
      { label: "Vừa đủ", silence: 5, color: OK },
      { label: "Quá dài, nên ghi lại", silence: 18, color: BAD },
    ].map((row) => (
      <div key={row.label}>
        <p className="mb-2 text-body font-label" style={{ color: row.color }}>{row.label}</p>
        <div className="flex" aria-hidden="true"><Player silence={row.silence} mark={row.color} /></div>
      </div>
    ))}
  </div>
);

const ACRONYMS = [
  ["API", "ây-pi-ai"],
  ["C#", "xi sáp"],
  ["VB.NET", "vi-bi đót nét"],
  ["Node.js", "nốt gi ét"],
  ["GPT-4", "gi-pi-ti four hoặc gi-pi-ti bốn"],
];

export const AcronymScene = () => (
  <dl className="w-full max-w-md">
    {ACRONYMS.map(([word, reading]) => (
      <div key={word} className="py-3 flex items-baseline justify-between gap-4 border-b last:border-b-0" style={{ borderColor: BORDER_LIGHT }}>
        <dt className="text-title font-label" style={{ color: TEXT_HEADING }}>{word}</dt>
        <dd className="text-title text-right" style={{ color: TEXT_BODY }}>{reading}</dd>
      </div>
    ))}
  </dl>
);

export const PlaceScene = () => (
  <div role="img" aria-label="Micro cách miệng 15 đến 20 cm" className="w-full max-w-md flex items-center gap-4">
    <span className="w-16 h-16 shrink-0 rounded-full inline-flex items-center justify-center" style={{ background: SURFACE_PAGE, color: TEXT_HEADING }}><User className="w-7 h-7" /></span>
    <span className="flex-1 flex flex-col items-center gap-2">
      <span className="text-headline font-label" style={{ color: ACCENT }}>15–20 cm</span>
      <span className="w-full border-t-2 border-dashed" style={{ borderColor: `${ACCENT}80` }} />
      <span className="text-ui" style={{ color: TEXT_BODY }}>từ miệng tới micro</span>
    </span>
    <span className="w-16 h-16 shrink-0 rounded-full inline-flex items-center justify-center text-white" style={{ background: ACCENT }}><Mic className="w-7 h-7" /></span>
  </div>
);

export const ReportScene = () => (
  <Picture label="Nút Báo lỗi nằm ở góc trên bên phải của câu"><SentenceCard report /></Picture>
);

/* ---------- Đóng góp câu ---------- */

// 3 bước đóng góp dùng chung 1 khung form (luôn đủ 2 ô + nút gửi) để chuyển bước không bị nhảy:
// ô của bước đang xem nổi viền, ô chưa tới lượt để trống, nút gửi chỉ đậm ở bước cuối
const Field = ({ label, active, placeholder, children }) => (
  <div>
    <p className="mb-1.5 text-meta font-label" style={{ color: active ? ACCENT : TEXT_HEADING }}>{label}</p>
    <div
      className="px-3.5 py-3 rounded-xl text-title transition-all"
      style={{
        color: children ? TEXT_HEADING : TEXT_FAINT,
        background: children ? SURFACE_PAGE : "#FFFFFF",
        border: `1.5px ${children ? "solid" : "dashed"} ${active ? ACCENT : BORDER_LIGHT}`,
        boxShadow: active ? `0 0 0 4px ${ACCENT}14` : "none",
      }}
    >
      {children || placeholder}
    </div>
  </div>
);

const ContributeForm = ({ step, label }) => (
  <Picture label={label}>
    <Field label="Câu Việt-Anh" active={step === 1}>
      <CodeSwitchText transcript={CONTRIBUTE_CS} accent={ACCENT} />
    </Field>
    <Field label="Câu tiếng Việt tương đương" active={step === 2} placeholder="Câu tiếng Việt cùng nghĩa">
      {step >= 2 ? CONTRIBUTE_VI : null}
    </Field>
    <span
      className="self-end px-4 py-2.5 rounded-xl inline-flex items-center gap-2 text-ui font-label text-white transition-all"
      style={{ background: BRAND, opacity: step === 3 ? 1 : 0.35, boxShadow: step === 3 ? `0 0 0 4px ${BRAND}26` : "none" }}
    >
      <Send className="w-4 h-4" /> Gửi đóng góp để duyệt
    </span>
  </Picture>
);

export const WriteCsScene = () => <ContributeForm step={1} label="Ô Câu Việt-Anh: Bạn gửi file này qua email giúp mình nhé." />;

export const WriteViScene = () => <ContributeForm step={2} label={`Ô Câu tiếng Việt tương đương: ${CONTRIBUTE_VI}`} />;

export const SendScene = () => <ContributeForm step={3} label="Hai ô câu đã điền và nút Gửi đóng góp để duyệt" />;

export const MeaningScene = () => (
  <Examples>
    <Example ok note="Hai câu cùng nghĩa"><Pair cs="[vi]Mình cần [en]review [vi]tài liệu này" vi="Mình cần xem lại tài liệu này" /></Example>
    <Example note="Câu dưới đã đổi nghĩa"><Pair cs="[vi]Mình cần [en]review [vi]tài liệu này" vi="Mình cần gửi tài liệu này" /></Example>
  </Examples>
);

export const NaturalScene = () => (
  <Examples>
    <Example ok note="Từ tiếng Anh hay dùng khi nói chuyện"><CodeSwitchText transcript="[vi]Chiều nay [en]team [vi]mình có [en]meeting [vi]nhé" accent={ACCENT} /></Example>
    <Example note="Chêm tiếng Anh gượng"><CodeSwitchText transcript="[vi]Tôi [en]very [vi]thích [en]eat [vi]phở buổi sáng" accent={ACCENT} /></Example>
  </Examples>
);
