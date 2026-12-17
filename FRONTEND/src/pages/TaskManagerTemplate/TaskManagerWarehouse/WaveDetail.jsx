import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { ArrowLeft, ChevronDown, ChevronLeft, ChevronRight, ChevronUp, Loader2, Lock, Pause, Play, Search } from "lucide-react";
import { ADMIN_ACCENT } from "../../../constants/theme";
import { getTopicsApi } from "../../../services/configApi";
import { WAREHOUSE_KEYS, apiMessage, warehouseService } from "../../../services/warehouseService";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import { STOCK_PARTS as GROUPS, fmt, formatDate, toWaveRow, topicName, totalOf, waveStatus } from "./warehouseHelpers";

/**
 * Chi tiết 1 đợt trong Kho câu của Task Manager (bản mẫu: AdminBatchDetailSample). Nối API thật.
 * Bình thường tải từng trang câu; khi lọc / tìm mới tải đủ câu của đợt vì API chưa lọc được.
 */

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const PAGE_SIZE = 50;
const CHIP = {
  waiting: "bg-[#0052CC]/[0.08] text-[#0B4FB3] dark:text-[#9DBDF2]",
  pendingReview: "bg-[#FFF1D6] text-[#8B5E0F] dark:bg-[#3A2E14] dark:text-[#F0C46A]",
  recorded: "bg-[#E3F4EA] text-[#1E7A4F] dark:bg-[#173326] dark:text-[#7FD3A6]",
  locked: "bg-[#FFF1D6] text-[#8B5E0F] dark:bg-[#3A2E14] dark:text-[#F0C46A]",
  available: "bg-[#F0EEE7] text-[#6E7078] dark:bg-[#25272E] dark:text-gray-400",
};
const TONE = { danger: "#C2412D", success: "#1E7A4F", warning: "#8B5E0F" };

const SENTENCE_STATUS = {
  waiting: { label: "Chờ ghi âm", group: "inTask" },
  // Câu có bản ghi chờ duyệt được API đếm vào "Đã ghi xong"
  pendingReview: { label: "Chờ duyệt", group: "recorded" },
  recorded: { label: "Đã ghi xong", group: "recorded" },
  locked: { label: "Bị khoá", group: "locked" },
  available: { label: "Sẵn sàng", group: "available" },
};
const INVENTORY = { Waiting: "waiting", PendingReview: "pendingReview", Recorded: "recorded", Locked: "locked", Available: "available" };
const VARIANT = { CodeSwitching: "VI-EN", PureVietnamese: "VI" };
const RECORDING_STATUS = { Approved: "Đạt", PendingReview: "Chờ duyệt", Rejected: "Không đạt", QcFailed: "Trượt kiểm tra tự động" };
const plain = (text) => (text || "").replace(/\[(vi|en)\]/gi, "").replace(/\s+/g, " ").trim();

// Lịch sử từ API là câu chữ có mã tiếng Anh -> đổi các mã hay gặp sang tiếng Việt
const HISTORY_WORDS = [
  [/Nhập vào Wave\b/g, "Nhập vào đợt"],
  [/\bCodeSwitching\b/g, "VI-EN"],
  [/\bPureVietnamese\b/g, "VI"],
  [/\b(Approved|Accepted)\b/g, "đạt"],
  [/\bRejected\b/g, "không đạt"],
  [/\bPendingReview\b/g, "chờ duyệt"],
  [/\bQcFailed\b/g, "trượt kiểm tra tự động"],
  [/\bPending\b/g, "chờ xử lý"],
  [/\bCompleted\b/g, "đã xong"],
  [/\bBuffer\b/g, "dự phòng"],
  [/\bReported\b/g, "bị báo lỗi"],
  [/\bSkipped\b/g, "bỏ qua"],
];
const historyTone = (h) => {
  if (h.type === "Proposal" || /\bReported\b/.test(h.details)) return "warning";
  if (/\b(Rejected|QcFailed)\b/.test(h.details)) return "danger";
  if (/\b(Approved|Accepted)\b/.test(h.details)) return "success";
  return undefined;
};

