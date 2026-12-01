/**
 * TRANG MẪU (chỉ để xem thiết kế, không gọi API): Duyệt hội thoại với 451 câu
 * - Mỗi câu có trạng thái đã duyệt; câu đã xong thu gọn 1 dòng
 * - Thanh tiến độ + bản đồ nhỏ cả video (bấm để nhảy) + bộ lọc
 * - Quay lại trang -> thông báo "Bạn dừng ở câu N" + nút Tiếp tục
 * Tiến độ mẫu lưu trong trình duyệt (localStorage) - bản thật cần API lưu trạng thái từng câu.
 */
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ArrowRight, Check, CheckCircle2, ExternalLink, History, Pause, Pencil, Play, RotateCcw, Trash2 } from "lucide-react";
import { toast } from "sonner";
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT } from "../../../../constants/theme";

const DEMO_KEY = "csl_demo_source_video_progress";
const TOTAL = 451;
const SEED_DONE = 128; // trạng thái mẫu ban đầu: đã duyệt 128 câu hôm qua

const FIRST = [
  "Nvidia, cái tên được coi là trùm cuối của cuộc cách mạng trí tuệ nhân tạo cho toàn nhân loại. Tháng 10 năm 2025, giá trị công ty vượt 4.000 tỷ đô.",
  "Nvidia từ một hãng chip đồ hoạ trong ngành game trở thành tập đoàn giá trị lớn nhất hành tinh trong lịch sử.",
  "Nếu thế kỷ 20 là thời đại của công nghiệp hoá, thì thế kỷ 21 là thời đại của sức mạnh tính toán.",
  "Hãy subscribe cho kênh để không bỏ lỡ những video hấp dẫn.",
  "Chào mừng các bạn đến với kênh COLAB. Mình là Trang, là doanh nhân thử nghiệm.",
  "Gần đây, COLAB có đưa ra một vài số liệu về phóng sự và đã nhận được rất nhiều sự ủng hộ.",
];
const POOL = [
  "Bước ngoặt bắt đầu khi GPU nhờ vào phần mềm CUDA biến sức mạnh xử lý song song thành nền tảng cho AI.",
  "Từ AlexNet năm 2012 đến làn sóng AI tạo sinh, cả hệ sinh thái đều xoay quanh chip của Nvidia.",
  "Vậy lợi thế thực sự của Nvidia nằm ở đâu, và liệu đối thủ có bắt kịp được không?",
  "AMD đã ra mắt dòng MI300 với hiệu năng rất ấn tượng trong các bài benchmark.",
  "Google thì tự làm chip TPU riêng để phục vụ cho các mô hình của họ.",
  "Nhưng phần mềm mới là thứ tạo nên cái hào kinh tế thật sự của Nvidia.",
  "Các nhà phát triển đã quen với CUDA suốt hơn mười lăm năm qua.",
  "Chuyển sang một nền tảng khác tốn rất nhiều chi phí và thời gian.",
  "Đó là lý do tại sao các data center vẫn tiếp tục đặt hàng với số lượng khổng lồ.",
  "Và đừng quên đăng ký kênh để theo dõi các phân tích về dòng chảy công nghệ mỗi tuần.",
];

const fmt = (sec) => {
  const m = Math.floor(sec / 60);
  const s = (sec - m * 60).toFixed(1).padStart(4, "0");
  return `${String(m).padStart(2, "0")}:${s}`;
};

// 451 câu mẫu, mốc thời gian nối tiếp nhau (~57 phút)
function buildRows() {
  let t = 0;
  return Array.from({ length: TOTAL }, (_, i) => {
    const text = FIRST[i] ?? POOL[(i * 7) % POOL.length];
    const len = 4 + ((i * 13) % 9) + text.length / 40;
    const row = { id: i + 1, start: fmt(t), end: fmt(t + len), text };
    t += len + 0.4;
    return row;
  });
}
const ORIGINAL = buildRows();

