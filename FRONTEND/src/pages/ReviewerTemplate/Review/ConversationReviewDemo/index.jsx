/**
 * TRANG MẪU (dữ liệu giả, không gọi API): tổng quan luồng duyệt hội thoại mới
 * - Danh sách video của nhiệm vụ: mỗi video tự chọn bước (sửa câu / duyệt nhãn)
 * - Bước 1 Sửa câu: sửa nội dung + mốc thời gian, lưu nháp vị trí đang làm, duyệt cả video 1 lần
 * - AI tự gắn nhãn vi/en sau khi duyệt bước 1
 * - Bước 2 Duyệt nhãn: câu hiện dạng [vi]...[en]..., bấm để sửa nhãn, duyệt cả video 1 lần
 * Trạng thái mẫu lưu trong trình duyệt (localStorage) để thử thoát ra rồi vào lại.
 */
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import {
  ArrowLeft, ArrowRight, Check, CheckCircle2, ChevronsUpDown, Clapperboard, ExternalLink, History,
  Languages, Loader2, Pause, Play, RotateCcw, Sparkles, Trash2,
} from "lucide-react";
import { toast } from "sonner";
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT } from "../../../../constants/theme";

const DEMO_KEY = "csl_demo_conversation_review_v7";
const DEMO_AI_MS = 20000; // trang mẫu: AI gắn nhãn xong sau 20 giây

// ===== Dữ liệu mẫu =====
const SENTENCES = [
  "Anh vừa patch xong firewall sáng nay.",
  "Nvidia, cái tên được coi là trùm cuối của cuộc cách mạng AI cho toàn nhân loại.",
  "Tháng 10 năm 2025, market cap của công ty vượt 4.000 tỷ đô.",
  "Bước ngoặt bắt đầu khi GPU nhờ vào CUDA trở thành nền tảng cho deep learning.",
  "So basically, the moat is not the hardware, it's the software ecosystem.",
  "AMD đã ra mắt dòng MI300 với performance rất ấn tượng.",
  "Em gửi feedback cho team trước deadline nhé.",
  "Các developer đã quen với CUDA suốt hơn mười lăm năm qua.",
  "Switching cost is huge, nobody wants to rewrite everything.",
  "Và đừng quên subscribe kênh để theo dõi các phân tích mỗi tuần.",
  "Chiều nay mình deploy bản update lên server nha.",
  "Honestly, I think the fundamentals still matter a lot.",
];
const fmt = (sec) => {
  const tenths = Math.round(sec * 10);
  const m = Math.floor(tenths / 600);
  const s = ((tenths - m * 600) / 10).toFixed(1).padStart(4, "0");
  return `${String(m).padStart(2, "0")}:${s}`;
};

// Giả lập AI gắn nhãn theo từng từ: từ trong EN_WORDS -> en, còn lại -> vi
const EN_WORDS = new Set(("patch firewall market cap deep learning so basically the moat is not hardware it's software ecosystem "
  + "performance feedback team deadline developer switching cost huge nobody wants to rewrite everything subscribe deploy update "
  + "server honestly i think fundamentals still matter a lot").split(" "));
