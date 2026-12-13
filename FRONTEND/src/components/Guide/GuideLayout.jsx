import { useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { ArrowLeft, ArrowRight, Check } from "lucide-react";
import { BORDER_LIGHT, SURFACE_PAGE, TEXT_BODY, TEXT_HEADING } from "../../constants/theme";
import { DONE_COLOR, DONE_SOLID } from "./GuideParts";

/**
 * Khung trang "Hướng dẫn" dùng chung (Speaker, Reviewer): danh sách mục bên trái, hình minh hoạ bên phải.
 * Người mới bấm "Tiếp" đi lần lượt, người cũ bấm thẳng mục cần xem. Nội dung tĩnh, không gọi API.
 *
 * guides: { [key]: { tab, action: {label, to}, steps: [{title, text, Scene}], tips: [...], tipsTitle? } }
 * accent: màu nhấn của vai trò (mục đang xem, nút Tiếp). Chỉ một hướng dẫn thì ẩn thanh chọn tab.
 */

const MAIN_BTN = "h-11 px-5 rounded-xl inline-flex items-center gap-2 text-body font-label text-white transition-all hover:brightness-95";

export default function GuideLayout({ guides, accent: ACCENT }) {
  const [guideKey, setGuideKey] = useState(() => Object.keys(guides)[0]);
  const [index, setIndex] = useState(0);

  const guide = guides[guideKey];
  const items = [...guide.steps, ...guide.tips];
  const item = items[index];
  const next = items[index + 1];

  // Màn hình nhỏ, danh sách vuốt ngang: giữ mục đang xem trong tầm nhìn
  const listRef = useRef(null);
  useEffect(() => {
    const list = listRef.current;
    const active = list?.querySelector("[aria-current]");
    if (active) list.scrollLeft = active.offsetLeft - (list.clientWidth - active.offsetWidth) / 2;
  }, [guideKey, index]);

  const open = (key, i) => {
    setGuideKey(key);
    setIndex(i);
  };

  const renderItem = (entry, i) => {
    const active = i === index;
    // Tick theo vị trí: mục nằm trước mục đang xem là đã qua; quay lại thì các mục phía sau bỏ tick
    const done = i < index;
    return (
      <button
        key={entry.title}
        type="button"
        onClick={() => open(guideKey, i)}
        aria-current={active || undefined}
        className={`shrink-0 lg:w-full h-10 px-2.5 rounded-lg flex items-center gap-2.5 text-left text-body whitespace-nowrap transition-colors outline-none focus-visible:ring-2 focus-visible:ring-[#3563C9] ${active ? "font-label" : "hover:bg-[#F7F5EF]"}`}
        style={active ? { background: `${ACCENT}14`, color: ACCENT } : { color: TEXT_HEADING }}
      >
        <span
          className="w-5 h-5 shrink-0 rounded-full inline-flex items-center justify-center text-caption font-label tabular-nums"
          style={done ? { background: DONE_SOLID, color: "#FFFFFF" } : { border: `1.5px solid ${active ? ACCENT : "#C7C4B8"}` }}
        >
          {done ? <Check className="w-3 h-3" strokeWidth={3.5} aria-label="Đã qua" /> : i < guide.steps.length && i + 1}
        </span>
        {entry.title}
      </button>
    );
  };

  const groupTitle = "hidden lg:block px-2.5 pt-3 pb-1.5 text-meta font-label";

  return (
    <div className="text-left max-w-6xl mx-auto font-sans flex flex-col lg:flex-row gap-3 lg:h-full">
      <nav aria-label="Mục hướng dẫn" className="lg:w-[260px] shrink-0 bg-white rounded-2xl flex flex-col overflow-hidden" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
        {Object.keys(guides).length > 1 && (
        <div className="shrink-0 m-3 p-1 rounded-xl flex" style={{ background: SURFACE_PAGE }}>
          {Object.entries(guides).map(([key, g]) => {
            const active = key === guideKey;
            return (
              <button
                key={key}
                type="button"
                aria-pressed={active}
                onClick={() => !active && open(key, 0)}
                className="flex-1 h-8 rounded-lg text-ui font-label whitespace-nowrap transition-colors"
                style={active ? { background: "#FFFFFF", color: DONE_COLOR, boxShadow: "0 1px 3px rgba(16,17,20,0.08)" } : { color: TEXT_BODY }}
              >
                {g.tab}
              </button>
            );
          })}
        </div>
        )}
        {/* Màn hình nhỏ: danh sách thành một hàng vuốt ngang để hình minh hoạ vẫn ở ngay trên */}
        <div ref={listRef} className={`relative flex-1 min-h-0 px-3 pb-3 ${Object.keys(guides).length > 1 ? "" : "pt-1"} flex lg:flex-col gap-0.5 overflow-auto`}>
          <p className={groupTitle} style={{ color: TEXT_BODY }}>Các bước</p>
          {guide.steps.map(renderItem)}
          <p className={groupTitle} style={{ color: TEXT_BODY }}>{guide.tipsTitle ?? "Để được duyệt"}</p>
          {guide.tips.map((entry, i) => renderItem(entry, guide.steps.length + i))}
        </div>
      </nav>

      <section
        aria-labelledby="guide-title"
        className="flex-1 min-w-0 min-h-0 bg-white rounded-2xl flex flex-col overflow-hidden"
        style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 6px 20px rgba(16,17,20,0.05)" }}
      >
        <div className="shrink-0 px-5 sm:px-7 pt-6" aria-live="polite">
          <h1 id="guide-title" className="text-[24px] leading-8 font-label" style={{ color: TEXT_HEADING }}>{item.title}</h1>
          <p className="mt-1 text-title" style={{ color: TEXT_BODY }}>{item.text}</p>
        </div>

        {/* m-auto thay cho justify-center: màn hình thấp vẫn cuộn được tới đầu hình */}
        <div key={`${guideKey}-${index}`} className="flex-1 min-h-0 overflow-y-auto px-5 sm:px-7 py-6 flex">
          <div className="m-auto w-full flex justify-center"><item.Scene /></div>
        </div>

        <div className="shrink-0 px-5 sm:px-7 py-4 flex items-center justify-between gap-3 border-t" style={{ borderColor: BORDER_LIGHT }}>
          <button
            type="button"
            onClick={() => open(guideKey, index - 1)}
            className={`h-11 px-3 -ml-3 rounded-xl inline-flex items-center gap-2 text-body font-label transition-colors hover:bg-[#F7F5EF] ${index === 0 ? "invisible" : ""}`}
            style={{ color: TEXT_BODY }}
          >
            <ArrowLeft className="w-4 h-4" /> Quay lại
          </button>
          {next ? (
            <button type="button" onClick={() => open(guideKey, index + 1)} className={MAIN_BTN} style={{ background: ACCENT }}>
              Tiếp: {next.title} <ArrowRight className="w-4 h-4" />
            </button>
          ) : (
            <Link to={guide.action.to} className={MAIN_BTN} style={{ background: DONE_SOLID }}>
              {guide.action.label} <ArrowRight className="w-4 h-4" />
            </Link>
          )}
        </div>
      </section>
    </div>
  );
}