const seedState = () => ({
  done: Array.from({ length: SEED_DONE }, (_, i) => i + 1),
  edits: {
    41: { text: "Nvidia không chỉ bán GPU mà còn bán cả hệ sinh thái CUDA đi kèm." },
    78: { end: "18:42.0" },
    127: { text: "Và đó là lý do tại sao các đối thủ rất khó bắt kịp Nvidia." },
  },
  deleted: [],
  lastId: SEED_DONE,
  savedAt: Date.now() - 13 * 3600 * 1000,
});

const load = () => {
  try {
    return JSON.parse(localStorage.getItem(DEMO_KEY) || "null") ?? seedState();
  } catch {
    return seedState();
  }
};
const persist = (value) => {
  try {
    localStorage.setItem(DEMO_KEY, JSON.stringify(value));
  } catch {
    /* bộ nhớ trình duyệt bị chặn -> bỏ qua */
  }
};

const whenText = (ts) => {
  const d = new Date(ts);
  const time = d.toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit" });
  const today = new Date();
  const yesterday = new Date(Date.now() - 86400000);
  if (d.toDateString() === today.toDateString()) return `${time} hôm nay`;
  if (d.toDateString() === yesterday.toDateString()) return `${time} hôm qua`;
  return `${time} ${d.toLocaleDateString("vi-VN")}`;
};

function AutoTextarea({ value, className = "", ...props }) {
  const ref = useRef(null);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    el.style.height = "auto";
    el.style.height = `${el.scrollHeight + 2}px`;
  }, [value]);
  return <textarea ref={ref} value={value} rows={1} className={`overflow-hidden resize-none ${className}`} {...props} />;
}

const FILTERS = [
  { key: "all", label: "Tất cả" },
  { key: "todo", label: "Chưa duyệt" },
  { key: "edited", label: "Đã sửa" },
];
const MAP_BUCKETS = 90;