const bare = (w) => w.toLowerCase().replace(/[.,!?;:"“”()]/g, "");
const aiTag = (text) =>
  text.split(/\s+/).filter(Boolean).map((w) => ({ w, ai: EN_WORDS.has(bare(w)) ? "en" : "vi" }));

// Ghép các từ thành chuỗi nhãn gửi API: "[vi]Anh vừa [en]patch [vi]xong [en]firewall [vi]sáng nay."
const toTagged = (words) => {
  let out = "";
  let cur = null;
  words.forEach((t, i) => {
    if (t.lang !== cur) {
      out += `[${t.lang}]`;
      cur = t.lang;
    }
    out += t.w + (i < words.length - 1 ? " " : "");
  });
  return out;
};

function buildSegments(count, seed) {
  let t = 0;
  return Array.from({ length: count }, (_, i) => {
    const text = SENTENCES[(i * 5 + seed) % SENTENCES.length];
    const len = 4 + ((i * 13 + seed) % 9) + text.length / 40;
    const seg = { id: i + 1, start: fmt(t), end: fmt(t + len), text };
    t += len + 0.4;
    return seg;
  });
}

const VIDEOS = [
  { id: 101, title: "Giải Mã Đế Chế NVIDIA: Kẻ Kiến Tạo Kỷ Nguyên AI", duration: "57:50", segments: buildSegments(451, 0) },
  { id: 102, title: "Thời AI, còn cần học lập trình không?", duration: "21:14", segments: buildSegments(168, 3) },
  { id: 103, title: "CEO LAB - Who is the real leader?", duration: "12:05", segments: buildSegments(86, 7) },
];
const TASK = { name: "Duyệt hội thoại đợt 1", deadline: "15/12", left: "còn 14 ngày" };

// Trạng thái video (theo luồng đề xuất cho BE)
const STATUS = {
  ReadyForTranscriptReview: { label: "Chưa bắt đầu", bg: "#F0EEE6", text: "#6E7078" },
  TranscriptInReview: { label: "Đang sửa câu", bg: "#E8F0FB", text: "#1F4E8C" },
  Labeling: { label: "AI đang gắn nhãn", bg: "#F3EEFB", text: "#5B3FA0" },
  ReadyForLabelReview: { label: "Chờ duyệt nhãn", bg: "#FFF4D6", text: "#8A6100" },
  LabelInReview: { label: "Đang duyệt nhãn", bg: "#FFF4D6", text: "#8A6100" },
  Approved: { label: "Đã xong", bg: "#EAF7EF", text: "#1F5C3F" },
};
const STEP_OF = { ReadyForTranscriptReview: 0, TranscriptInReview: 0, Labeling: 1, ReadyForLabelReview: 2, LabelInReview: 2, Approved: 3 };

const seedState = () => ({
  videos: {
    101: { status: "LabelInReview", lastPosition: 40, labelDone: Array.from({ length: 40 }, (_, i) => i + 1), savedAt: Date.now() - 2 * 3600 * 1000, edits: { 2: { text: "Tháng 10 năm 2025, market cap của Nvidia vượt 4.000 tỷ đô." } }, deleted: [], labels: {} },
    // Đã tick xong hết 168 câu để thử luồng "Duyệt video -> AI gắn nhãn chạy nền"
    102: { status: "TranscriptInReview", lastPosition: 168, done: Array.from({ length: 168 }, (_, i) => i + 1), edits: { 41: { end: "18:42.0" }, 77: { text: "Google thì tự làm chip TPU riêng." } }, deleted: [], labels: {}, savedAt: Date.now() - 15 * 3600 * 1000 },
    103: { status: "ReadyForTranscriptReview", lastPosition: 0, edits: {}, deleted: [], labels: {} },
  },
});
const loadState = () => {
  try {
    return JSON.parse(localStorage.getItem(DEMO_KEY) || "null") ?? seedState();
  } catch {
    return seedState();
  }
};
const saveState = (v) => {
  try {
    localStorage.setItem(DEMO_KEY, JSON.stringify(v));
  } catch {
    /* bỏ qua */
  }
};
const whenText = (ts) => {
  if (!ts) return "";
  const d = new Date(ts);
  const time = d.toLocaleTimeString("vi-VN", { hour: "2-digit", minute: "2-digit" });
  if (d.toDateString() === new Date().toDateString()) return `${time} hôm nay`;
  if (d.toDateString() === new Date(Date.now() - 86400000).toDateString()) return `${time} hôm qua`;
  return `${time} ${d.toLocaleDateString("vi-VN")}`;
};

// ===== Thành phần nhỏ =====
function Pill({ status }) {
  const s = STATUS[status];
  return (
    <span className="h-6 px-2 rounded-md type-caption inline-flex items-center gap-1 whitespace-nowrap" style={{ background: s.bg, color: s.text }}>
      {status === "Labeling" && <Loader2 className="w-3 h-3 animate-spin" />}
      {s.label}
    </span>
  );
}

// 4 chặng: Sửa câu -> AI gắn nhãn -> Duyệt nhãn -> Xong
function Stepper({ status, compact = false }) {
  const current = STEP_OF[status];
  const steps = ["Sửa câu", "AI gắn nhãn", "Duyệt nhãn", "Xong"];
  return (
    <ol className="flex items-center gap-1.5" aria-label="Các bước">
      {steps.map((label, i) => {
        const done = i < current || status === "Approved";
        const active = i === current && status !== "Approved";
        return (
          <li key={label} className="flex items-center gap-1.5">
            <span
              className={`w-5 h-5 rounded-full flex items-center justify-center type-caption shrink-0 ${done ? "text-white" : active ? "border-2" : "border border-[#D9D6CC] text-[#9A9CA3]"}`}
              style={done ? { background: ACCENT } : active ? { borderColor: ACCENT, color: ACCENT } : undefined}
            >
              {done ? <Check className="w-3 h-3" /> : i + 1}
            </span>
            {!compact && <span className={`type-caption ${active ? "text-[#16171C] font-emphasis" : "text-[#9A9CA3]"}`}>{label}</span>}
            {i < steps.length - 1 && <span className={`h-px ${compact ? "w-3" : "w-5"} ${done ? "bg-[#9FD3B2]" : "bg-[#E5E2D8]"}`} />}
          </li>
        );
      })}
    </ol>
  );
}

function ProgressRing({ value, total }) {
  const r = 15;
  const c = 2 * Math.PI * r;
  const p = total ? value / total : 0;
  return (
    <svg width="38" height="38" viewBox="0 0 38 38" aria-hidden="true">
      <circle cx="19" cy="19" r={r} fill="none" stroke="#F0EEE6" strokeWidth="4" />
      <circle cx="19" cy="19" r={r} fill="none" stroke={ACCENT} strokeWidth="4" strokeLinecap="round"
        strokeDasharray={`${c * p} ${c}`} transform="rotate(-90 19 19)" />
    </svg>
  );
}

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

function FakeAudio({ duration }) {
  return (
    <div className="h-11 rounded-full bg-[#F7F5EF] flex items-center gap-3 px-4 type-meta text-[#6E7078]">
      <Play className="w-4 h-4 text-[#16171C]" /> 0:00 / {duration}
      <span className="flex-1 h-1 rounded-full bg-[#E5E2D8]" />
    </div>
  );
}

const card = "bg-white rounded-2xl border border-[#E5E2D8] shadow-[0_1px_3px_rgba(16,17,20,0.04)]";

// ===== Trang =====
export default function ConversationReviewDemo() {
  const [state, setState] = useState(loadState);
  const [openId, setOpenId] = useState(null);

  useEffect(() => saveState(state), [state]);

  // Mở video (bước nào tuỳ trạng thái) - dùng chung cho danh sách và nút trên thông báo
  const openById = (id) => {
    setState((s) => {
      const v = s.videos[id];
      const status = v.status === "ReadyForTranscriptReview" ? "TranscriptInReview" : v.status === "ReadyForLabelReview" ? "LabelInReview" : v.status;
      return { ...s, videos: { ...s.videos, [id]: { ...v, status } } };
    });
    setOpenId(id);
  };

  // Giả lập AI gắn nhãn chạy nền (server thật mất ~4-5 phút; trang mẫu rút còn DEMO_AI_MS)
  const labeling = Object.entries(state.videos).filter(([, v]) => v.status === "Labeling").map(([id, v]) => `${id}:${v.labelingStartedAt ?? 0}`).join(",");
  useEffect(() => {
    if (!labeling) return undefined;
    const timers = labeling.split(",").map((item) => {
      const [id, startedAt] = item.split(":").map(Number);
      return setTimeout(() => {
        setState((s) => ({ ...s, videos: { ...s.videos, [id]: { ...s.videos[id], status: "ReadyForLabelReview", lastPosition: 0 } } }));
        const title = VIDEOS.find((v) => v.id === id)?.title;
        toast.success(`AI đã gắn nhãn xong: ${title}`, {
          duration: 10000,
          action: { label: "Duyệt nhãn", onClick: () => openById(id) },
        });
      }, Math.max(0, startedAt + DEMO_AI_MS - Date.now()));
    });
    return () => timers.forEach(clearTimeout);
  }, [labeling]);

  const patchVideo = (id, patch) =>
    setState((s) => ({ ...s, videos: { ...s.videos, [id]: { ...s.videos[id], ...(typeof patch === "function" ? patch(s.videos[id]) : patch) } } }));

  const doneCount = VIDEOS.filter((v) => state.videos[v.id].status === "Approved").length;
  const openVideo = VIDEOS.find((v) => v.id === openId);

  const resetDemo = () => {
    setState(seedState());
    setOpenId(null);
  };


  return (
    <div className="max-w-6xl mx-auto flex flex-col gap-4 pb-4">
      <div className="flex items-center gap-2 px-3 py-2 rounded-xl border border-dashed border-[#E0C27A] bg-[#FFF8E6] type-meta text-[#8A6100]">
        <Sparkles className="w-4 h-4 shrink-0" />
        Trang mẫu "Hội thoại (mẫu)" - dữ liệu giả, không gọi API. Thử: mở video, thoát ra rồi vào lại, duyệt bước 1 rồi để AI gắn nhãn (mẫu rút còn 20 giây).
        <button type="button" onClick={resetDemo} className="ml-auto inline-flex items-center gap-1 font-emphasis hover:underline cursor-pointer shrink-0">
          <RotateCcw className="w-3.5 h-3.5" /> Đặt lại mẫu
        </button>
      </div>

      {/* Thẻ nhiệm vụ */}
      <section className={`${card} flex flex-wrap items-center gap-x-5 gap-y-2 px-4 py-3`}>
        <div className="min-w-0">
          <p className="type-caption text-[#9A9CA3]">Nhiệm vụ</p>
          <p className="type-label text-[#16171C] inline-flex items-center gap-1">
            {TASK.name} <ChevronsUpDown className="w-3.5 h-3.5 text-[#9A9CA3]" />
          </p>
        </div>
        <div className="ml-auto flex items-center gap-4">
          <div className="flex items-center gap-2">
            <ProgressRing value={doneCount} total={VIDEOS.length} />
            <p className="type-meta text-[#6E7078] tabular-nums"><span className="font-emphasis text-[#16171C]">{doneCount}</span>/{VIDEOS.length}</p>
          </div>
          <span className="w-px h-7 bg-[#F0EEE6]" />
          <div className="leading-tight">
            <p className="type-caption text-[#9A9CA3]">Hạn chót</p>
            <p className="type-meta text-[#16171C]">{TASK.deadline} <span className="type-caption text-[#1F5C3F] bg-[#EAF7EF] rounded px-1.5 ml-1">{TASK.left}</span></p>
          </div>
        </div>
      </section>

      {openVideo ? (
        STEP_OF[state.videos[openVideo.id].status] >= 2 ? (
          <LabelView video={openVideo} vs={state.videos[openVideo.id]} patch={(p) => patchVideo(openVideo.id, p)} onBack={() => setOpenId(null)} />
        ) : (
          <TranscriptView
            video={openVideo}
            vs={state.videos[openVideo.id]}
            patch={(p) => patchVideo(openVideo.id, p)}
            onBack={() => setOpenId(null)}
            onApproved={() => {
              patchVideo(openVideo.id, { status: "Labeling", lastPosition: 0, labelingStartedAt: Date.now() });
              setOpenId(null);
              toast.success("Đã duyệt câu. AI đang gắn nhãn ở nền (thường 4–5 phút), bạn cứ làm video khác, xong sẽ báo.", { duration: 6000 });
            }}
          />
        )
      ) : (
        <VideoList state={state} onOpen={openById} />
      )}

    </div>
  );
}

// ===== Màn 1: danh sách video của nhiệm vụ =====
function VideoList({ state, onOpen }) {
  const list = VIDEOS;

  return (
    <section className={card}>
      <div className="flex flex-wrap items-center gap-3 px-4 py-3 border-b border-[#F0EEE6]">
        <p className="type-label text-[#16171C]">Video của bạn</p>
        <p className="type-meta text-[#9A9CA3]">Chọn video và bước muốn làm, không cần theo thứ tự</p>
      </div>

      <ul>
        {list.map((v) => {
          const vs = state.videos[v.id];
          const total = v.segments.length - vs.deleted.length;
          const step = STEP_OF[vs.status];
          const action = {
            ReadyForTranscriptReview: "Bắt đầu",
            TranscriptInReview: "Tiếp tục",
            Labeling: null,
            ReadyForLabelReview: "Duyệt nhãn",
            LabelInReview: "Tiếp tục",
            Approved: "Xem lại",
          }[vs.status];
          const posPct = total ? Math.round(((step === 0 ? vs.done?.length ?? 0 : vs.labelDone?.length ?? 0) / total) * 100) : 0;
          return (
            <li key={v.id} className={`border-t border-[#F0EEE6] first:border-t-0 px-4 py-3.5 flex flex-wrap items-center gap-x-5 gap-y-3`}>
              <span className="w-10 h-10 rounded-xl bg-[#F7F5EF] flex items-center justify-center shrink-0">
                <Clapperboard className="w-5 h-5 text-[#6E7078]" />
              </span>
              <div className="min-w-[240px] flex-1">
                <div className="flex items-center gap-2 mb-0.5">
                  <p className="type-label text-[#16171C] truncate">{v.title}</p>
                  <Pill status={vs.status} />
                </div>
                <p className="type-meta text-[#9A9CA3]">
                  {v.duration} · {total} câu
                  {step === 0 && vs.done?.length > 0 && <> · đã duyệt <span className="text-[#16171C] tabular-nums">{vs.done.length}</span>/{total} câu</>}
                  {step === 2 && vs.labelDone?.length > 0 && <> · đã duyệt nhãn <span className="text-[#16171C] tabular-nums">{vs.labelDone.length}</span>/{total} câu</>}
                  {vs.savedAt && step !== 3 && vs.lastPosition > 0 && <> · lưu lúc {whenText(vs.savedAt)}</>}
                </p>
                {posPct > 0 && step !== 3 && (
                  <div className="mt-1.5 h-1 w-full max-w-[320px] rounded-full bg-[#F0EEE6] overflow-hidden">
                    <div className="h-full rounded-full" style={{ width: `${posPct}%`, background: step >= 2 ? "#E0A100" : "#5B8FD6" }} />
                  </div>
                )}
              </div>
              <Stepper status={vs.status} compact />
              <div className="w-[150px] flex justify-end">
                {action ? (
                  <button type="button" onClick={() => onOpen(v.id)}
                    className={`h-9 px-3.5 rounded-xl type-button whitespace-nowrap inline-flex items-center gap-1.5 cursor-pointer ${vs.status === "Approved" ? "border border-[#E5E2D8] text-[#16171C] hover:bg-[#F7F5EF]" : "text-white"}`}
                    style={vs.status === "Approved" ? undefined : { background: ACCENT }}>
                    {action} {vs.status !== "Approved" && <ArrowRight className="w-4 h-4" />}
                  </button>
                ) : (
                  <span className="type-meta text-[#5B3FA0] inline-flex items-center gap-1.5 whitespace-nowrap"><Loader2 className="w-4 h-4 animate-spin" /> Đang xử lý</span>
                )}
              </div>
            </li>
          );
        })}
              </ul>
    </section>
  );
}

// Đầu trang chung cho 2 bước
function VideoHeader({ video, vs, onBack, stepLabel }) {
  return (
    <section className={`${card} p-4`}>
      <div className="flex flex-wrap items-center gap-3 mb-3">
        <button type="button" onClick={onBack} className="h-8 px-2.5 rounded-lg border border-[#E5E2D8] type-meta text-[#16171C] inline-flex items-center gap-1 cursor-pointer hover:bg-[#F7F5EF]">
          <ArrowLeft className="w-4 h-4" /> Danh sách video
        </button>
        <Stepper status={vs.status} />
      </div>
      <div className="flex flex-wrap items-start justify-between gap-2 mb-3">
        <div className="min-w-0">
          <p className="type-caption text-[#9A9CA3]">{stepLabel}</p>
          <p className="type-label text-[#16171C]">{video.title}</p>
          <p className="type-meta text-[#9A9CA3]">{video.duration} · {video.segments.length - vs.deleted.length} câu</p>
        </div>
        <span className="type-meta inline-flex items-center gap-1" style={{ color: ACCENT }}>Mở trên YouTube <ExternalLink className="w-3.5 h-3.5" /></span>
      </div>
      <FakeAudio duration={video.duration} />
    </section>
  );
}

function ResumeBanner({ lastPos, savedAt, doneCount, total, nextPos, onContinue }) {
  return (
    <div className="flex flex-wrap items-center gap-3 px-4 py-3 rounded-2xl border border-[#BFE3CC] bg-[#EDF7F0]">
      <span className="w-9 h-9 rounded-full bg-white flex items-center justify-center shrink-0"><History className="w-4.5 h-4.5" style={{ color: ACCENT }} /></span>
      <div className="flex-1 min-w-0">
        <p className="type-label text-[#1F5C3F]">Bạn dừng ở câu {lastPos}{savedAt ? ` lúc ${whenText(savedAt)}` : ""}</p>
        <p className="type-meta text-[#3F7A5A]">Đã duyệt {doneCount}/{total} câu · còn {total - doneCount} câu</p>
      </div>
      <button type="button" onClick={onContinue} className="h-10 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 cursor-pointer" style={{ background: ACCENT }}>
        Tiếp tục từ câu {nextPos} <ArrowRight className="w-4 h-4" />
      </button>
    </div>
  );
}

// Dải tiến độ cả video: xanh đậm = đã duyệt hết, xanh nhạt = duyệt một phần, xám = chưa duyệt; bấm để nhảy
function DoneMap({ rows, isDone, activeId, onJump }) {
  const size = Math.max(1, Math.ceil(rows.length / 90));
  const cells = [];
  for (let i = 0; i < rows.length; i += size) {
    const part = rows.slice(i, i + size);
    const n = part.filter(isDone).length;
    cells.push({ first: part[0], last: part[part.length - 1], part, n, here: part.some((r) => r.id === activeId) });
  }
  return (
    <div className="mt-2.5 flex gap-px h-3.5" aria-label="Bản đồ tiến độ các câu">
      {cells.map((c) => (
        <button key={c.first.id} type="button" onClick={() => onJump((c.part.find((r) => !isDone(r)) ?? c.first).pos)} title={`Câu ${c.first.pos}–${c.last.pos}`}
          className={`flex-1 rounded-[2px] cursor-pointer hover:opacity-70 ${c.here ? "ring-2 ring-[#16171C] ring-offset-1" : ""}`}
          style={{ background: c.n === c.part.length ? ACCENT : c.n > 0 ? "#9FD3B2" : "#E5E2D8" }} />
      ))}
    </div>
  );
}

function CheckDot({ done }) {
  return (
    <span className={`w-5 h-5 rounded-full flex items-center justify-center shrink-0 ${done ? "text-white" : "border-[1.5px] border-[#D9D6CC]"}`} style={done ? { background: ACCENT } : undefined}>
      {done && <Check className="w-3 h-3" />}
    </span>
  );
}

// ===== Màn 2: Bước 1 - Nghe và sửa câu =====
function TranscriptView({ video, vs, patch, onBack, onApproved }) {
  const [active, setActive] = useState(null);
  const [playing, setPlaying] = useState(null);
  const [showResume, setShowResume] = useState((vs.done?.length ?? 0) > 0);
  const refs = useRef({});

  useEffect(() => {
    if (!playing) return undefined;
    const t = setTimeout(() => setPlaying(null), 2000);
    return () => clearTimeout(t);
  }, [playing]);

  const deleted = useMemo(() => new Set(vs.deleted), [vs.deleted]);
  const doneSet = useMemo(() => new Set(vs.done ?? []), [vs.done]);
  const rows = useMemo(
    () => video.segments.filter((s) => !deleted.has(s.id)).map((s, i) => ({ ...s, ...vs.edits[s.id], pos: i + 1 })),
    [video.segments, deleted, vs.edits],
  );
  const isDone = (r) => doneSet.has(r.id);
  const doneCount = rows.filter(isDone).length;
    const percent = rows.length ? Math.round((doneCount / rows.length) * 100) : 0;
  const firstTodo = rows.find((r) => !isDone(r));
  const visible = rows;

  const open = (pos) => {
    const row = rows[pos - 1];
    if (!row) return;
    setActive(row.id);
    setShowResume(false);
    requestAnimationFrame(() => refs.current[row.id]?.scrollIntoView({ behavior: "smooth", block: "center" }));
  };
  const edit = (r, field, value) =>
    patch((v) => {
      const base = video.segments.find((s) => s.id === r.id);
      const next = { ...v.edits[r.id], [field]: value };
      if (next[field] === base[field]) delete next[field];
      const edits = { ...v.edits };
      if (Object.keys(next).length) edits[r.id] = next;
      else delete edits[r.id];
      return { edits, savedAt: Date.now() };
    });
  const markDone = (r) => {
    patch((v) => ({ done: (v.done ?? []).includes(r.id) ? v.done : [...(v.done ?? []), r.id], lastPosition: r.pos, savedAt: Date.now() }));
    const next = rows.slice(r.pos).find((x) => !isDone(x));
    if (next) {
      open(next.pos);
      setPlaying(next.id);
    } else setActive(null);
  };
  const undoDone = (r) => patch((v) => ({ done: (v.done ?? []).filter((d) => d !== r.id), savedAt: Date.now() }));
  const removeRow = (r) => {
    patch((v) => ({ deleted: [...v.deleted, r.id], done: (v.done ?? []).filter((d) => d !== r.id), savedAt: Date.now() }));
    setActive(rows[r.pos]?.id ?? null);
  };

  return (
    <>
      <VideoHeader video={video} vs={vs} onBack={onBack} stepLabel="Bước 1 · Nghe và sửa câu" />
      {showResume && firstTodo && (
        <ResumeBanner lastPos={vs.lastPosition || doneCount} savedAt={vs.savedAt} doneCount={doneCount} total={rows.length} nextPos={firstTodo.pos} onContinue={() => open(firstTodo.pos)} />
      )}

      <section className={card}>
        <div className="sticky -top-4 sm:-top-6 lg:-top-8 z-10 bg-white rounded-t-2xl border-b border-[#F0EEE6] px-4 pt-3 pb-2.5">
          <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
            <p className="type-label text-[#16171C]">Danh sách câu</p>
            <p className="type-meta text-[#6E7078] tabular-nums"><span className="font-emphasis text-[#16171C]">{doneCount}</span>/{rows.length} đã duyệt · {percent}%</p>
          </div>
          <DoneMap rows={rows} isDone={isDone} activeId={active} onJump={open} />
          <div className="mt-1.5 flex flex-wrap items-center gap-x-3 type-caption text-[#9A9CA3]">
            <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-sm" style={{ background: ACCENT }} />Đã duyệt</span>
            <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-sm bg-[#E5E2D8]" />Chưa duyệt</span>
            <span className="ml-auto">Bấm vào dải để nhảy tới đoạn đó</span>
          </div>
        </div>

        <ul>
          {visible.map((r) => {
            const done = isDone(r);
            return (
              <li key={r.id} ref={(el) => (refs.current[r.id] = el)} className="border-t border-[#F0EEE6] first:border-t-0 scroll-mt-48">
                {r.id === active ? (
                  <div className="px-4 py-3 bg-[#FAF9F5] border-l-[3px]" style={{ borderLeftColor: ACCENT }}>
                    <div className="flex flex-wrap items-center gap-2 mb-2">
                      <CheckDot done={done} />
                      <p className="type-label text-[#16171C]">Câu {r.pos}</p>
                      <p className="type-meta text-[#9A9CA3]">· {done ? "đã duyệt" : "đang duyệt"}</p>
                      <div className="ml-auto flex items-center gap-1.5">
                        <input value={r.start} onChange={(e) => edit(r, "start", e.target.value)} aria-label={`Bắt đầu câu ${r.pos}`}
                          className="w-24 h-9 px-2 rounded-lg border border-[#E5E2D8] bg-white type-meta tabular-nums outline-none focus:border-[#9A9CA3]" />
                        <span className="text-[#9A9CA3]">→</span>
                        <input value={r.end} onChange={(e) => edit(r, "end", e.target.value)} aria-label={`Kết thúc câu ${r.pos}`}
                          className="w-24 h-9 px-2 rounded-lg border border-[#E5E2D8] bg-white type-meta tabular-nums outline-none focus:border-[#9A9CA3]" />
                        <button type="button" onClick={() => setPlaying(playing === r.id ? null : r.id)} aria-label={`Nghe câu ${r.pos}`}
                          className="w-9 h-9 rounded-lg border border-[#E5E2D8] bg-white flex items-center justify-center cursor-pointer hover:bg-[#F0EEE6]">
                          {playing === r.id ? <Pause className="w-4 h-4" style={{ color: ACCENT }} /> : <Play className="w-4 h-4" style={{ color: ACCENT }} />}
                        </button>
                      </div>
                    </div>
                    <AutoTextarea autoFocus value={r.text} onChange={(e) => edit(r, "text", e.target.value)} aria-label={`Nội dung câu ${r.pos}`}
                      onKeyDown={(e) => {
                        if (e.key === "Enter" && !e.shiftKey) {
                          e.preventDefault();
                          markDone(r);
                        }
                      }}
                      className="block w-full px-3 py-2 rounded-lg border border-[#E5E2D8] bg-white type-body leading-relaxed text-[#16171C] outline-none focus:border-[#9A9CA3]" />
                    <div className="flex flex-wrap items-center gap-3 mt-2">
                      <p className="type-caption text-[#9A9CA3]"><kbd className="px-1 rounded border border-[#E5E2D8] bg-white">Enter</kbd> xong và sang câu sau</p>
                      <div className="ml-auto flex items-center gap-2">
                        <button type="button" onClick={() => removeRow(r)}
                          className="h-9 px-3 rounded-lg text-[#9A9CA3] hover:bg-[#FDEAEA] hover:text-[#C0392B] inline-flex items-center gap-1 type-meta cursor-pointer">
                          <Trash2 className="w-4 h-4" /> Xoá câu
                        </button>
                        {done ? (
                          <button type="button" onClick={() => undoDone(r)}
                            className="h-9 px-3 rounded-lg border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">
                            Bỏ đánh dấu
                          </button>
                        ) : (
                          <button type="button" onClick={() => markDone(r)}
                            className="h-9 px-4 rounded-lg text-white type-button inline-flex items-center gap-1.5 cursor-pointer" style={{ background: ACCENT }}>
                            <Check className="w-4 h-4" /> Xong câu
                          </button>
                        )}
                      </div>
                    </div>
                  </div>
                ) : (
                  <button type="button" onClick={() => open(r.pos)}
                    className="w-full grid grid-cols-[20px_36px_150px_minmax(0,1fr)_auto] items-center gap-3 px-4 py-2 text-left hover:bg-[#FAF9F5] cursor-pointer group">
                    <CheckDot done={done} />
                    <span className="type-meta text-[#9A9CA3] tabular-nums">{r.pos}</span>
                    <span className="type-meta text-[#9A9CA3] tabular-nums">{r.start} → {r.end}</span>
                    <span className={`type-meta truncate ${done ? "text-[#9A9CA3]" : "text-[#16171C]"}`}>{r.text}</span>
                    <span className="type-caption text-[#9A9CA3] opacity-0 group-hover:opacity-100">Sửa</span>
                  </button>
                )}
              </li>
            );
          })}
          {visible.length === 0 && (
            <li className="px-4 py-10 text-center type-meta text-[#9A9CA3]">"Video chưa có câu nào."</li>
          )}
        </ul>

        <div className="sticky -bottom-4 sm:-bottom-6 lg:-bottom-8 z-10 flex flex-wrap items-center justify-between gap-3 px-4 py-3 border-t border-[#E5E2D8] bg-[#FAF9F5] rounded-b-2xl">
          <p className="type-meta inline-flex items-center gap-1.5 text-[#6E7078]">
            <CheckCircle2 className="w-4 h-4" style={{ color: ACCENT }} /> {vs.savedAt ? `Tự lưu lúc ${whenText(vs.savedAt)}` : "Chưa có thay đổi"}
          </p>
          <div className="flex items-center gap-2">
            <button type="button"
              onClick={() => { patch({ savedAt: Date.now() }); toast.success(`Đã lưu. Lần sau tiếp tục từ câu ${firstTodo?.pos ?? "-"}.`); onBack(); }}
              className="h-10 px-4 rounded-xl border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">
              Lưu & tạm dừng
            </button>
            <button type="button" onClick={onApproved}
              className="h-10 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 cursor-pointer tabular-nums" style={{ background: ACCENT }}>
              <CheckCircle2 className="w-4 h-4" /> Duyệt video ({doneCount}/{rows.length})
            </button>
          </div>
        </div>
      </section>
    </>
  );
}

// ===== Màn 3: Bước 2 - Duyệt nhãn =====
// Câu hiện đúng dạng nhãn API: "[vi]Anh vừa [en]patch [vi]xong [en]firewall [vi]sáng nay."
function TaggedText({ tagged }) {
  const parts = tagged.split(/(\[(?:vi|en)\])/).filter(Boolean);
  return (
    <p className="type-body leading-relaxed text-[#16171C] break-words">
      {parts.map((part, i) =>
        part === "[en]" ? <span key={i} className="font-mono text-[12px] font-semibold text-[#C2410C]">{part}</span>
          : part === "[vi]" ? <span key={i} className="font-mono text-[12px] font-semibold text-[#1F5C3F]">{part}</span>
            : <span key={i}>{part}</span>,
      )}
    </p>
  );
}

const stripTagsText = (t) => t.replace(/\[(vi|en)\]/g, "").replace(/\s+/g, " ").trim();
const tagError = (tagged, text) => {
  if (!/^\[(vi|en)\]/.test(tagged.trim())) return "Câu phải bắt đầu bằng [vi] hoặc [en]";
  if (/\[(?!vi\]|en\])[^\]]*\]/.test(tagged)) return "Chỉ dùng nhãn [vi] hoặc [en]";
  if (stripTagsText(tagged) !== stripTagsText(text)) return "Chỉ sửa nhãn, không sửa chữ trong câu";
  return null;
};