// ImportBatchScriptDto -> 1 dòng câu
const toSentence = (s) => {
  const unvalidated = s.status === "PendingValidation";
  return {
    id: s.scriptId,
    tagged: s.csContent || "",
    vi: plain(s.viContent),
    viTagged: /\[vi\]/i.test(s.viContent || "") ? s.viContent : `[vi]${s.viContent || ""}`,
    status: INVENTORY[s.inventoryStatus] || "available",
    // Câu chưa duyệt nội dung được API đếm vào "Bị khoá"
    group: unvalidated ? "locked" : SENTENCE_STATUS[INVENTORY[s.inventoryStatus] || "available"].group,
    hasAudio: !unvalidated && ["Recorded", "PendingReview"].includes(s.inventoryStatus),
    speaker: s.speakerName || "",
    task: s.taskName || "",
    history: [...(s.history || [])]
      .sort((a, b) => new Date(a.at) - new Date(b.at))
      .map((h) => ({
        at: formatDate(h.at).slice(0, 5),
        text: HISTORY_WORDS.reduce((text, [from, to]) => text.replace(from, to), h.details || ""),
        actor: h.actor,
        tone: historyTone(h),
      })),
  };
};

// Phát 1 bản ghi tại 1 thời điểm cho cả trang
function useRecordingPlayer() {
  const audioRef = useRef(null);
  const requestRef = useRef(0);
  const [playingId, setPlayingId] = useState(null);

  const stop = useCallback(() => {
    requestRef.current += 1;
    audioRef.current?.pause();
    audioRef.current = null;
    setPlayingId(null);
  }, []);
  useEffect(
    () => () => {
      requestRef.current += 1;
      audioRef.current?.pause();
    },
    []
  );

  const play = useCallback(
    async (recordingId) => {
      stop();
      const request = requestRef.current;
      setPlayingId(recordingId);
      try {
        const { url } = await warehouseService.getAudioUrl(recordingId);
        if (requestRef.current !== request) return;
        const audio = new Audio(url);
        audioRef.current = audio;
        audio.onended = () => setPlayingId(null);
        await audio.play();
      } catch (err) {
        if (requestRef.current !== request) return;
        setPlayingId(null);
        toast.error(apiMessage(err, "Không phát được bản ghi."));
      }
    },
    [stop]
  );
  return { playingId, play, stop };
}

const recordingsQuery = (scriptId) => ({
  queryKey: ["manager-script-recordings", scriptId],
  queryFn: () => warehouseService.getScriptRecordings(scriptId),
});

function Recordings({ scriptId, player }) {
  const { data, isPending, isError } = useQuery(recordingsQuery(scriptId));
  if (isPending) return <p className="type-caption text-[#9A9CA3]">Đang tải bản ghi...</p>;
  if (isError) return <p className="type-caption text-[#9A9CA3]">Không tải được bản ghi.</p>;
  if (data.length === 0) return <p className="type-caption text-[#9A9CA3]">Chưa có bản ghi.</p>;
  return (
    <ul className="space-y-1.5">
      {data.map((r) => {
        const playing = player.playingId === r.recordingId;
        const label = VARIANT[r.sentenceVariant] || r.sentenceVariant;
        return (
          <li key={r.recordingId}>
            <button
              type="button"
              onClick={() => (playing ? player.stop() : player.play(r.recordingId))}
              aria-label={`${playing ? "Dừng" : "Nghe"} bản ghi ${label}`}
              className="w-full max-w-[360px] flex items-center gap-2.5 px-3 py-2 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] cursor-pointer hover:border-[#15803D]"
            >
              <span className="w-7 h-7 rounded-full flex items-center justify-center text-white shrink-0" style={{ backgroundColor: ADMIN_ACCENT }}>
                {playing ? <Pause className="w-3.5 h-3.5" /> : <Play className="w-3.5 h-3.5 ml-0.5" />}
              </span>
              <span className="type-caption font-label text-[#16171C] dark:text-gray-100">{label}</span>
              <span className="flex-1 text-left type-caption text-[#9A9CA3]">{RECORDING_STATUS[r.status] || r.status}</span>
              <span className="type-caption tabular-nums text-[#9A9CA3]">{Number(r.durationSec || 0).toFixed(1)} giây</span>
            </button>
          </li>
        );
      })}
    </ul>
  );
}

