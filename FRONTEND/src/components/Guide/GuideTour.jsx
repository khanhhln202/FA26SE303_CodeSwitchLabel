import { useEffect, useRef, useState } from "react";
import { BORDER_LIGHT, TEXT_BODY, TEXT_FAINT, TEXT_HEADING } from "../../constants/theme";

/**
 * Hướng dẫn từng bước ngay trên giao diện thật: tô sáng một phần tử (data-tour="...") và đặt thẻ giải thích cạnh nó.
 * Dùng cho lần đầu vào trang, hoặc khi người dùng bấm "Xem lại hướng dẫn từng bước".
 *
 * - steps: [{ target, title, text }] - target là giá trị data-tour của phần tử cần tô sáng
 * - onClose: gọi khi bấm "Bỏ qua", "Xong" hoặc nhấn Esc
 * Phần tử không tìm thấy (vd. trang chưa có câu) thì thẻ hiện giữa màn hình, không tô sáng.
 */
const CARD_W = 300;
const GAP = 14;

export default function GuideTour({ steps, onClose, accent }) {
  const [index, setIndex] = useState(0);
  const [rect, setRect] = useState(null);
  const nextRef = useRef(null);
  const step = steps[index];
  const last = index === steps.length - 1;

  // Đo lại vị trí phần tử khi đổi bước, cuộn hoặc đổi cỡ màn hình
  useEffect(() => {
    const el = document.querySelector(`[data-tour="${step.target}"]`);
    el?.scrollIntoView({ block: "nearest", behavior: "smooth" });
    const update = () => {
      const r = el?.getBoundingClientRect();
      setRect(r ? { top: r.top, left: r.left, width: r.width, height: r.height } : null);
    };
    const frame = requestAnimationFrame(update);
    const timer = setTimeout(update, 350); // sau khi cuộn mượt xong
    window.addEventListener("resize", update);
    window.addEventListener("scroll", update, true);
    nextRef.current?.focus();
    return () => {
      cancelAnimationFrame(frame);
      clearTimeout(timer);
      window.removeEventListener("resize", update);
      window.removeEventListener("scroll", update, true);
    };
  }, [step.target]);

  useEffect(() => {
    const onKey = (e) => {
      if (e.key === "Escape") onClose();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [onClose]);

  // Thẻ đặt dưới phần tử nếu đủ chỗ, không thì đặt phía trên; luôn nằm trong màn hình
  let cardStyle = { top: "50%", left: "50%", transform: "translate(-50%, -50%)" };
  if (rect) {
    const below = rect.top + rect.height + GAP + 190 < window.innerHeight;
    const left = Math.min(Math.max(12, rect.left), window.innerWidth - CARD_W - 12);
    cardStyle = below ? { top: rect.top + rect.height + GAP, left } : { bottom: window.innerHeight - rect.top + GAP, left };
  }

  return (
    <div className="fixed inset-0 z-[60]" role="dialog" aria-modal="true" aria-labelledby="guide-tour-title">
      {/* Lớp chặn bấm nhầm vào trang trong lúc xem hướng dẫn */}
      <div className="absolute inset-0" style={{ background: rect ? "transparent" : "rgba(16,17,20,0.35)" }} />
      {rect && (
        <div
          className="absolute rounded-2xl pointer-events-none transition-all duration-200"
          style={{
            top: rect.top - 6,
            left: rect.left - 6,
            width: rect.width + 12,
            height: rect.height + 12,
            boxShadow: `0 0 0 3px ${accent}, 0 0 0 9999px rgba(16,17,20,0.35)`,
          }}
        />
      )}
      <div
        className="absolute bg-white rounded-2xl p-4 text-left"
        style={{ ...cardStyle, width: CARD_W, maxWidth: "calc(100vw - 24px)", border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 16px 40px rgba(16,17,20,0.18)" }}
      >
        <p className="text-caption font-label tabular-nums" style={{ color: TEXT_FAINT }}>Bước {index + 1}/{steps.length}</p>
        <p id="guide-tour-title" className="mt-0.5 text-title font-label" style={{ color: TEXT_HEADING }}>{step.title}</p>
        <p className="mt-1 text-meta leading-5" style={{ color: TEXT_BODY }}>{step.text}</p>
        <div className="mt-4 flex items-center gap-2">
          <button type="button" onClick={onClose} className="h-9 px-3 rounded-xl text-meta font-label hover:bg-[#F7F5EF] transition-colors" style={{ color: TEXT_BODY }}>
            Bỏ qua
          </button>
          {index > 0 && (
            <button type="button" onClick={() => setIndex(index - 1)} className="ml-auto h-9 px-3 rounded-xl text-meta font-label border hover:bg-[#F7F5EF] transition-colors" style={{ color: TEXT_HEADING, borderColor: BORDER_LIGHT }}>
              Quay lại
            </button>
          )}
          <button
            ref={nextRef}
            type="button"
            onClick={() => (last ? onClose() : setIndex(index + 1))}
            className={`${index > 0 ? "" : "ml-auto"} h-9 px-4 rounded-xl text-meta font-label text-white transition-all hover:brightness-95 outline-none focus-visible:ring-2 focus-visible:ring-offset-2`}
            style={{ background: accent }}
          >
            {last ? "Xong" : "Tiếp"}
          </button>
        </div>
      </div>
    </div>
  );
}