function LabelView({ video, vs, patch, onBack }) {
  const [active, setActive] = useState(null);
  const [draft, setDraft] = useState("");
  const [showResume, setShowResume] = useState((vs.labelDone?.length ?? 0) > 0);
  const refs = useRef({});
  const deleted = useMemo(() => new Set(vs.deleted), [vs.deleted]);
  const doneSet = useMemo(() => new Set(vs.labelDone ?? []), [vs.labelDone]);
  const rows = useMemo(
    () =>
      video.segments.filter((s) => !deleted.has(s.id)).map((s, i) => {
        const text = vs.edits[s.id]?.text ?? s.text;
        const aiTagged = toTagged(aiTag(text).map((t) => ({ ...t, lang: t.ai })));
        return { ...s, ...vs.edits[s.id], text, pos: i + 1, aiTagged, tagged: vs.labels[s.id] ?? aiTagged };
      }),
    [video.segments, deleted, vs.edits, vs.labels],
  );
  const isDone = (r) => doneSet.has(r.id);
  const doneCount = rows.filter(isDone).length;
    const percent = rows.length ? Math.round((doneCount / rows.length) * 100) : 0;
  const firstTodo = rows.find((r) => !isDone(r));
  const visible = rows;
  const readonly = vs.status === "Approved";
  const activeRow = rows.find((r) => r.id === active);
  const err = activeRow ? tagError(draft, activeRow.text) : null;

  const open = (pos) => {
    const row = rows[pos - 1];
    if (!row || readonly) return;
    setActive(row.id);
    setDraft(row.tagged);
    setShowResume(false);
    requestAnimationFrame(() => refs.current[row.id]?.scrollIntoView({ behavior: "smooth", block: "center" }));
  };
  // Lưu nhãn đang sửa (khác nhãn AI mới lưu đè)
  const saveTag = (row, value) =>
    patch((v) => {
      const labels = { ...v.labels };
      if (value.trim() === row.aiTagged) delete labels[row.id];
      else labels[row.id] = value.trim();
      return { labels, savedAt: Date.now() };
    });
  const markDone = (r) => {
    if (err) return;
    saveTag(r, draft);
    patch((v) => ({ labelDone: (v.labelDone ?? []).includes(r.id) ? v.labelDone : [...(v.labelDone ?? []), r.id], lastPosition: r.pos }));
    const next = rows.slice(r.pos).find((x) => !isDone(x));
    if (next) open(next.pos);
    else setActive(null);
  };
  const undoDone = (r) => patch((v) => ({ labelDone: (v.labelDone ?? []).filter((d) => d !== r.id), savedAt: Date.now() }));

  return (
    <>
      <VideoHeader video={video} vs={vs} onBack={onBack} stepLabel={readonly ? "Đã hoàn tất" : "Bước 2 · Duyệt nhãn ngôn ngữ"} />
      {showResume && firstTodo && !readonly && (
        <ResumeBanner lastPos={vs.lastPosition || doneCount} savedAt={vs.savedAt} doneCount={doneCount} total={rows.length} nextPos={firstTodo.pos} onContinue={() => open(firstTodo.pos)} />
      )}

      <section className={card}>
        <div className="sticky -top-4 sm:-top-6 lg:-top-8 z-10 bg-white rounded-t-2xl border-b border-[#F0EEE6] px-4 pt-3 pb-2.5">
          <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
            <p className="type-label text-[#16171C] inline-flex items-center gap-1.5"><Languages className="w-4 h-4 text-[#6E7078]" /> Câu có nhãn</p>
            <p className="type-meta text-[#6E7078] tabular-nums"><span className="font-emphasis text-[#16171C]">{doneCount}</span>/{rows.length} đã duyệt · {percent}%</p>
          </div>
          <DoneMap rows={rows} isDone={isDone} activeId={active} onJump={open} />
          <div className="mt-1.5 flex flex-wrap items-center gap-x-3 type-caption text-[#9A9CA3]">
            <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-sm" style={{ background: ACCENT }} />Đã duyệt</span>
            <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-sm bg-[#E5E2D8]" />Chưa duyệt</span>
            <span className="ml-auto">Bấm vào dải để nhảy tới đoạn đó</span>
          </div>
        </div>

        <ul>
          {visible.map((r) => {
            const done = isDone(r);
            return (
              <li key={r.id} ref={(el) => (refs.current[r.id] = el)} className="border-t border-[#F0EEE6] first:border-t-0 scroll-mt-48">
                {r.id === active ? (
                  <div className="px-4 py-3 bg-[#FAF9F5] border-l-[3px]" style={{ borderLeftColor: ACCENT }}>
                    <div className="flex flex-wrap items-center gap-2 mb-2">
                      <CheckDot done={done} />
                      <p className="type-label text-[#16171C]">Câu {r.pos}</p>
                      <p className="type-meta text-[#9A9CA3]">· {done ? "đã duyệt" : "đang duyệt"}</p>
                      <p className="ml-auto type-caption text-[#9A9CA3] tabular-nums">{r.start} → {r.end}</p>
                    </div>
                    <AutoTextarea autoFocus value={draft} aria-label={`Nhãn câu ${r.pos}`}
                      onChange={(e) => setDraft(e.target.value)}
                      onKeyDown={(e) => {
                        if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); markDone(r); }
                      }}
                      className={`block w-full px-3 py-2 rounded-lg border bg-white font-mono text-[13px] leading-relaxed text-[#16171C] outline-none ${err ? "border-[#E8A5A5]" : "border-[#E5E2D8] focus:border-[#9A9CA3]"}`} />
                    <div className="flex flex-wrap items-center gap-3 mt-2">
                      {err ? <p className="type-meta text-[#C0392B]">{err}</p>
                        : <p className="type-caption text-[#9A9CA3]"><kbd className="px-1 rounded border border-[#E5E2D8] bg-white">Enter</kbd> xong và sang câu sau</p>}
                      <div className="ml-auto flex items-center gap-2">
                        {draft.trim() !== r.aiTagged && (
                          <button type="button" onClick={() => setDraft(r.aiTagged)}
                            className="h-9 px-3 rounded-lg text-[#6E7078] hover:bg-[#F0EEE6] inline-flex items-center gap-1 type-meta cursor-pointer">
                            <RotateCcw className="w-4 h-4" /> Về nhãn AI
                          </button>
                        )}
                        {done ? (
                          <button type="button" onClick={() => undoDone(r)}
                            className="h-9 px-3 rounded-lg border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">
                            Bỏ đánh dấu
                          </button>
                        ) : (
                          <button type="button" onClick={() => markDone(r)} disabled={Boolean(err)}
                            className="h-9 px-4 rounded-lg text-white type-button inline-flex items-center gap-1.5 cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed" style={{ background: ACCENT }}>
                            <Check className="w-4 h-4" /> Xong câu
                          </button>
                        )}
                      </div>
                    </div>
                  </div>
                ) : (
                  <button type="button" disabled={readonly} onClick={() => open(r.pos)}
                    className="w-full grid grid-cols-[20px_36px_minmax(0,1fr)_auto] items-start gap-3 px-4 py-2 text-left hover:bg-[#FAF9F5] cursor-pointer disabled:cursor-default group">
                    <span className="pt-0.5"><CheckDot done={done} /></span>
                    <span className="type-meta text-[#9A9CA3] tabular-nums pt-0.5">{r.pos}</span>
                    <span className={done ? "opacity-60" : ""}><TaggedText tagged={r.tagged} /></span>
                    {!readonly && <span className="type-caption text-[#9A9CA3] opacity-0 group-hover:opacity-100 pt-0.5">Sửa</span>}
                  </button>
                )}
              </li>
            );
          })}
          {visible.length === 0 && (
            <li className="px-4 py-10 text-center type-meta text-[#9A9CA3]">"Video chưa có câu nào."</li>
          )}
        </ul>

        {!readonly && (
          <div className="sticky -bottom-4 sm:-bottom-6 lg:-bottom-8 z-10 flex flex-wrap items-center justify-between gap-3 px-4 py-3 border-t border-[#E5E2D8] bg-[#FAF9F5] rounded-b-2xl">
            <p className="type-meta inline-flex items-center gap-1.5 text-[#6E7078]">
              <CheckCircle2 className="w-4 h-4" style={{ color: ACCENT }} /> {vs.savedAt ? `Tự lưu lúc ${whenText(vs.savedAt)}` : "Chưa có thay đổi"}
            </p>
            <div className="flex items-center gap-2">
              <button type="button"
                onClick={() => { patch({ savedAt: Date.now() }); toast.success(`Đã lưu. Lần sau tiếp tục từ câu ${firstTodo?.pos ?? "-"}.`); onBack(); }}
                className="h-10 px-4 rounded-xl border border-[#E5E2D8] bg-white type-button text-[#16171C] cursor-pointer hover:bg-[#F7F5EF]">
                Lưu & tạm dừng
              </button>
              <button type="button" onClick={() => { patch({ status: "Approved" }); toast.success("Đã duyệt video. Hệ thống đang cắt clip."); onBack(); }}
                className="h-10 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 cursor-pointer tabular-nums" style={{ background: ACCENT }}>
                <CheckCircle2 className="w-4 h-4" /> Duyệt video ({doneCount}/{rows.length})
              </button>
            </div>
          </div>
        )}
      </section>
    </>
  );
}
