/**
 * TRANG MẪU - Danh sách video của nhiệm vụ duyệt hội thoại (dữ liệu minh hoạ, không gọi API).
 * Giống màn "Video của bạn" ở trang thật: mỗi video 1 dòng, bấm "Duyệt" để mở trang duyệt từng câu.
 * Mỗi dòng có tiến độ 2 bước (câu đã duyệt / nhãn đã duyệt) để biết video nào còn dở.
 */
import { Link } from "react-router-dom";
import { ArrowLeft, ArrowRight, CheckCircle2, Clapperboard } from "lucide-react";
import { MOCK_TASK, MOCK_VIDEOS } from "./mockData";

const ACCENT = "#15803D";
const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";

const formatDuration = (sec) => {
  const total = Math.max(0, Math.round(Number(sec) || 0));
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, "0")}`;
};
const dmy = (iso) => iso.split("-").reverse().join("/");

// Trạng thái hiển thị của 1 video: chỉ 3 loại - Chưa bắt đầu / Đang duyệt / Đã duyệt xong
const statusOf = (v) =>
  v.status === "Reviewed"
    ? { label: "Đã duyệt xong", cls: "bg-[#15803D]/10 text-[#15803D]" }
    : v.transcriptDone === 0
      ? { label: "Chưa bắt đầu", cls: "bg-[#F0EEE6] text-[#6E7078]" }
      : { label: "Đang duyệt", cls: "bg-[#2F6FDB]/10 text-[#2357B5]" };

function MiniProgress({ label, value, total }) {
  return (
    <div className="w-36">
      <div className="flex justify-between gap-2 type-caption text-[#6E7078] mb-1">
        <span>{label}</span>
        <span className="tabular-nums">{value}/{total}</span>
      </div>
      <div className="h-1.5 rounded-full bg-[#F0EEE6] overflow-hidden">
        <div className="h-full rounded-full" style={{ width: `${total ? (value / total) * 100 : 0}%`, backgroundColor: ACCENT }} />
      </div>
    </div>
  );
}

export default function ReviewSourceVideoSampleList() {
  const doneCount = MOCK_VIDEOS.filter((v) => v.status === "Reviewed").length;

  return (
    <div className="space-y-3">
      <div className={`${CARD} px-5 py-4`}>
        <Link to="/reviewer/source-video" className="inline-flex items-center gap-1 type-caption text-[#6E7078] hover:text-[#15803D]">
          <ArrowLeft className="w-3.5 h-3.5" /> Duyệt hội thoại
        </Link>
        <h1 className="mt-0.5 type-card-title text-[#16171C] dark:text-gray-100">{MOCK_TASK.name}</h1>
        <p className="mt-0.5 type-meta text-[#6E7078]">
          Hạn {dmy(MOCK_TASK.deadline)} · {MOCK_VIDEOS.length} video · {doneCount} đã xong
          <span className="ml-2 px-2 py-0.5 rounded-full type-caption bg-[#FFF8E6] text-[#8A6100]">Dữ liệu mẫu</span>
        </p>
      </div>

      <section className={CARD}>
        <div className="px-4 py-3 border-b border-[#F0EEE6] dark:border-gray-800">
          <p className="type-label text-[#16171C] dark:text-gray-100">Video của bạn</p>
        </div>
        <ul className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
          {MOCK_VIDEOS.map((v) => {
            const st = statusOf(v);
            const done = v.status === "Reviewed";
            const started = v.transcriptDone > 0;
            return (
              <li key={v.id} className="px-4 py-3.5 flex flex-wrap items-center gap-x-6 gap-y-3">
                <span className="w-10 h-10 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] flex items-center justify-center shrink-0">
                  <Clapperboard className="w-5 h-5 text-[#6E7078]" />
                </span>
                <div className="min-w-[220px] flex-1">
                  <div className="flex items-center gap-2 mb-0.5 min-w-0">
                    <p className="type-label text-[#16171C] dark:text-gray-100 truncate">{v.title}</p>
                    <span className={`h-6 px-2 rounded-md type-caption inline-flex items-center whitespace-nowrap ${st.cls}`}>{st.label}</span>
                  </div>
                  <p className="type-meta text-[#9A9CA3]">
                    {formatDuration(v.durationSec)} · {v.sentenceCount} câu
                  </p>
                </div>
                <MiniProgress label="Câu đã duyệt" value={v.transcriptDone} total={v.sentenceCount} />
                <MiniProgress label="Nhãn đã duyệt" value={v.labelDone} total={v.sentenceCount} />
                <div className="w-[130px] flex justify-end">
                  {done ? (
                    <Link
                      to={`/reviewer/source-video-sample/${v.id}`}
                      className="h-9 px-3.5 rounded-xl type-button whitespace-nowrap inline-flex items-center gap-1.5 border border-[#E5E2D8] text-[#15803D] hover:bg-[#15803D]/5"
                    >
                      <CheckCircle2 className="w-4 h-4" /> Xem lại
                    </Link>
                  ) : (
                    <Link
                      to={`/reviewer/source-video-sample/${v.id}`}
                      className="h-9 px-3.5 rounded-xl type-button whitespace-nowrap inline-flex items-center gap-1.5 text-white hover:opacity-90"
                      style={{ backgroundColor: ACCENT }}
                    >
                      {started ? "Tiếp tục" : "Duyệt"} <ArrowRight className="w-4 h-4" />
                    </Link>
                  )}
                </div>
              </li>
            );
          })}
        </ul>
      </section>
    </div>
  );
}
