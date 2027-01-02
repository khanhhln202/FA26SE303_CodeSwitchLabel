import { useLayoutEffect, useReducer, useRef, useState } from "react";
import { Pause, Play } from "lucide-react";
import { SPEAKER_ACCENT as ACCENT, TEXT_BODY } from "../../../constants/theme";
import useWaveSurfer from "../../../hooks/useWaveSurfer";
import { formatTime } from "../../../utils/audio";
import { WAVE_BTN, WAVE_ICON, drawWave, liveScroll, peaksOfFile, secondsOf, widthOf } from "./waveBars";

const SAMPLE_RATE = 48000; // giữ đủ âm cao (s, x, ch) để sóng khớp với lúc ghi
const UNPLAYED = "#90A9E1";

/**
 * Thanh nghe lại: nút nghe + thời gian + sóng. Bấm vào sóng để tua; bản dài thì sóng trôi theo chỗ đang nghe, kéo ngang để xem.
 * - src: link nghe; chưa có thì hiện băng chấm trong lúc chờ.
 * - wave: sóng đã vẽ lúc ghi ({ peaks, position }), dùng lại nguyên để bấm dừng thì sóng không đổi. Không có thì tính từ file.
 * - failed: không lấy được link nghe.
 * Mỗi bản ghi cần một key riêng.
 */
export default function TakePlayer({ src, wave, name, failed = false }) {
  const canvasRef = useRef(null);
  const scrollerRef = useRef(null);
  const engineRef = useRef(null); // WaveSurfer chỉ tải, giải mã và phát; sóng do drawWave vẽ
  const [filePeaks, setFilePeaks] = useState([]);
  const [, redraw] = useReducer((n) => n + 1, 0);
  const { ready, playing, currentTime, duration, error, playPause, seekBy } = useWaveSurfer(engineRef, src ?? null, {
    height: 1,
    barWidth: undefined, // để renderFunction nhận đủ cả file, không bị cắt theo cột
    barGap: undefined,
    sampleRate: SAMPLE_RATE,
    renderFunction: ([samples]) => setFilePeaks(peaksOfFile(samples, SAMPLE_RATE)),
  });

  const peaks = wave?.peaks ?? filePeaks;
  const width = widthOf(peaks);
  const total = wave ? secondsOf(peaks) : duration;
  const played = duration ? (currentTime / duration) * width : 0;
  const broken = !ready && (failed || error);
  const Icon = playing ? Pause : Play;

  const draw = () => drawWave(canvasRef.current, peaks, { scroll: scrollerRef.current.scrollLeft, played, color: UNPLAYED, playedColor: ACCENT });

  // Vừa ghi xong: đứng yên đúng chỗ đang ghi, bấm nghe mới trôi về đầu
  useLayoutEffect(() => {
    if (wave) scrollerRef.current.scrollLeft = liveScroll(wave.position, scrollerRef.current.clientWidth);
  }, [wave]);

  // Vẽ lại sau mỗi thay đổi. Đang phát thì trôi dần để chỗ đang nghe nằm giữa khung
  useLayoutEffect(() => {
    const scroller = scrollerRef.current;
    if (playing) scroller.scrollLeft += (played - scroller.clientWidth / 2 - scroller.scrollLeft) * 0.2;
    draw();
  });

  useLayoutEffect(() => {
    const observer = new ResizeObserver(redraw);
    observer.observe(canvasRef.current);
    return () => observer.disconnect();
  }, []);

  const seek = (e) => {
    const x = e.clientX - e.currentTarget.getBoundingClientRect().left + e.currentTarget.scrollLeft;
    if (ready && x < width) seekBy((x / width) * duration - currentTime);
  };

  return (
    <div className="flex-1 min-w-0 h-11 -ml-1 pr-2 sm:pr-5 rounded-full flex items-center gap-2 sm:gap-3" style={{ background: `${ACCENT}1A` }}>
      <button
        type="button"
        onClick={playPause}
        disabled={!ready}
        aria-label={`${playing ? "Tạm dừng" : "Nghe lại"} ${name}`}
        className={`${WAVE_BTN} transition-all hover:brightness-110 disabled:cursor-not-allowed`}
        style={{ color: ACCENT }}
      >
        <span className={`${WAVE_ICON} ${broken ? "opacity-40" : ""}`} style={{ background: ACCENT }}>
          <Icon className={`w-4 h-4 ${playing ? "" : "ml-0.5"}`} fill="currentColor" />
        </span>
        {total > 0 && formatTime(currentTime || total)}
      </button>
      <div className="relative flex-1 min-w-0 h-9">
        <div ref={engineRef} className="absolute inset-0 invisible" aria-hidden="true" />
        <canvas ref={canvasRef} className={`absolute inset-0 w-full h-full ${broken ? "hidden" : ""}`} aria-hidden="true" />
        {/* Bấm vào sóng không lấy focus, để phím Space và Enter của trang vẫn dùng được */}
        <div
          ref={scrollerRef}
          tabIndex={-1}
          onMouseDown={(e) => e.preventDefault()}
          onClick={seek}
          onScroll={draw}
          className={`absolute inset-0 overflow-x-auto overflow-y-hidden overscroll-x-contain [scrollbar-width:none] ${ready ? "cursor-pointer" : ""}`}
        >
          <div className="h-full" style={{ width }} />
        </div>
        {broken && <span className="absolute inset-0 flex items-center text-meta" style={{ color: TEXT_BODY }}><span className="truncate">Không tải được bản ghi</span></span>}
      </div>
    </div>
  );
}
