import { ArrowRight, CheckCircle2, Clapperboard, ExternalLink, Loader2 } from "lucide-react";
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT } from "../../../../constants/theme";

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";

const formatDuration = (sec) => {
  if (!sec) return "0:00";
  const total = Math.max(0, Math.round(Number(sec) || 0));
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, "0")}`;
};

const formatDeadline = (iso) => {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "—";
  return `${String(d.getDate()).padStart(2, "0")}/${String(d.getMonth() + 1).padStart(2, "0")}/${d.getFullYear()}`;
};

const statusOf = (v) => {
  if (v.status === "Reviewed") return { label: "Đã duyệt xong", cls: "bg-[#15803D]/10 text-[#15803D]" };
  if (v.status === "Reassigned" || v.status === "Cancelled") {
    return { label: "Không còn của bạn", cls: "bg-[#F0EEE6] text-[#9A9CA3]" };
  }
  if ((v.transcriptReviewedCount ?? 0) === 0 && v.status !== "InReview") {
    return { label: "Chưa bắt đầu", cls: "bg-[#F0EEE6] text-[#6E7078]" };
  }
  return { label: "Đang duyệt", cls: "bg-[#2F6FDB]/10 text-[#2357B5]" };
};

function MiniProgress({ label, value, total }) {
  const pct = total ? Math.min(100, (value / total) * 100) : 0;
  return (
    <div className="w-36">
      <div className="flex justify-between gap-2 type-caption text-[#6E7078] dark:text-gray-400 mb-1">
        <span>{label}</span>
        <span className="tabular-nums">{value}/{total}</span>
      </div>
      <div className="h-1.5 rounded-full bg-[#F0EEE6] dark:bg-gray-800 overflow-hidden">
        <div className="h-full rounded-full transition-all" style={{ width: `${pct}%`, backgroundColor: ACCENT }} />
      </div>
    </div>
  );
}

export default function VideoList({
  tasks,
  task,
  onSelectTask,
  videos,
  isLoading,
  isError,
  errorMessage,
  onRetry,
  opening,
  onOpen,
}) {
  const doneCount = videos.filter((v) => v.status === "Reviewed").length;

  return (
    <div className="space-y-3">
      <div className={`${CARD} px-5 py-4 flex flex-wrap items-center justify-between gap-3`}>
        <div className="min-w-0">
          <h1 className="type-card-title text-[#16171C] dark:text-gray-100 truncate">
            {task.description || `Nhiệm vụ duyệt video #${task.taskId}`}
          </h1>
          <p className="mt-0.5 type-meta text-[#6E7078] dark:text-gray-400">
            Hạn {formatDeadline(task.deadline)} · {videos.length} video · {doneCount} đã xong
          </p>
        </div>

        {tasks.length > 1 && (
          <select
            aria-label="Chọn nhiệm vụ video"
            value={task.taskId}
            onChange={(e) => onSelectTask(Number(e.target.value))}
            className="h-9 px-3 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-meta text-[#16171C] dark:text-gray-100 outline-none focus:border-[#15803D]"
          >
            {tasks.map((t) => (
              <option key={t.taskId} value={t.taskId}>
                {t.description || `Nhiệm vụ #${t.taskId}`}
              </option>
            ))}
          </select>
        )}
      </div>

      <section className={CARD}>
        <div className="px-4 py-3 border-b border-[#F0EEE6] dark:border-gray-800 flex items-center justify-between">
          <p className="type-label text-[#16171C] dark:text-gray-100">Video của bạn</p>
          {isLoading && <Loader2 className="w-4 h-4 animate-spin text-[#9A9CA3]" />}
        </div>

        {isLoading ? (
          <div className="py-12 text-center type-meta text-[#6E7078] dark:text-gray-400" role="status">
            Đang tải danh sách video...
          </div>
        ) : isError ? (
          <div className="py-10 px-4 text-center">
            <p className="type-meta text-[#B42318] mb-3">{errorMessage || "Không tải được danh sách video."}</p>
            <button
              type="button"
              onClick={onRetry}
              className="h-8 px-3 rounded-lg border border-[#E5E2D8] type-meta text-[#16171C] hover:bg-[#F7F5EF] cursor-pointer"
            >
              Thử lại
            </button>
          </div>
        ) : videos.length === 0 ? (
          <div className="py-12 text-center type-meta text-[#9A9CA3]">
            Chưa có video nào trong nhiệm vụ này.
          </div>
        ) : (
          <ul className="divide-y divide-[#F0EEE6] dark:divide-gray-800">
            {videos.map((v) => {
              const st = statusOf(v);
              const done = v.status === "Reviewed";
              const openable = v.status === "Queued" || v.status === "InReview";
              const started = (v.transcriptReviewedCount ?? 0) > 0 || v.status === "InReview";
              const busy = opening === v.sourceVideoId;
              const total = v.sentenceCount ?? 0;

              return (
                <li key={v.sourceVideoId} className="px-4 py-3.5 flex flex-wrap items-center gap-x-6 gap-y-3">
                  <span className="w-10 h-10 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] flex items-center justify-center shrink-0">
                    <Clapperboard className="w-5 h-5 text-[#6E7078]" />
                  </span>
                  <div className="min-w-[220px] flex-1">
                    <div className="flex items-center gap-2 mb-0.5 min-w-0">
                      <p className="type-label text-[#16171C] dark:text-gray-100 truncate">
                        {v.title || `Video #${v.sourceVideoId}`}
                      </p>
                      <span className={`h-6 px-2 rounded-md type-caption inline-flex items-center whitespace-nowrap ${st.cls}`}>
                        {st.label}
                      </span>
                    </div>
                    <p className="type-meta text-[#9A9CA3] flex flex-wrap items-center gap-x-1.5">
                      <span>{formatDuration(v.durationSec)}</span>
                      <span>·</span>
                      <span>{total} câu</span>
                      {v.youtubeUrl && (
                        <>
                          <span>·</span>
                          <a
                            href={v.youtubeUrl}
                            target="_blank"
                            rel="noopener noreferrer"
                            className="inline-flex items-center gap-1 hover:text-[#15803D]"
                          >
                            YouTube <ExternalLink className="w-3 h-3" />
                          </a>
                        </>
                      )}
                    </p>
                  </div>

                  <MiniProgress label="Câu đã duyệt" value={v.transcriptReviewedCount ?? 0} total={total} />
                  <MiniProgress label="Nhãn đã duyệt" value={v.labelsReviewedCount ?? 0} total={total} />

                  <div className="w-[110px] shrink-0 flex justify-end">
                    {done ? (
                      <span
                        className="w-full h-8 rounded-lg bg-[#15803D]/10 type-meta font-label whitespace-nowrap inline-flex items-center justify-center gap-1"
                        style={{ color: ACCENT }}
                      >
                        <CheckCircle2 className="w-3.5 h-3.5" /> Đã duyệt
                      </span>
                    ) : openable ? (
                      <button
                        type="button"
                        onClick={() => onOpen(v.sourceVideoId)}
                        disabled={Boolean(opening)}
                        className="w-full h-8 rounded-lg type-meta font-label whitespace-nowrap inline-flex items-center justify-center gap-1 text-white hover:opacity-90 cursor-pointer disabled:opacity-60 disabled:cursor-wait"
                        style={{ backgroundColor: ACCENT }}
                      >
                        {started ? "Tiếp tục" : "Duyệt"}
                        {busy ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <ArrowRight className="w-3.5 h-3.5" />}
                      </button>
                    ) : (
                      <span className="type-caption text-[#9A9CA3] whitespace-nowrap">Không còn của bạn</span>
                    )}
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </section>
    </div>
  );
}