// 2 dòng VI-EN / VI giống trang chi tiết kho thật của Admin
function PairLines({ cs, vi }) {
  return (
    <div className="space-y-0.5">
      <div className="flex items-start gap-2">
        <span
          style={{ background: `${ADMIN_ACCENT}1A`, color: ADMIN_ACCENT }}
          className="w-11 shrink-0 rounded text-center text-caption leading-4 font-label mt-0.5"
        >
          VI-EN
        </span>
        <p className="break-words type-ui text-[#16171C] dark:text-gray-100 leading-snug">{cs}</p>
      </div>
      <div className="flex items-start gap-2">
        <span className="w-11 shrink-0 rounded text-center text-caption leading-4 font-label mt-0.5 bg-[#F0EEE6] text-[#6E7078] dark:bg-[#25272E] dark:text-gray-400">
          VI
        </span>
        <p className="break-words type-ui text-[#16171C] dark:text-gray-300 leading-snug">{vi}</p>
      </div>
    </div>
  );
}

function Expanded({ s, player }) {
  return (
    <div className="pl-[88px] pr-4 pb-4 pt-1 grid gap-3 lg:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
      <div className="space-y-3">
        <div>
          <p className="type-caption font-label text-[#9A9CA3]">Tiếng Việt tương đương</p>
          <p className="mt-0.5 type-ui text-[#16171C] dark:text-gray-100">{s.vi}</p>
        </div>
        {s.hasAudio && <Recordings scriptId={s.id} player={player} />}
      </div>
      <div>
        <p className="type-caption font-label text-[#9A9CA3]">Lịch sử câu</p>
        <ol className="mt-1.5 border-l-2 border-[#E5E2D8] dark:border-gray-700 pl-3 space-y-1.5">
          {s.history.map((h, i) => (
            <li key={i} className="type-caption text-[#4A4C53] dark:text-gray-300" style={h.tone ? { color: TONE[h.tone] } : undefined}>
              {h.at && <span className="tabular-nums text-[#9A9CA3] mr-1.5">{h.at}</span>}
              {h.text}
              {h.actor && <span className="text-[#9A9CA3]"> · {h.actor}</span>}
            </li>
          ))}
        </ol>
      </div>
    </div>
  );
}

