import { useEffect, useState } from "react";
import { formatTime } from "../../../utils/audio";
import { DANGER, TEXT_HEADING } from "../../../constants/theme";

const BARS = 56;
const INTERVAL_MS = 80;

/** Sóng âm trực tiếp + thời gian khi đang ghi. Tách riêng để chỉ phần này vẽ lại liên tục. */
export default function LiveWave({ analyser }) {
  const [levels, setLevels] = useState(() => Array(BARS).fill(4));
  const [seconds, setSeconds] = useState(0);

  useEffect(() => {
    const startedAt = Date.now();
    const data = new Uint8Array(analyser.fftSize);
    const timer = setInterval(() => {
      analyser.getByteTimeDomainData(data);
      const rms = Math.sqrt(data.reduce((sum, v) => sum + ((v - 128) / 128) ** 2, 0) / data.length);
      // Căn bậc để tiếng nhỏ vẫn thấy nhích lên
      const level = Math.max(8, Math.min(100, rms ** 0.55 * 130));
      setLevels((prev) => [...prev.slice(1), level]);
      setSeconds(Math.floor((Date.now() - startedAt) / 1000));
    }, INTERVAL_MS);
    return () => clearInterval(timer);
  }, [analyser]);

  return (
    <div className="w-full h-full flex items-center gap-3">
      <span className="w-2.5 h-2.5 rounded-full shrink-0 animate-pulse" style={{ background: DANGER }} />
      <div className="flex-1 min-w-0 h-7 flex items-center gap-[3px]" aria-hidden="true">
        {levels.map((level, i) => (
          <span key={i} className="flex-1 rounded-full" style={{ height: `${level}%`, background: DANGER, opacity: 0.35 + 0.65 * (level / 100) }} />
        ))}
      </div>
      <span className="text-meta font-label tabular-nums" style={{ color: TEXT_HEADING }}>{formatTime(seconds)}</span>
    </div>
  );
}
