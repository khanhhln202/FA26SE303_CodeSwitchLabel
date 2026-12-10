import { Check, Mic, RotateCcw, Square } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import WaveformInline from "../../../components/AudioPlayer/WaveformInline";
import { SPEAKER_ACCENT as ACCENT, BORDER_LIGHT, SURFACE_MUTED, TEXT_BODY, TEXT_HEADING } from "../../../constants/theme";
import LiveWave from "../ReviewTextSample/LiveWave";
import { STATUS } from "../ReviewTextSample/sentenceStatus";

const RECORDING = "#D6404B";

/**
 * Một nửa của câu đang mở: câu đọc, nhãn và micro ngay bên dưới.
 * state: "next" (tới lượt ghi) | "live" (đang ghi) | "done" (có bản ghi) | "wait" (chưa tới lượt hoặc không cần ghi)
 */
export default function PartRecorder({ part, sentence, state, url, analyser, long, micRef, onMic, onRedo, redoDisabled }) {
  const content = part.key === "cs" ? sentence.csContent : sentence.viContent;
  const live = state === "live";

  return (
    <div className="min-w-0 flex flex-col md:last:border-l md:last:pl-8" style={{ borderColor: BORDER_LIGHT }}>
      <p className="flex items-center gap-1.5 text-meta font-label" style={{ color: state === "done" ? STATUS.recorded.color : live ? RECORDING : state === "next" ? ACCENT : TEXT_BODY }}>
        {part.title}
        {state === "done" && <Check className="w-3.5 h-3.5" strokeWidth={3} />}
      </p>
      <p className={`mt-1.5 font-label ${long ? "text-[20px] leading-7.5" : "text-[22px] leading-8 xl:text-[24px] xl:leading-8.5"}`} style={{ color: state === "wait" ? TEXT_BODY : TEXT_HEADING, textWrap: "balance" }}>
        {part.key === "cs" ? <CodeSwitchText transcript={content} accent={ACCENT} /> : sentence.viPlain}
      </p>
      {/* Nhãn [vi]/[en] bắt buộc luôn hiện, nguyên chuỗi API trả về */}
      <p className="mt-2 text-ui" style={{ color: "#55575F" }}>{content}</p>

      {/* mt-auto: hai micro luôn thẳng hàng dù hai câu dài ngắn khác nhau */}
      <div className="mt-auto pt-5">
        <div className="h-12 flex items-center gap-3">
          {state === "next" || live ? (
            <>
              <button
                ref={micRef}
                type="button"
                onClick={onMic}
                aria-label={live ? `Dừng ghi ${part.name}` : `Ghi ${part.name}`}
                className="w-12 h-12 shrink-0 rounded-full inline-flex items-center justify-center text-white outline-none transition-[background-color,transform] hover:scale-105 active:scale-95 focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-[#3563C9]"
                style={{ background: live ? RECORDING : ACCENT }}
              >
                {live ? <Square className="w-4 h-4" fill="currentColor" /> : <Mic className="w-5 h-5" />}
              </button>
              {live ? (
                <div className="flex-1 min-w-0"><LiveWave analyser={analyser} /></div>
              ) : (
                <span className="text-ui font-label" style={{ color: ACCENT }}>Bấm để ghi</span>
              )}
            </>
          ) : state === "done" ? (
            <>
              <WaveformInline src={url} label={part.label} demoSeed={`${sentence.scriptId}-${part.key}`} demoDuration={4} large className="flex-1 min-w-0" />
              {onRedo && (
                <button
                  type="button"
                  onClick={onRedo}
                  disabled={redoDisabled}
                  aria-label={`Ghi lại ${part.name}`}
                  className="h-9 px-2.5 shrink-0 rounded-lg inline-flex items-center gap-1.5 text-meta font-label transition-colors hover:bg-[#F7F5EF] disabled:opacity-40"
                  style={{ color: TEXT_BODY }}
                >
                  <RotateCcw className="w-3.5 h-3.5" /> Ghi lại
                </button>
              )}
            </>
          ) : (
            <>
              <span className="w-12 h-12 shrink-0 rounded-full inline-flex items-center justify-center" style={{ background: SURFACE_MUTED, color: TEXT_BODY }}>
                <Mic className="w-5 h-5" />
              </span>
              <span className="text-ui" style={{ color: TEXT_BODY }}>Chưa ghi</span>
            </>
          )}
        </div>
      </div>
    </div>
  );
}
