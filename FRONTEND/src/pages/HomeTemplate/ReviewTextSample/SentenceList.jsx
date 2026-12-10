import { useEffect, useRef } from "react";
import { Search } from "lucide-react";
import { SPEAKER_ACCENT as ACCENT, BORDER_LIGHT, SURFACE_PAGE, TEXT_BODY, TEXT_FAINT, TEXT_HEADING } from "../../../constants/theme";
import { STATUS, stripTags } from "./sentenceStatus";

const FILTERS = [
  { key: "pending", label: "Chưa ghi" },
  { key: "recorded", label: "Đã ghi" },
  { key: "reported", label: "Báo lỗi" },
  { key: "all", label: "Tất cả" },
];

/**
 * Danh sách câu luôn hiện bên cạnh: đọc được nội dung, thấy trạng thái, bấm là mở.
 * items = các câu đã qua bộ lọc (kèm vị trí i trong nhiệm vụ); disabled khi đang ghi âm để không mất bản đang ghi.
 */
export default function SentenceList({ scripts, items, index, drafts, filter, onFilter, query, onQuery, onSelect, disabled, className = "" }) {
  const scrollRef = useRef(null);
  const activeRef = useRef(null);

  // Giữ câu đang mở trong tầm nhìn; chỉ cuộn khung danh sách, không cuộn cả trang
  useEffect(() => {
    const box = scrollRef.current;
    const row = activeRef.current;
    if (!box || !row) return;
    const top = row.offsetTop;
    const outside = top < box.scrollTop || top + row.offsetHeight > box.scrollTop + box.clientHeight;
    if (outside) box.scrollTop = top - box.clientHeight / 3;
  }, [index, filter, query, scripts]);

  const countOf = (key) => (key === "all" ? scripts.length : scripts.filter((s) => s.status === key).length);

  return (
    <aside
      aria-label="Danh sách câu"
      className={`bg-white rounded-2xl flex flex-col overflow-hidden transition-opacity ${disabled ? "opacity-50" : ""} ${className}`}
      style={{ border: `1px solid ${BORDER_LIGHT}` }}
      inert={disabled}
    >
      <div className="shrink-0 p-3 pb-2 space-y-2 border-b" style={{ borderColor: BORDER_LIGHT }}>
        <label className="h-9 px-3 rounded-xl flex items-center gap-2" style={{ background: SURFACE_PAGE, border: `1px solid ${BORDER_LIGHT}` }}>
          <Search className="w-4 h-4 shrink-0" style={{ color: TEXT_FAINT }} />
          <input
            value={query}
            onChange={(e) => onQuery(e.target.value)}
            onKeyDown={(e) => {
              if (e.key !== "Enter" || items.length === 0) return;
              e.preventDefault(); // mở câu sẽ chuyển con trỏ sang nút ghi, không chặn thì Enter bấm luôn nút đó
              onSelect(items[0].i);
            }}
            placeholder="Tìm số câu hoặc nội dung"
            aria-label="Tìm câu"
            className="flex-1 min-w-0 bg-transparent outline-none text-ui"
            style={{ color: TEXT_HEADING }}
          />
        </label>
        <div className="flex gap-0.5">
          {FILTERS.map((f) => {
            const active = filter === f.key;
            return (
              <button
                key={f.key}
                type="button"
                aria-pressed={active}
                onClick={() => onFilter(f.key)}
                className="flex-auto h-7 px-1.5 rounded-lg text-caption font-label whitespace-nowrap tabular-nums transition-colors hover:bg-[#F7F5EF]"
                style={active ? { color: ACCENT, background: `${ACCENT}14` } : { color: TEXT_BODY }}
              >
                {`${f.label} ${countOf(f.key)}`}
              </button>
            );
          })}
        </div>
      </div>

      <div ref={scrollRef} className="relative flex-1 min-h-0 overflow-y-auto p-1.5">
        {items.length === 0 && <p className="py-10 text-center text-meta" style={{ color: TEXT_BODY }}>Không có câu nào.</p>}
        {items.map((s) => {
          const st = STATUS[s.status];
          const active = s.i === index;
          const draft = drafts[s.scriptId];
          const hasDraft = s.status === "pending" && Boolean(draft?.cs || draft?.vi);
          const draftLabel = draft?.cs && draft?.vi ? "Chưa gửi" : "Ghi dở";
          return (
            <button
              key={s.scriptId}
              ref={active ? activeRef : null}
              type="button"
              onClick={() => onSelect(s.i)}
              aria-current={active || undefined}
              aria-label={`Câu ${s.i + 1}, ${hasDraft ? draftLabel.toLowerCase() : st.label.toLowerCase()}: ${s.viPlain}`}
              title={s.viPlain}
              className={`w-full h-9 px-2.5 rounded-lg flex items-center gap-2 text-left text-ui transition-colors ${active ? "" : "hover:bg-[#F7F5EF]"}`}
              style={active ? { background: `${ACCENT}14` } : undefined}
            >
              <span
                className="w-4 h-4 shrink-0 rounded-full inline-flex items-center justify-center text-white"
                style={st.Icon ? { background: st.solid } : { border: `1.5px ${hasDraft ? "dashed" : "solid"} ${active || hasDraft ? ACCENT : "#C7C4B8"}` }}
              >
                {st.Icon && <st.Icon className="w-2.5 h-2.5" strokeWidth={3.5} />}
              </span>
              <span className="w-7 shrink-0 text-right text-meta tabular-nums" style={{ color: active ? ACCENT : TEXT_FAINT }}>{s.i + 1}</span>
              {/* Một dòng, một màu chữ để lướt nhanh; từ tiếng Anh chỉ tô màu ở câu đang đọc */}
              <span className={`flex-1 min-w-0 truncate ${active ? "font-label" : ""}`} style={{ color: s.status === "pending" || active ? TEXT_HEADING : TEXT_BODY }}>
                {stripTags(s.csContent)}
              </span>
              {hasDraft && <span className="shrink-0 text-caption font-label" style={{ color: ACCENT }}>{draftLabel}</span>}
            </button>
          );
        })}
      </div>
    </aside>
  );
}
