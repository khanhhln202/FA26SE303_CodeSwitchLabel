import { useEffect, useRef } from "react";
import { Volume2 } from "lucide-react";
import { SPEAKER_ACCENT as ACCENT, BORDER_LIGHT, TEXT_BODY, TEXT_FAINT, TEXT_HEADING } from "../../../constants/theme";
import { STATUS, isPending, matchesFilter, stripTags } from "./sentenceStatus";

const FILTERS = [
  { key: "all", label: "Tất cả" },
  { key: "pending", label: "Chưa ghi" },
  { key: "recorded", label: "Đã ghi" },
  { key: "reported", label: "Báo lỗi" },
];

/**
 * Danh sách câu luôn hiện bên cạnh: đọc được nội dung, thấy trạng thái, bấm là mở.
 * header = thông tin nhiệm vụ nằm trên cùng.
 * items = các câu đã qua bộ lọc (kèm vị trí i trong nhiệm vụ); disabled khi đang ghi âm để không mất bản đang ghi.
 */
export default function SentenceList({ header, scripts, items, index, drafts, filter, onFilter, onSelect, disabled, className = "" }) {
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
  }, [index, filter, scripts]);

  const countOf = (key) => scripts.filter((s) => matchesFilter(s, key)).length;

  return (
    <aside
      aria-label="Danh sách câu"
      className={`bg-white rounded-2xl flex flex-col overflow-hidden transition-opacity ${disabled ? "opacity-50" : ""} ${className}`}
      style={{ border: `1px solid ${BORDER_LIGHT}` }}
      inert={disabled}
    >
      {header}
      <div className="shrink-0 px-3 py-2 border-b" style={{ borderColor: BORDER_LIGHT }}>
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
          const hasDraft = isPending(s) && Boolean(draft?.cs || draft?.vi);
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
              <span className={`flex-1 min-w-0 truncate ${active ? "font-label" : ""}`} style={{ color: isPending(s) || active ? TEXT_HEADING : TEXT_BODY }}>
                {stripTags(s.csContent)}
              </span>
              {/* Câu Speaker tự đánh dấu cần xem lại phát âm */}
              {s.pronunciationFlagged && <Volume2 className="w-3.5 h-3.5 shrink-0" style={{ color: "#B7791F" }} aria-label="Đã đánh dấu phát âm" />}
              {hasDraft && <span className="shrink-0 text-caption font-label" style={{ color: ACCENT }}>{draftLabel}</span>}
            </button>
          );
        })}
      </div>
    </aside>
  );
}
