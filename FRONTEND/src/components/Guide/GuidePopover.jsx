import { useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { ArrowRight, BookOpen, CircleHelp, Route, X } from "lucide-react";
import { BORDER_LIGHT, TEXT_BODY, TEXT_HEADING } from "../../constants/theme";

/**
 * Nút trợ giúp + bảng nổi neo ngay dưới nút: vài lưu ý ngắn, xem lại hướng dẫn từng bước, link trang hướng dẫn đầy đủ.
 * Bảng nổi đè lên trang chứ không chiếm cột, nên khung làm việc giữ nguyên chiều rộng.
 * Đóng khi bấm ra ngoài, nhấn Esc hoặc bấm lại nút.
 *
 * - label: chữ trên nút ("Cách ghi", "Cách duyệt")
 * - title + items [{ Icon, text, title?, color? }]: danh sách lưu ý (có title thì hiện đậm ở dòng trên)
 * - onTour: mở lại hướng dẫn từng bước (không truyền thì ẩn dòng này)
 * - guideTo: link trang hướng dẫn đầy đủ
 * - buttonClassName / buttonStyle(open): để nút trông giống các nút khác của trang
 */
export default function GuidePopover({ label, title, items, onTour, guideTo, accent, buttonClassName = "", buttonStyle, tourId }) {
  const [open, setOpen] = useState(false);
  const rootRef = useRef(null);

  useEffect(() => {
    if (!open) return undefined;
    const onDown = (e) => {
      if (!rootRef.current?.contains(e.target)) setOpen(false);
    };
    const onKey = (e) => {
      if (e.key === "Escape") setOpen(false);
    };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onKey);
    };
  }, [open]);

  return (
    <div ref={rootRef} className="relative shrink-0">
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        aria-expanded={open}
        aria-haspopup="dialog"
        data-tour={tourId}
        className={buttonClassName}
        style={buttonStyle?.(open)}
      >
        <CircleHelp className="w-4 h-4" /> {label}
      </button>

      {open && (
        <div
          role="dialog"
          aria-label={title}
          className="absolute right-0 top-full mt-2 z-40 w-[300px] max-w-[calc(100vw-2rem)] bg-white rounded-2xl text-left"
          style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 16px 40px rgba(16,17,20,0.14)" }}
        >
          <div className="pl-4 pr-2 pt-3 pb-1 flex items-center justify-between">
            <p className="text-ui font-label" style={{ color: TEXT_HEADING }}>{title}</p>
            <button type="button" onClick={() => setOpen(false)} aria-label="Đóng" className="w-7 h-7 rounded-full inline-flex items-center justify-center hover:bg-[#F0EEE6] transition-colors">
              <X className="w-4 h-4" style={{ color: TEXT_BODY }} />
            </button>
          </div>
          <ul className="px-4 pb-3 flex flex-col gap-2.5">
            {items.map(({ Icon, title: heading, text, color }) => (
              <li key={text} className="flex items-start gap-2.5 text-meta leading-5" style={{ color: TEXT_HEADING }}>
                <Icon className="w-4 h-4 mt-0.5 shrink-0" style={{ color: color ?? accent }} aria-hidden="true" />
                {heading ? (
                  <span className="min-w-0">
                    <span className="block font-label">{heading}</span>
                    <span style={{ color: TEXT_BODY }}>{text}</span>
                  </span>
                ) : text}
              </li>
            ))}
          </ul>
          <div className="px-2 py-2 border-t flex flex-col" style={{ borderColor: BORDER_LIGHT }}>
            {onTour && (
              <button
                type="button"
                onClick={() => { setOpen(false); onTour(); }}
                className="h-9 px-2 rounded-lg inline-flex items-center gap-2 text-meta font-label hover:bg-[#F7F5EF] transition-colors"
                style={{ color: accent }}
              >
                <Route className="w-4 h-4" /> Xem lại hướng dẫn từng bước
              </button>
            )}
            <Link to={guideTo} className="h-9 px-2 rounded-lg inline-flex items-center gap-2 text-meta font-label hover:bg-[#F7F5EF] transition-colors" style={{ color: TEXT_BODY }}>
              <BookOpen className="w-4 h-4" /> Hướng dẫn có hình minh hoạ <ArrowRight className="w-3.5 h-3.5 ml-auto" />
            </Link>
          </div>
        </div>
      )}
    </div>
  );
}