export default function ReviewSourceVideoDemo() {
  const [state, setState] = useState(load);
  const [activeId, setActiveId] = useState(null);
  const [filter, setFilter] = useState("all");
  const [showResume, setShowResume] = useState(() => load().lastId > 0 && load().done.length < TOTAL);
  const [playingId, setPlayingId] = useState(null);
  const rowRefs = useRef({});

  useEffect(() => persist(state), [state]);

  // Phát mẫu: giả lập nghe 2 giây rồi dừng
  useEffect(() => {
    if (!playingId) return undefined;
    const t = setTimeout(() => setPlayingId(null), 2000);
    return () => clearTimeout(t);
  }, [playingId]);

  const doneSet = useMemo(() => new Set(state.done), [state.done]);
  const deletedSet = useMemo(() => new Set(state.deleted), [state.deleted]);
  const rows = useMemo(
    () => ORIGINAL.filter((r) => !deletedSet.has(r.id)).map((r) => ({ ...r, ...state.edits[r.id] })),
    [state.edits, deletedSet],
  );
  const isEdited = (id) => Boolean(state.edits[id]);
  const doneCount = rows.filter((r) => doneSet.has(r.id)).length;
  const editedCount = rows.filter((r) => isEdited(r.id)).length;
  const todoCount = rows.length - doneCount;
  const firstTodo = rows.find((r) => !doneSet.has(r.id));
  const percent = rows.length ? Math.round((doneCount / rows.length) * 100) : 0;

  const visible = rows.filter((r) =>
    filter === "todo" ? !doneSet.has(r.id) || r.id === activeId : filter === "edited" ? isEdited(r.id) : true,
  );

  const touch = (patch) => setState((s) => ({ ...s, ...patch(s), savedAt: Date.now() }));

  const openRow = (id) => {
    setActiveId(id);
    setShowResume(false);
    requestAnimationFrame(() => rowRefs.current[id]?.scrollIntoView({ behavior: "smooth", block: "center" }));
  };

  const editRow = (id, patch) =>
    touch((s) => {
      const base = ORIGINAL.find((r) => r.id === id);
      const next = { ...s.edits[id], ...patch };
      Object.keys(next).forEach((k) => next[k] === base[k] && delete next[k]);
      const edits = { ...s.edits };
      if (Object.keys(next).length) edits[id] = next;
      else delete edits[id];
      return { edits };
    });

  const markDone = (id) => {
    touch((s) => ({ done: s.done.includes(id) ? s.done : [...s.done, id], lastId: id }));
    const idx = rows.findIndex((r) => r.id === id);
    const next = rows.slice(idx + 1).find((r) => !doneSet.has(r.id));
    if (next) {
      openRow(next.id);
      setPlayingId(next.id);
    } else setActiveId(null);
  };

  const undoDone = (id) => touch((s) => ({ done: s.done.filter((d) => d !== id) }));

  const removeRow = (id) => {
    touch((s) => ({ deleted: [...s.deleted, id], done: s.done.filter((d) => d !== id) }));
    const idx = rows.findIndex((r) => r.id === id);
    const next = rows[idx + 1];
    setActiveId(next ? next.id : null);
  };

  const resetDemo = () => {
    const fresh = seedState();
    setState(fresh);
    setActiveId(null);
    setFilter("all");
    setShowResume(true);
    window.scrollTo({ top: 0, behavior: "smooth" });
  };

  // Bản đồ nhỏ: chia các câu thành MAP_BUCKETS ô
  const buckets = useMemo(() => {
    const size = Math.ceil(rows.length / MAP_BUCKETS);
    return Array.from({ length: Math.ceil(rows.length / size) }, (_, b) => {
      const part = rows.slice(b * size, (b + 1) * size);
      const done = part.filter((r) => doneSet.has(r.id)).length;
      return {
        first: part[0],
        last: part[part.length - 1],
        edited: part.some((r) => isEdited(r.id)),
        active: part.some((r) => r.id === activeId),
        state: done === part.length ? "done" : done > 0 ? "partial" : "todo",
      };
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [rows, doneSet, activeId]);

  const lastRow = ORIGINAL.find((r) => r.id === state.lastId);

  return (
    <div className="max-w-6xl mx-auto flex flex-col gap-4 pb-4">
      <div className="flex items-center gap-2 px-3 py-2 rounded-xl border border-dashed border-[#E0C27A] bg-[#FFF8E6] type-meta text-[#8A6100]">
        Trang mẫu - dữ liệu giả, không gọi API. Tiến độ lưu trong trình duyệt.
        <button type="button" onClick={resetDemo} className="ml-auto inline-flex items-center gap-1 font-emphasis hover:underline cursor-pointer">
          <RotateCcw className="w-3.5 h-3.5" /> Đặt lại mẫu
        </button>
      </div>

      {/* Video */}
      <section className="bg-white rounded-2xl border border-[#E5E2D8] shadow-[0_1px_3px_rgba(16,17,20,0.04)] p-4">
        <div className="flex flex-wrap items-start justify-between gap-2 mb-3">
          <div className="min-w-0">
            <p className="type-label text-[#16171C]">Giải Mã Đế Chế NVIDIA: Kẻ Kiến Tạo Kỷ Nguyên AI</p>
            <p className="type-meta text-[#9A9CA3]">57:50 · {rows.length} câu</p>
          </div>
          <span className="type-meta inline-flex items-center gap-1" style={{ color: ACCENT }}>
            Mở trên YouTube <ExternalLink className="w-3.5 h-3.5" />
          </span>
        </div>
        <div className="h-12 rounded-full bg-[#F7F5EF] flex items-center gap-3 px-4 type-meta text-[#6E7078]">
          <Play className="w-4 h-4 text-[#16171C]" /> 0:00 / 57:50
          <span className="flex-1 h-1 rounded-full bg-[#E5E2D8]" />
        </div>
      </section>

      {/* Tiếp tục từ lần trước */}
      {showResume && firstTodo && (
        <div className="flex flex-wrap items-center gap-3 px-4 py-3 rounded-2xl border border-[#BFE3CC] bg-[#EDF7F0]">
          <span className="w-9 h-9 rounded-full bg-white flex items-center justify-center shrink-0">
            <History className="w-4.5 h-4.5" style={{ color: ACCENT }} />
          </span>
          <div className="flex-1 min-w-0">
            <p className="type-label text-[#1F5C3F]">
              Bạn dừng ở câu {lastRow?.id ?? 0} lúc {whenText(state.savedAt)}
            </p>
            <p className="type-meta text-[#3F7A5A]">
              Đã duyệt {doneCount}/{rows.length} câu · còn {todoCount} câu
            </p>
          </div>
          <button
            type="button"
            onClick={() => openRow(firstTodo.id)}
            className="h-10 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 cursor-pointer"
            style={{ background: ACCENT }}
          >
            Tiếp tục từ câu {firstTodo.id} <ArrowRight className="w-4 h-4" />
          </button>
        </div>
      )}

      {/* Danh sách câu */}
      <section className="bg-white rounded-2xl border border-[#E5E2D8] shadow-[0_1px_3px_rgba(16,17,20,0.04)]">
        {/* Đầu danh sách dính trên cùng khi cuộn */}
        <div className="sticky -top-4 sm:-top-6 lg:-top-8 z-10 bg-white rounded-t-2xl border-b border-[#F0EEE6] px-4 pt-3 pb-2.5">
          <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
            <p className="type-label text-[#16171C]">Danh sách câu</p>
            <p className="type-meta text-[#6E7078] tabular-nums">
              <span className="font-emphasis text-[#16171C]">{doneCount}</span>/{rows.length} đã duyệt · {percent}%
            </p>
            <div className="ml-auto flex items-center gap-1.5" role="tablist" aria-label="Lọc câu">
              {FILTERS.map((f) => {
                const count = f.key === "all" ? rows.length : f.key === "todo" ? todoCount : editedCount;
                const on = filter === f.key;
                return (
                  <button
                    key={f.key}
                    type="button"
                    role="tab"
                    aria-selected={on}
                    onClick={() => setFilter(f.key)}
                    className={`h-7 px-3 rounded-full border type-caption cursor-pointer tabular-nums ${
                      on ? "border-[#BFE3CC] bg-[#EDF7F0] text-[#1F5C3F]" : "border-[#E5E2D8] text-[#6E7078] hover:bg-[#F7F5EF]"
                    }`}
                  >
                    {f.label} {count}
                  </button>
                );
              })}
            </div>
          </div>

          {/* Bản đồ nhỏ */}
          <div className="mt-2.5 flex gap-px h-3.5" aria-label="Bản đồ tiến độ các câu">
            {buckets.map((b) => (
              <button
                key={b.first.id}
                type="button"
                onClick={() => openRow((rows.slice(rows.indexOf(b.first), rows.indexOf(b.last) + 1).find((r) => !doneSet.has(r.id)) ?? b.first).id)}
                title={`Câu ${b.first.id}–${b.last.id}`}
                className={`flex-1 rounded-[2px] cursor-pointer hover:opacity-70 ${b.active ? "ring-2 ring-[#16171C] ring-offset-1" : ""}`}
                style={{
                  background: b.edited && b.state !== "todo" ? "#E0A100" : b.state === "done" ? ACCENT : b.state === "partial" ? "#9FD3B2" : "#E5E2D8",
                }}
              />
            ))}
          </div>
          <div className="mt-1.5 flex flex-wrap items-center gap-x-3 type-caption text-[#9A9CA3]">
            <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-sm" style={{ background: ACCENT }} />Đã duyệt</span>
            <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-sm bg-[#E0A100]" />Có sửa</span>
            <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-sm bg-[#E5E2D8]" />Chưa duyệt</span>
            <span className="ml-auto">Bấm vào dải để nhảy tới đoạn đó</span>
          </div>
        </div>

        <ul>
          {visible.map((r) => {
            const done = doneSet.has(r.id);
            const edited = isEdited(r.id);
            const active = r.id === activeId;
            return (
              <li key={r.id} ref={(el) => (rowRefs.current[r.id] = el)} className="border-t border-[#F0EEE6] first:border-t-0 scroll-mt-48">
                {active ? (
                  <div className="px-4 py-3 bg-[#FAF9F5] border-l-[3px]" style={{ borderLeftColor: ACCENT }}>
                    <div className="flex flex-wrap items-center gap-2 mb-2">
                      <span
                        className={`w-5 h-5 rounded-full flex items-center justify-center shrink-0 ${done ? "text-white" : "border-[1.5px] border-[#C9C6BB]"}`}
                        style={done ? { background: ACCENT } : undefined}
                      >
                        {done && <Check className="w-3 h-3" />}
                      </span>
                      <p className="type-label text-[#16171C]">Câu {r.id}</p>
                      <p className="type-meta text-[#9A9CA3]">· {done ? "đã duyệt" : "đang duyệt"}</p>
                      {edited && <span className="h-5 px-1.5 rounded type-caption inline-flex items-center bg-[#FFF4D6] text-[#8A6100]">Đã sửa</span>}
                      <div className="ml-auto flex items-center gap-1.5">
                        <input
                          value={r.start}
                          onChange={(e) => editRow(r.id, { start: e.target.value })}
                          className="w-24 h-9 px-2 rounded-lg border border-[#E5E2D8] bg-white type-meta tabular-nums outline-none focus:border-[#9A9CA3]"
                          aria-label={`Bắt đầu câu ${r.id}`}
                        />
                        <span className="text-[#9A9CA3]">→</span>
                        <input
                          value={r.end}
                          onChange={(e) => editRow(r.id, { end: e.target.value })}
                          className="w-24 h-9 px-2 rounded-lg border border-[#E5E2D8] bg-white type-meta tabular-nums outline-none focus:border-[#9A9CA3]"
                          aria-label={`Kết thúc câu ${r.id}`}
                        />
                        <button
                          type="button"
                          onClick={() => setPlayingId(playingId === r.id ? null : r.id)}
                          className="w-9 h-9 rounded-lg border border-[#E5E2D8] bg-white flex items-center justify-center cursor-pointer hover:bg-[#F0EEE6]"
                          aria-label={`Nghe câu ${r.id}`}
                        >
                          {playingId === r.id ? <Pause className="w-4 h-4" style={{ color: ACCENT }} /> : <Play className="w-4 h-4" style={{ color: ACCENT }} />}
                        </button>
                      </div>
                    </div>
                    <AutoTextarea
                      autoFocus
                      value={r.text}
                      onChange={(e) => editRow(r.id, { text: e.target.value })}
                      onKeyDown={(e) => {
                        if (e.key === "Enter" && !e.shiftKey) {
                          e.preventDefault();
                          markDone(r.id);
                        }
                      }}
                      className="block w-full px-3 py-2 rounded-lg border border-[#E5E2D8] bg-white type-body leading-relaxed text-[#16171C] outline-none focus:border-[#9A9CA3]"
                      aria-label={`Nội dung câu ${r.id}`}
                    />
                    <div className="flex flex-wrap items-center gap-3 mt-2">
                      <p className="type-caption text-[#9A9CA3]">
                        <kbd className="px-1 rounded border border-[#E5E2D8] bg-white">Enter</kbd> xong và sang câu sau
                      </p>
                      <div className="ml-auto flex items-center gap-2">
                        <button
                          type="button"
                          onClick={() => removeRow(r.id)}
                          className="h-9 px-3 rounded-lg text-[#9A9CA3] hover:bg-[#FDEAEA] hover:text-[#C0392B] inline-flex items-center gap-1 type-meta cursor-pointer"
                        >
                          <Trash2 className="w-4 h-4" /> Xoá câu
                        </button>
                        {done ? (
                          <button
                            type="button"
                            onClick={() => undoDone(r.id)}
                            className="h-9 px-3 rounded-lg border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]"
                          >
                            Bỏ đánh dấu
                          </button>
                        ) : (
                          <button
                            type="button"
                            onClick={() => markDone(r.id)}
                            className="h-9 px-4 rounded-lg text-white type-button inline-flex items-center gap-1.5 cursor-pointer"
                            style={{ background: ACCENT }}
                          >
                            <Check className="w-4 h-4" /> Xong câu
                          </button>
                        )}
                      </div>
                    </div>
                  </div>
                ) : (
                  <button
                    type="button"
                    onClick={() => openRow(r.id)}
                    className="w-full grid grid-cols-[20px_36px_150px_minmax(0,1fr)_auto] items-center gap-3 px-4 py-2 text-left hover:bg-[#FAF9F5] cursor-pointer group"
                  >
                    <span
                      className={`w-5 h-5 rounded-full flex items-center justify-center ${done ? "text-white" : "border-[1.5px] border-[#D9D6CC]"}`}
                      style={done ? { background: ACCENT } : undefined}
                    >
                      {done && <Check className="w-3 h-3" />}
                    </span>
                    <span className="type-meta text-[#9A9CA3] tabular-nums">{r.id}</span>
                    <span className="type-meta text-[#9A9CA3] tabular-nums">{r.start} → {r.end}</span>
                    <span className={`type-meta truncate ${done ? "text-[#9A9CA3]" : "text-[#16171C]"}`}>{r.text}</span>
                    <span className="flex items-center gap-2">
                      {edited && <span className="h-5 px-1.5 rounded type-caption inline-flex items-center bg-[#FFF4D6] text-[#8A6100]">Đã sửa</span>}
                      <Pencil className="w-3.5 h-3.5 text-[#C9C6BB] opacity-0 group-hover:opacity-100" />
                    </span>
                  </button>
                )}
              </li>
            );
          })}
          {visible.length === 0 && (
            <li className="px-4 py-10 text-center type-meta text-[#9A9CA3]">
              {filter === "todo" ? "Đã duyệt hết các câu. Bấm Duyệt video để hoàn tất." : "Chưa có câu nào bị sửa."}
            </li>
          )}
        </ul>

        {/* Thanh hành động */}
        <div className="sticky -bottom-4 sm:-bottom-6 lg:-bottom-8 z-10 flex flex-wrap items-center justify-between gap-3 px-4 py-3 border-t border-[#E5E2D8] bg-[#FAF9F5] rounded-b-2xl">
          <p className="type-meta inline-flex items-center gap-1.5 text-[#6E7078]">
            <CheckCircle2 className="w-4 h-4" style={{ color: ACCENT }} /> Tự lưu lúc {whenText(state.savedAt)}
          </p>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={() => {
                setActiveId(null);
                setShowResume(true);
                window.scrollTo({ top: 0, behavior: "smooth" });
                toast.success(`Đã lưu. Lần sau tiếp tục từ câu ${firstTodo?.id ?? "-"}.`);
              }}
              className="h-10 px-4 rounded-xl border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]"
            >
              Lưu & tạm dừng
            </button>
            <button
              type="button"
              onClick={() =>
                todoCount > 0
                  ? (toast.error(`Còn ${todoCount} câu chưa duyệt`), firstTodo && openRow(firstTodo.id))
                  : toast.success("Mẫu: video sẽ được gửi duyệt")
              }
              className="h-10 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 cursor-pointer tabular-nums"
              style={{ background: ACCENT }}
            >
              <CheckCircle2 className="w-4 h-4" /> Duyệt video ({doneCount}/{rows.length})
            </button>
          </div>
        </div>
      </section>
    </div>
  );
}
