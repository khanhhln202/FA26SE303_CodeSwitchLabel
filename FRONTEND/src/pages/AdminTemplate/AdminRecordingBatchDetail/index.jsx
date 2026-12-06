import { Fragment, useCallback, useEffect, useMemo, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { toast } from "sonner";
import { ArrowLeft, ChevronDown, ChevronLeft, ChevronRight, ChevronUp, Download, Lock, Play, Search } from "lucide-react";
import { ADMIN_ACCENT } from "../../../constants/theme";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import { adminService } from "../../../services/adminService";
import { SENTENCE_STATUS, computeBatchCounts, isRecording, mapScriptStatusToView, topicName } from "../AdminRecordingBatches/batchHelpers";

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const PAGE_SIZE = 50;
const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");

const GROUPS = [
  { key: "recorded", label: "Đã ghi xong", color: "#2E9E6B" },
  { key: "inTask", label: "Trong nhiệm vụ", color: "#7FA7E6" },
  { key: "locked", label: "Bị khoá", color: "#E0A23B" },
  { key: "available", label: "Sẵn sàng", color: "#C9CCD3" },
];

const CHIP = {
  waiting: "bg-[#0052CC]/[0.08] text-[#0B4FB3] dark:text-[#9DBDF2]",
  pendingReview: "bg-[#FFF1D6] text-[#8B5E0F] dark:bg-[#3A2E14] dark:text-[#F0C46A]",
  recorded: "bg-[#E3F4EA] text-[#1E7A4F] dark:bg-[#173326] dark:text-[#7FD3A6]",
  locked: "bg-[#FFF1D6] text-[#8B5E0F] dark:bg-[#3A2E14] dark:text-[#F0C46A]",
  available: "bg-[#F0EEE7] text-[#6E7078] dark:bg-[#25272E] dark:text-gray-400",
};
const TONE = { danger: "#C2412D", success: "#1E7A4F", warning: "#8B5E0F" };

function batchStatus(b) {
  if (b.rawStatus === "Completed") return { label: "Đã ghi âm xong", cls: CHIP.available };
  if (isRecording(b) || b.rawStatus === "InProgress") return { label: "Đang ghi âm", cls: CHIP.waiting };
  if (b.mergedInto) return { label: "Đã gộp", cls: CHIP.available };
  if (b.counts.recorded === 0) return { label: "Sẵn sàng", cls: CHIP.recorded };
  return { label: "Đã ghi âm xong", cls: CHIP.available };
}

const fakePlay = (e) => {
  e.stopPropagation();
  toast.info("Chưa có bản thu âm cho câu này.");
};

function Expanded({ s }) {
  const hasAudio = s.status === "recorded" || s.status === "pendingReview";
  return (
    <div className="pl-[88px] pr-4 pb-4 pt-1 grid gap-3 lg:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
      <div className="space-y-3">
        <div>
          <p className="type-caption font-label text-[#9A9CA3]">Tiếng Việt tương đương</p>
          <p className="mt-0.5 type-ui text-[#16171C] dark:text-gray-100">{s.vi}</p>
        </div>
        {hasAudio && (
          <button
            type="button"
            onClick={fakePlay}
            className="w-full max-w-[360px] flex items-center gap-2.5 px-3 py-2 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] cursor-pointer hover:border-[#15803D]"
          >
            <span className="w-7 h-7 rounded-full flex items-center justify-center text-white shrink-0" style={{ backgroundColor: ADMIN_ACCENT }}>
              <Play className="w-3.5 h-3.5 ml-0.5" />
            </span>
            <span className="flex-1 h-1 rounded-full bg-[#E5E2D8] dark:bg-gray-700" />
            <span className="type-caption tabular-nums text-[#9A9CA3]">0:04</span>
          </button>
        )}
      </div>
      <div>
        <p className="type-caption font-label text-[#9A9CA3]">Lịch sử câu</p>
        <ol className="mt-1.5 border-l-2 border-[#E5E2D8] dark:border-gray-700 pl-3 space-y-1.5">
          {s.history.map((h, i) => (
            <li key={i} className="type-caption text-[#4A4C53] dark:text-gray-300" style={h.tone ? { color: TONE[h.tone] } : undefined}>
              {h.at && <span className="tabular-nums text-[#9A9CA3] mr-1.5">{h.at}</span>}
              {h.text}
              {h.actor && <span className="text-[#9A9CA3] ml-1.5">· {h.actor}</span>}
            </li>
          ))}
        </ol>
      </div>
    </div>
  );
}

// 2 dòng VI-EN / VI giống trang Quản lý dữ liệu văn bản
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

export default function AdminRecordingBatchDetail() {
  const { batchId } = useParams();
  const [batch, setBatch] = useState(null);
  const [sentences, setSentences] = useState([]);
  const [topics, setTopics] = useState([]);
  const [loadedBatchId, setLoadedBatchId] = useState(null);
  const loading = String(loadedBatchId) !== String(batchId);

  const [group, setGroup] = useState("all");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [openId, setOpenId] = useState(null);

  const loadBatchDetail = useCallback(async (isCancelled = () => false) => {
    try {
      const [batchRes, firstScriptsRes, topicsRes] = await Promise.all([
        adminService.getImportBatchDetail(batchId),
        adminService.getImportBatchScripts(batchId, { page: 1, pageSize: 100 }),
        adminService.getTopics(),
      ]);
      if (isCancelled()) return;

      const activeTopics = (Array.isArray(topicsRes) ? topicsRes : topicsRes?.items || []).filter((t) => t.isActive !== false);
      setTopics(activeTopics);

      let rawScripts = firstScriptsRes?.items || (Array.isArray(firstScriptsRes) ? firstScriptsRes : []);
      const totalScripts = Number(firstScriptsRes?.total ?? rawScripts.length);
      const effectivePageSize = Number(firstScriptsRes?.pageSize || rawScripts.length || 100);
      const totalScriptPages = Number(firstScriptsRes?.totalPages) || Math.ceil(totalScripts / effectivePageSize);
      if (rawScripts.length < totalScripts && totalScriptPages > 1) {
        const extraPages = [];
        for (let p = 2; p <= totalScriptPages; p += 1) {
          extraPages.push(
            adminService.getImportBatchScripts(batchId, { page: p, pageSize: 100 }).catch(() => ({ items: [] }))
          );
        }
        const extraResults = await Promise.all(extraPages);
        if (isCancelled()) return;
        for (const res of extraResults) {
          const items = res?.items || (Array.isArray(res) ? res : []);
          rawScripts = rawScripts.concat(items);
        }
      }

      const mapped = rawScripts.map((item) => {
        const scriptKey = String(item.scriptId ?? item.id);
        const viewStatus = mapScriptStatusToView(item.inventoryStatus || item.status);
        const createdDate = item.createdAt ? item.createdAt.slice(5, 10).split("-").reverse().join("/") : "";
        const apiHistory = Array.isArray(item.history) && item.history.length > 0
          ? item.history.map((h) => {
              const rawHistoryText = h.details || h.text || h.description || h.action || "";
              const historyText = rawHistoryText
                .replace(/Nhập vào Wave\b/gi, "Nhập vào đợt")
                .replace(/Thêm vào T-\d+\s*/gi, "Thêm vào nhiệm vụ ");
              const historyType = String(h.type || "");
              const inferredTone =
                h.tone ||
                (historyType === "Flag" ||
                historyType === "Report" ||
                historyType === "Proposal" ||
                /báo lỗi|từ chối|rejected/i.test(historyText)
                  ? "danger"
                  : /duyệt đạt|approved|accepted/i.test(historyText)
                    ? "success"
                    : /edited|pending/i.test(historyText)
                      ? "warning"
                      : undefined);
              return {
                at: h.at ? String(h.at).slice(5, 10).split("-").reverse().join("/") : "",
                text: historyText,
                actor: h.actor || h.actorName || h.userName || "",
                tone: inferredTone,
              };
            })
          : [{ at: createdDate, text: "Nhập vào kho", actor: "" }];

        return {
          id: scriptKey,
          tagged: item.csContent,
          vi: item.viContent?.replace(/\[(vi|en)\]/g, "") || "",
          viTagged: item.viContent || "",
          domain: item.domain,
          status: viewStatus,
          task: item.taskName || (item.taskId != null ? `Task T-${item.taskId}` : null),
          speaker: item.speakerName || null,
          reviewer: item.reviewerName || null,
          reason: item.errorReason || item.rejectionReason || null,
          attempt: item.attempt || 1,
          history: apiHistory,
        };
      });

      const target = Number(batchRes.scriptCount ?? mapped.length);
      const computed = computeBatchCounts(rawScripts, target);

      setSentences(mapped);
      setBatch({
        batchId: batchRes.batchId,
        batchName: batchRes.batchName,
        fileName: batchRes.fileName,
        domain: mapped[0]?.domain || "",
        mergedInto: null,
        createdAt: batchRes.createdAt || new Date().toISOString(),
        counts: computed,
      });
    } catch (err) {
      if (!isCancelled()) {
        toast.error(err?.response?.data?.detail || err?.response?.data?.title || "Không tải được chi tiết đợt.");
        setBatch(null);
      }
    } finally {
      if (!isCancelled()) setLoadedBatchId(String(batchId));
    }
  }, [batchId]);

  useEffect(() => {
    let cancelled = false;
    Promise.resolve().then(() => {
      if (!cancelled) loadBatchDetail(() => cancelled);
    });
    return () => {
      cancelled = true;
    };
  }, [loadBatchDetail]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return sentences.filter((s) => {
      if (group !== "all" && SENTENCE_STATUS[s.status].group !== group) return false;
      if (!q) return true;
      return [String(s.id), s.tagged.replace(/\[(vi|en)\]/g, ""), s.vi, s.speaker || "", s.task || ""].some((v) => v.toLowerCase().includes(q));
    });
  }, [sentences, group, query]);

  if (loading) {
    return <div className="p-6 type-ui text-[#6E7078]">Đang tải dữ liệu đợt...</div>;
  }

  if (!batch) {
    return (
      <div className="p-6 type-ui text-[#6E7078]">
        Không tìm thấy đợt này.{" "}
        <Link to="/admin/recording-batches" className="underline" style={{ color: ADMIN_ACCENT }}>
          Về kho câu
        </Link>
      </div>
    );
  }

  const total = sentences.length;
  const pages = Math.max(1, Math.ceil(filtered.length / PAGE_SIZE));
  const current = Math.min(page, pages);
  const rows = filtered.slice((current - 1) * PAGE_SIZE, current * PAGE_SIZE);
  const status = batchStatus(batch);

  const chooseGroup = (key) => {
    setGroup((g) => (g === key ? "all" : key));
    setPage(1);
    setOpenId(null);
  };

  const handleExportCsv = () => {
    const header = "scriptId,csContent,viContent,status\n";
    const body = filtered
      .map((s) => [s.id, `"${s.tagged.replace(/"/g, '""')}"`, `"${s.vi.replace(/"/g, '""')}"`, SENTENCE_STATUS[s.status]?.label || s.status].join(","))
      .join("\n");
    const blob = new Blob(["\uFEFF" + header + body], { type: "text/csv;charset=utf-8;" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = `${batch.batchName || `batch-${batch.batchId}`}.csv`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const tabCls = (active) =>
    `h-8 px-3 rounded-lg inline-flex items-center gap-1.5 type-meta whitespace-nowrap cursor-pointer transition-colors ${
      active ? "bg-[#15803D]/[0.08] text-[#15803D] dark:text-[#86EFAC] font-label" : "text-[#6E7078] dark:text-gray-400 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
    }`;

  return (
    <div className="w-full h-full flex flex-col gap-2.5 text-left font-sans p-1 overflow-auto">
      <div className="shrink-0 flex flex-wrap items-end justify-between gap-3 px-1">
        <div className="min-w-0">
          <Link to="/admin/recording-batches" className="inline-flex items-center gap-1 type-meta text-[#6E7078] dark:text-gray-400 hover:underline">
            <ArrowLeft className="w-3.5 h-3.5" /> Kho câu theo đợt nhập
          </Link>
          <div className="mt-1 flex items-center gap-2 flex-wrap">
            <h1 className="type-section text-[#16171C] dark:text-gray-100">{batch.batchName}</h1>
            <span className={`px-2 py-0.5 rounded-md type-caption font-label ${status.cls}`}>{status.label}</span>
          </div>
          <p className="mt-0.5 type-caption text-[#9A9CA3]">
            {batch.fileName ? `${batch.fileName} · ` : ""}{fmt(total)} câu · {topicName(batch.domain, topics)} · nhập {batch.createdAt.slice(0, 10).split("-").reverse().join("/")}
          </p>
        </div>
        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={handleExportCsv}
            className="h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 inline-flex items-center gap-1.5 cursor-pointer"
          >
            <Download className="w-4 h-4" /> Xuất CSV
          </button>
        </div>
      </div>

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
              placeholder="Tìm câu, mã câu, speaker hoặc nhiệm vụ"
              className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]"
            />
          </label>
        </div>

        <div className="flex-1 min-h-0 overflow-auto">
          <table className="w-full min-w-[1080px] text-left border-collapse type-ui">
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label text-[#9A9CA3] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800 sticky top-0 z-10">
                <th className="pl-4 pr-2 py-2 w-[88px]">Mã</th>
                <th className="px-2 py-2 w-[35%]">Nội dung câu</th>
                <th className="px-2 py-2 w-[35%]">Gắn nhãn [vi] [en]</th>
                <th className="px-2 py-2 w-[110px]">Trạng thái</th>
                <th className="pr-4 py-2 w-[48px]" aria-label="Thao tác" />
              </tr>
            </thead>
            <tbody>
              {rows.map((s) => {
                const open = openId === s.id;
                const playable = s.status === "recorded";
                return (
                  <Fragment key={s.id}>
                    <tr
                      onClick={() => setOpenId(open ? null : s.id)}
                      aria-expanded={open}
                      className={`border-b border-[#EFEDE6] dark:border-gray-800 cursor-pointer transition-colors ${
                        open ? "bg-[#F7F5EF] dark:bg-[#25272E] border-b-0" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"
                      }`}
                    >
                      <td className="pl-4 pr-2 py-2.5 tabular-nums text-[#9A9CA3] type-meta">
                        #{s.id}
                      </td>
                      {/* Cặp câu dạng đọc (từ tiếng Anh tô màu) */}
                      <td className="px-2 py-2.5 align-middle">
                        <PairLines
                          cs={<CodeSwitchText transcript={s.tagged} accent={ADMIN_ACCENT} />}
                          vi={s.vi}
                        />
                      </td>
                      {/* Cặp câu đầy đủ thẻ [vi] [en] như trong file nhập */}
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
                            onClick={fakePlay}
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
                          <Expanded s={s} />
                        </td>
                      </tr>
                    )}
                  </Fragment>
                );
              })}
              {rows.length === 0 && (
                <tr>
                  <td colSpan={5} className="px-4 py-10 text-center type-ui text-[#9A9CA3]">
                    Không có câu nào khớp bộ lọc.
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>

        <div className="shrink-0 px-4 py-2.5 flex items-center justify-between border-t border-[#E5E2D8] dark:border-gray-800 type-meta text-[#6E7078] dark:text-gray-400">
          <span className="tabular-nums">
            {filtered.length === 0 ? "0" : `${fmt((current - 1) * PAGE_SIZE + 1)}–${fmt(Math.min(current * PAGE_SIZE, filtered.length))}`} / {fmt(filtered.length)} câu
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