export default function TaskManagerWaveDetail() {
  const { waveId } = useParams();
  const [group, setGroup] = useState("all");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [openId, setOpenId] = useState(null);
  const player = useRecordingPlayer();
  const queryClient = useQueryClient();

  // Số câu theo trạng thái chỉ có trong danh sách đợt nên lấy chung cache với trang Kho câu
  const wavesQuery = useQuery({ queryKey: WAREHOUSE_KEYS.waves, queryFn: warehouseService.getAllWaves });
  const { data: topics } = useQuery({ queryKey: WAREHOUSE_KEYS.topics, queryFn: getTopicsApi });
  const batch = useMemo(() => {
    const waves = wavesQuery.data || [];
    const wave = waves.find((w) => String(w.waveId) === waveId);
    return wave ? toWaveRow(wave, new Map(waves.map((w) => [w.waveId, w.waveName]))) : null;
  }, [wavesQuery.data, waveId]);

  const q = query.trim().toLowerCase();
  const filtering = group !== "all" || q !== "";
  const allQuery = useQuery({
    queryKey: [...WAREHOUSE_KEYS.scripts(waveId), "all"],
    queryFn: () => warehouseService.getAllWaveScripts(waveId),
    enabled: !!batch && filtering,
  });
  const pageQuery = useQuery({
    queryKey: [...WAREHOUSE_KEYS.scripts(waveId), "page", page],
    queryFn: () => warehouseService.getWaveScripts(waveId, { page, pageSize: PAGE_SIZE }),
    enabled: !!batch && !filtering,
  });
  const scriptsQuery = filtering ? allQuery : pageQuery;

  const filtered = useMemo(() => {
    if (!filtering) return [];
    return (allQuery.data || []).map(toSentence).filter((s) => {
      if (group !== "all" && s.group !== group) return false;
      if (!q) return true;
      return [s.id, plain(s.tagged), s.vi, s.speaker, s.task].some((v) => v.toLowerCase().includes(q));
    });
  }, [allQuery.data, filtering, group, q]);

  const backLink = (
    <Link to="/task-manager/sentence-warehouse" className="inline-flex items-center gap-1 type-meta text-[#6E7078] dark:text-gray-400 hover:underline">
      <ArrowLeft className="w-3.5 h-3.5" /> Kho câu
    </Link>
  );

  if (!batch) {
    return (
      <div className="p-6 space-y-2 type-ui text-[#6E7078]">
        {backLink}
        <p>{wavesQuery.isPending ? "Đang tải đợt..." : wavesQuery.isError ? apiMessage(wavesQuery.error, "Không tải được đợt.") : "Không tìm thấy đợt này hoặc bạn không phụ trách."}</p>
      </div>
    );
  }

  const total = totalOf(batch.counts);
  const matchCount = filtering ? filtered.length : pageQuery.data?.total ?? total;
  const pages = Math.max(1, Math.ceil(matchCount / PAGE_SIZE));
  const current = Math.min(page, pages);
  const rows = filtering ? filtered.slice((current - 1) * PAGE_SIZE, current * PAGE_SIZE) : (pageQuery.data?.items || []).map(toSentence);
  const status = waveStatus(batch);

  // Nút nghe nhanh ở hàng: ưu tiên bản VI-EN đã đạt
  const quickPlay = async (e, scriptId) => {
    e.stopPropagation();
    try {
      const list = await queryClient.fetchQuery(recordingsQuery(scriptId));
      const score = (r) => (r.sentenceVariant === "CodeSwitching" ? 2 : 0) + (r.status === "Approved" ? 1 : 0);
      const best = [...list].sort((a, b) => score(b) - score(a))[0];
      if (best) player.play(best.recordingId);
      else toast.info("Câu này chưa có bản ghi.");
    } catch (err) {
      toast.error(apiMessage(err, "Không tải được bản ghi."));
    }
  };

  const chooseGroup = (key) => {
    setGroup((g) => (g === key ? "all" : key));
    setPage(1);
    setOpenId(null);
  };

  const tabCls = (active) =>
    `h-8 px-3 rounded-lg inline-flex items-center gap-1.5 type-meta whitespace-nowrap cursor-pointer transition-colors ${
      active ? "bg-[#15803D]/[0.08] text-[#15803D] dark:text-[#86EFAC] font-label" : "text-[#6E7078] dark:text-gray-400 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
    }`;

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-auto">

      {/* Đầu trang */}
      <div className="shrink-0 flex flex-wrap items-end justify-between gap-3 px-1">
        <div className="min-w-0">
          {backLink}
          <div className="mt-1 flex items-center gap-2 flex-wrap">
            <h1 className="type-section text-[#16171C] dark:text-gray-100">{batch.batchName}</h1>
            <span className="px-2 py-0.5 rounded-md type-caption font-label" style={{ background: status.bg, color: status.color }}>{status.label}</span>
          </div>
          <p className="mt-0.5 type-caption text-[#9A9CA3]">
            {fmt(total)} câu · {topicName(batch.domain, topics)} · tạo {formatDate(batch.createdAt)}
            {batch.mergedInto && ` · đã gộp vào "${batch.mergedInto}"`}
          </p>
        </div>
      </div>

      {/* Thanh tồn kho kiêm bộ lọc */}
      <div className={`${CARD} shrink-0 px-4 py-3`}>
        <div className="flex h-2.5 rounded-full overflow-hidden gap-[2px]" role="group" aria-label="Lọc theo phần tồn kho">
          {GROUPS.filter((g) => batch.counts[g.key] > 0).map((g) => (
            <button
              key={g.key}
              type="button"
              onClick={() => chooseGroup(g.key)}
              title={`${g.label}: ${fmt(batch.counts[g.key])} câu`}
              aria-label={`Lọc ${g.label}`}
              className="h-full cursor-pointer transition-opacity min-w-[4px]"
              style={{ flex: batch.counts[g.key], backgroundColor: g.color, opacity: group === "all" || group === g.key ? 1 : 0.3 }}
            />
          ))}
        </div>
        <div className="mt-2.5 flex flex-wrap gap-1" role="tablist">
          <button type="button" role="tab" aria-selected={group === "all"} onClick={() => chooseGroup("all")} className={tabCls(group === "all")}>
            Tất cả <span className="tabular-nums">{fmt(total)}</span>
          </button>
          {GROUPS.map((g) => (
            <button key={g.key} type="button" role="tab" aria-selected={group === g.key} onClick={() => chooseGroup(g.key)} className={tabCls(group === g.key)}>
              <span className="w-2 h-2 rounded-full" style={{ backgroundColor: g.color }} />
              {g.label} <span className="tabular-nums">{fmt(batch.counts[g.key])}</span>
            </button>
          ))}
        </div>
      </div>

      {/* Danh sách câu */}
      <div className={`${CARD} flex-1 min-h-[360px] flex flex-col overflow-hidden`}>
        <div className="shrink-0 px-4 py-3 border-b border-[#E5E2D8] dark:border-gray-800">
          <label className="relative block max-w-md">
            <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-[#9A9CA3]" />
            <input
              value={query}
              onChange={(e) => {
                setQuery(e.target.value);
                setPage(1);
              }}
              placeholder="Tìm câu, mã câu, speaker hoặc task"
              className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]"
            />
          </label>
        </div>

        <div className="flex-1 min-h-0 overflow-auto">
          <table className="w-full min-w-[1080px] text-left border-collapse type-ui">
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 sticky top-0 z-10">
                <th className="pl-4 pr-2 py-2 w-[120px]">Mã</th>
                <th className="px-2 py-2 w-[35%]">Nội dung câu</th>
                <th className="px-2 py-2 w-[35%]">Gắn nhãn [vi] [en]</th>
                <th className="px-2 py-2 w-[110px]">Trạng thái</th>
                <th className="pr-4 py-2 w-[48px]" aria-label="Thao tác" />
              </tr>
            </thead>
            <tbody>
              {rows.map((s) => {
                const open = openId === s.id;
                const playable = s.hasAudio;
                return (
                  <Fragment key={s.id}>
                    <tr
                      onClick={() => setOpenId(open ? null : s.id)}
                      aria-expanded={open}
                      className={`border-b border-[#EFEDE6] dark:border-gray-800 cursor-pointer transition-colors ${
                        open ? "bg-[#F7F5EF] dark:bg-[#25272E] border-b-0" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"
                      }`}
                    >
                      <td className="pl-4 pr-2 py-2.5 tabular-nums text-[#9A9CA3] type-meta break-all">{s.id}</td>
                      {/* Cặp câu dạng đọc (từ tiếng Anh tô màu) */}
                      <td className="px-2 py-2.5 align-middle">
                        <PairLines cs={<CodeSwitchText transcript={s.tagged} accent={ADMIN_ACCENT} />} vi={s.vi} />
                      </td>
                      {/* Cặp câu đầy đủ thẻ [vi] [en] */}
                      <td className="px-2 py-2.5 align-middle">
                        <PairLines cs={s.tagged} vi={s.viTagged} />
                      </td>
                      <td className="px-2 py-2.5">
                        <span className={`inline-flex items-center gap-1 px-2 py-0.5 rounded-md type-caption font-label whitespace-nowrap ${CHIP[s.status]}`}>
                          {s.status === "locked" && <Lock className="w-3 h-3" />}
                          {SENTENCE_STATUS[s.status].label}
                        </span>
                      </td>
                      <td className="pr-4 py-2.5 text-right">
                        {playable && !open ? (
                          <button
                            type="button"
                            onClick={(e) => quickPlay(e, s.id)}
                            aria-label="Nghe bản ghi"
                            className="w-7 h-7 rounded-full border border-[#E5E2D8] dark:border-gray-700 inline-flex items-center justify-center text-[#6E7078] hover:border-[#15803D] hover:text-[#15803D] cursor-pointer"
                          >
                            <Play className="w-3 h-3 ml-0.5" />
                          </button>
                        ) : open ? (
                          <ChevronUp className="w-4 h-4 inline text-[#9A9CA3]" />
                        ) : (
                          <ChevronDown className="w-4 h-4 inline text-[#9A9CA3]" />
                        )}
                      </td>
                    </tr>
                    {open && (
                      <tr className="bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#EFEDE6] dark:border-gray-800">
                        <td colSpan={5}>
                          <Expanded s={s} player={player} />
                        </td>
                      </tr>
                    )}
                  </Fragment>
                );
              })}
              {rows.length === 0 && (
                <tr>
                  <td colSpan={5} className="px-4 py-10 text-center type-ui text-[#9A9CA3]">
                    {scriptsQuery.isPending ? (
                      <span role="status" className="inline-flex items-center gap-2">
                        <Loader2 className="w-4 h-4 animate-spin" /> {filtering ? "Đang tải đủ câu của đợt để lọc..." : "Đang tải câu..."}
                      </span>
                    ) : scriptsQuery.isError ? (
                      <>
                        {apiMessage(scriptsQuery.error, "Không tải được danh sách câu.")}{" "}
                        <button type="button" onClick={() => scriptsQuery.refetch()} className="underline cursor-pointer" style={{ color: ADMIN_ACCENT }}>Thử lại</button>
                      </>
                    ) : filtering ? (
                      "Không có câu nào khớp bộ lọc."
                    ) : (
                      "Đợt này chưa có câu nào."
                    )}
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>

        <div className="shrink-0 px-4 py-2.5 flex items-center justify-between border-t border-[#E5E2D8] dark:border-gray-800 type-meta text-[#6E7078] dark:text-gray-400">
          <span className="tabular-nums">
            {matchCount === 0 ? "0" : `${fmt((current - 1) * PAGE_SIZE + 1)}–${fmt(Math.min(current * PAGE_SIZE, matchCount))}`} / {fmt(matchCount)} câu
          </span>
          <div className="flex items-center gap-1">
            <button
              type="button"
              disabled={current <= 1}
              onClick={() => setPage(current - 1)}
              aria-label="Trang trước"
              className="w-8 h-8 rounded-lg inline-flex items-center justify-center hover:bg-[#F7F5EF] dark:hover:bg-[#25272E] disabled:opacity-40 cursor-pointer disabled:cursor-default"
            >
              <ChevronLeft className="w-4 h-4" />
            </button>
            <span className="tabular-nums px-1">
              Trang {current} / {pages}
            </span>
            <button
              type="button"
              disabled={current >= pages}
              onClick={() => setPage(current + 1)}
              aria-label="Trang sau"
              className="w-8 h-8 rounded-lg inline-flex items-center justify-center hover:bg-[#F7F5EF] dark:hover:bg-[#25272E] disabled:opacity-40 cursor-pointer disabled:cursor-default"
            >
              <ChevronRight className="w-4 h-4" />
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}