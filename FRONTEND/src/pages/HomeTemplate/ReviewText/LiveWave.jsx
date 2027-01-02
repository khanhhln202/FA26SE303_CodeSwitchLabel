import { useLayoutEffect, useRef, useState } from "react";
import { Square } from "lucide-react";
import { DANGER, TEXT_HEADING } from "../../../constants/theme";
import { formatTime } from "../../../utils/audio";
import { STATUS } from "./sentenceStatus";
import { WAVE_BTN, WAVE_ICON, drawLive, drawWave, secondsOf } from "./waveBars";

/** Nút dừng + sóng + thời gian khi đang ghi. Tách riêng để chỉ phần này vẽ lại liên tục. */
export default function LiveWave({ meter, name, onStop }) {
  const canvasRef = useRef(null);
  const [seconds, setSeconds] = useState(0);

  useLayoutEffect(() => {
    const canvas = canvasRef.current;
    let frame;
    const tick = () => {
      drawLive(canvas, meter, DANGER);
      setSeconds(Math.floor(secondsOf(meter.peaks)));
      frame = requestAnimationFrame(tick);
    };
    drawWave(canvas, [], { color: DANGER });
    frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
  }, [meter]);

  const time = formatTime(seconds);
  return (
    <>
      <button type="button" onClick={onStop} aria-label={`Dừng ghi ${name}`} className={`${WAVE_BTN} -ml-1 bg-white transition-all hover:brightness-95`} style={{ color: STATUS.reported.color }}>
        <span className={WAVE_ICON} style={{ background: DANGER }}><Square className="w-3.5 h-3.5" fill="currentColor" /></span>
        <span className="max-sm:hidden">Dừng</span>
        <span className="sm:hidden">{time}</span>
      </button>
      <canvas ref={canvasRef} className="flex-1 min-w-0 h-9" aria-hidden="true" />
      <span className="max-sm:hidden shrink-0 w-12 inline-flex items-center justify-between text-ui font-label tabular-nums" style={{ color: TEXT_HEADING }}>
        <span className="w-2 h-2 rounded-full animate-pulse" style={{ background: DANGER }} />
        {time}
      </span>
    </>
  );
}
