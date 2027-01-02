import { SPEAKER_ACCENT as ACCENT } from "../../../constants/theme";

/**
 * Sóng theo thang cố định, dùng chung cho lúc ghi và lúc nghe lại: một cột luôn là 80ms, rộng 3px, cao theo âm lượng.
 * Nói ít thì sóng ngắn, nói dài quá khung thì sóng trôi tiếp. Cột đã vẽ không co giãn, kể cả khi bấm dừng.
 */
const BAR_MS = 80;
const BAR = 3;
const GAP = 2;
const STEP = BAR + GAP;
const WAVE_HEIGHT = 36;
const LOUD = 0.6; // đỉnh âm lượng (0..1) vẽ cao hết khung
const FADE = 32; // mép khung còn sóng khuất thì mờ dần trong chừng này px

// Nút bên trái sóng: lúc ghi và lúc nghe lại cùng cỡ, để bấm dừng thì sóng đứng yên
export const WAVE_BTN = "shrink-0 w-22 sm:w-25 h-11 pl-1 rounded-full inline-flex items-center gap-2 sm:gap-2.5 text-ui font-label tabular-nums";
export const WAVE_ICON = "shrink-0 w-9 h-9 rounded-full inline-flex items-center justify-center text-white";

/** Băng chấm lúc chờ ghi. */
export const DOT_TRACK = {
  height: BAR,
  background: `radial-gradient(circle at ${BAR / 2}px, ${ACCENT}59 1.4px, transparent 1.6px) 0 0 / ${STEP}px ${BAR}px`,
};

/** Độ dài (giây) và bề rộng (px) của đoạn sóng. */
export const secondsOf = (peaks) => (peaks.length * BAR_MS) / 1000;
export const widthOf = (peaks) => peaks.length * STEP;

const peakOf = (samples, from, to) => {
  let max = 0;
  for (let i = Math.max(0, Math.floor(from)); i < to; i++) max = Math.max(max, Math.abs(samples[i]));
  return max;
};

/** Các cột của một file âm thanh đã giải mã. */
export const peaksOfFile = (samples, sampleRate) => {
  const size = (sampleRate * BAR_MS) / 1000;
  return Array.from({ length: Math.ceil(samples.length / size) }, (_, i) => peakOf(samples, i * size, Math.min(samples.length, (i + 1) * size)));
};

/**
 * Đo âm lượng khi đang ghi, gọi read() mỗi khung hình. Đủ 80ms thì chốt một cột vào peaks, chốt rồi không tính lại.
 * - position: số cột tính tới lúc này, số lẻ để sóng trôi mượt.
 * - missed: có đoạn không đo kịp (vd. chuyển sang tab khác).
 * - stopped: đặt true lúc bấm dừng, sóng đứng yên từ đó.
 */
export function createMeter(analyser) {
  const samples = new Float32Array(analyser.fftSize); // mẫu cuối cùng là âm thanh của lúc này
  const perMs = analyser.context.sampleRate / 1000;
  const startedAt = performance.now();
  let readAt = startedAt;
  let current = 0;
  const meter = {
    peaks: [],
    position: 0,
    missed: false,
    stopped: false,
    read() {
      if (meter.stopped) return;
      const now = performance.now();
      analyser.getFloatTimeDomainData(samples);
      if ((now - readAt) * perMs > samples.length) meter.missed = true;
      while (readAt < now) {
        const barEnd = startedAt + (meter.peaks.length + 1) * BAR_MS;
        const until = Math.min(now, barEnd);
        current = Math.max(current, peakOf(samples, samples.length - (now - readAt) * perMs, samples.length - (now - until) * perMs));
        readAt = until;
        if (until === barEnd) {
          meter.peaks.push(current);
          current = 0;
        }
      }
      meter.position = (now - startedAt) / BAR_MS;
    },
  };
  return meter;
}

// Lấy căn bậc hai để tiếng nhỏ vẫn thấy rõ bên cạnh tiếng to
const heightOf = (peak) => Math.max(BAR, Math.min(1, Math.sqrt(peak / LOUD)) * WAVE_HEIGHT);

// Trình duyệt cũ chưa có roundRect thì vẽ cột vuông
const addBar = (ctx, x, height) => (ctx.roundRect ?? ctx.rect).call(ctx, x, (WAVE_HEIGHT - height) / 2, BAR, height, BAR / 2);

/**
 * Vẽ phần sóng đang nhìn thấy, chỗ khung chưa có sóng là chấm mờ.
 * - scroll: sóng đã trôi bao nhiêu px. played: đã nghe tới px nào, phần đó tô playedColor.
 */
export function drawWave(canvas, peaks, { scroll = 0, played = 0, color, playedColor = color }) {
  const ratio = window.devicePixelRatio;
  const width = canvas.clientWidth;
  const size = [Math.round(width * ratio), Math.round(WAVE_HEIGHT * ratio)];
  if (canvas.width !== size[0] || canvas.height !== size[1]) [canvas.width, canvas.height] = size;
  const ctx = canvas.getContext("2d");
  ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  ctx.clearRect(0, 0, width, WAVE_HEIGHT);

  const fillBars = (from, to, left, right, style) => {
    if (right <= left) return;
    ctx.save();
    ctx.beginPath();
    ctx.rect(left, 0, right - left, WAVE_HEIGHT);
    ctx.clip();
    ctx.fillStyle = style;
    ctx.beginPath();
    for (let i = Math.max(from, Math.floor((scroll + left) / STEP)); i < to && i * STEP < scroll + right; i++) {
      addBar(ctx, Math.round((i * STEP - scroll) * ratio) / ratio, heightOf(peaks[i] ?? 0)); // khớp điểm ảnh để cột sắc nét
    }
    ctx.fill();
    ctx.restore();
  };
  const heard = Math.min(width, Math.max(0, played - scroll));
  fillBars(0, peaks.length, 0, heard, playedColor);
  fillBars(0, peaks.length, heard, width, color);
  fillBars(peaks.length, Math.floor((scroll + width + GAP) / STEP), 0, width, `${color}59`);

  const fadeEdge = (hidden, edge, inner) => {
    if (hidden <= STEP) return;
    const shade = ctx.createLinearGradient(edge, 0, inner, 0);
    shade.addColorStop(0, `rgba(0,0,0,${Math.min(1, hidden / FADE)})`);
    shade.addColorStop(1, "rgba(0,0,0,0)");
    ctx.fillStyle = shade;
    ctx.fillRect(Math.min(edge, inner), 0, FADE, WAVE_HEIGHT);
  };
  ctx.globalCompositeOperation = "destination-out";
  fadeEdge(scroll, 0, FADE);
  fadeEdge(widthOf(peaks) - scroll - width, width, width - FADE);
  ctx.globalCompositeOperation = "source-over";
}

/** Lúc ghi: sóng dài dần từ trái sang phải, đầy khung thì trôi tiếp, cột mới vào từ mép phải. Khớp điểm ảnh để bấm dừng không nhích. */
export const liveScroll = (position, width) => {
  const ratio = window.devicePixelRatio;
  return Math.max(0, Math.round(((position - 1) * STEP - width) * ratio) / ratio);
};

export function drawLive(canvas, meter, color) {
  meter.read();
  drawWave(canvas, meter.peaks, { scroll: liveScroll(meter.position, canvas.clientWidth), color });
}
