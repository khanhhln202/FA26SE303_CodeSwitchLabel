// Điều phối nhiệm vụ (mẫu): chép từ TaskManagerCoordination, chia giai đoạn: ghi âm 4 giai đoạn, câu đóng góp 2 giai đoạn.
// Chỉ là giao diện: dữ liệu ở mockData.js, luật ở stageLogic.js, không gọi API, tải lại trang là về ban đầu.
import { Fragment, useState } from "react";
import { toast } from "sonner";
import { AlertCircle, ArrowRight, CalendarPlus, Check, ChevronDown, Clapperboard, Mic, PencilLine, Plus, Search, ShieldCheck, Trash2, Users } from "lucide-react";
import Pagination from "../../../components/Pagination/Pagination";
import { TASK_MANAGER_ACCENT } from "../../../constants/theme";
import { CARD, DeadlineCell, FilterDropdown, PeopleSection, POP_CSS, ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import RenameTaskDialog from "../../AdminTemplate/AdminAssignTasks/RenameTaskDialog";
import { DONE, REVIEW, TYPE_ICON, TYPE_LABEL, VIDEO_STATUS, statusOf } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import ExtendDialog from "../TaskManagerReceivedTasks/ExtendDialog";
import SplitTaskDialog from "../TaskManagerReceivedTasks/SplitTaskDialog";
import VideoSplitDialog from "../TaskManagerReceivedTasks/VideoSplitDialog";
import { FREE_VIDEOS, REVIEWERS, SPEAKERS, TOPICS, WAREHOUSES, buildTasks, sentenceOf } from "./mockData";
import ContributionPanel from "./ContributionPanels";
import { AdvanceDialog, ContributionSplitDialog, CreateTaskDialog, Dialog, ExtendStageDialog } from "./StageDialogs";
import StagePanel from "./StagePanels";
import StageTimeline, { StageMini } from "./StageTimeline";
import {
  STAGES, actionOf, advance, assignCovers, assignRedo, coversOf, dmy, fmt, handledOf, hasStages, lastStage, nextLabel, progressOf, reportsWaiting, stageNameOf, undoCover, undoRedo,
} from "./stageLogic";
import { DANGER_BTN, GHOST_BTN, PRIMARY_BTN } from "./styles";

const isRecording = (t) => t.taskType === "Recording";
const isStaged = hasStages; // ghi âm và câu đóng góp chia giai đoạn, video thì không
const unsplit = (t) => (isRecording(t) ? !t.speakers.length : t.taskType === "Contribution" && !t.assignees.length);

// Hộp chia việc / đổi tên dùng chung với trang thật nên cần đúng dạng dữ liệu của trang thật
const asRealTask = (t) =>
  isRecording(t)
    ? {
        ...t,
        startDate: t.schedule.start,
        deadline: t.schedule.reserveEnd,
        progress: { targetQty: t.target, done: t.speakers.reduce((n, s) => n + handledOf(s), 0) },
        assignees: t.speakers.map((s) => ({ userId: s.userId, fullName: s.fullName, targetQty: s.quota, done: handledOf(s) })),
        reviewers: t.reviewers.map((r) => ({ ...r, targetQty: t.target, done: 0 })),
      }
    : t;

function ActionChip({ action, closed, short }) {
  if (closed && short > 0) return <span className="type-meta text-[#8B5E0F] dark:text-[#F4C46A]">Chốt thiếu {fmt(short)} câu</span>;
  if (closed) return <span className="type-meta text-[#1E7A4F] dark:text-[#7FD3A6] inline-flex items-center gap-1"><Check className="w-3.5 h-3.5" /> Hoàn thành</span>;
  if (!action) return <span className="type-meta text-[#6E7078] dark:text-gray-400">Đang chạy</span>;
  const must = action.level === "must";
  return (
    <span className={`inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full type-caption font-label whitespace-nowrap ${must ? "bg-[#FDECEC] text-[#B42318] dark:bg-[#3A1A1A] dark:text-[#F59B9B]" : "bg-[#FEF6E7] text-[#8B5E0F] dark:bg-[#332710] dark:text-[#F4C46A]"}`}>
      <span className="w-1.5 h-1.5 rounded-full bg-current" /> {action.label}
    </span>
  );
}

// Nhiệm vụ không chia giai đoạn (câu đóng góp, video) giữ phần mở rộng như trang thật
function SimpleDetail({ task }) {
  return (
    <div className="grid gap-3 lg:grid-cols-2">
      {task.taskType === "Video" ? (
        <div className="rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] px-3.5 py-3">
          <p className="type-meta font-label text-[#16171C] dark:text-gray-100 inline-flex items-center gap-1.5"><Clapperboard className="w-3.5 h-3.5 text-[#3C3489]" /> Video hội thoại</p>
          <ul className="mt-2.5 space-y-2">
            {task.videos.map((v) => (
              <li key={v.sourceVideoId} className="grid grid-cols-[minmax(0,1fr)_auto_auto_auto] items-center gap-3 type-meta">
                <span className="truncate text-[#16171C] dark:text-gray-200">{v.title}</span>
                <span className="text-[#6E7078]">{v.sentenceCount} câu</span>
                <span className="text-[#6E7078] dark:text-gray-400">{v.reviewerName || "Chưa giao"}</span>
                <span className={`px-1.5 py-px rounded type-caption ${VIDEO_STATUS[v.status].cls}`}>{VIDEO_STATUS[v.status].label}</span>
              </li>
            ))}
          </ul>
        </div>
      ) : (
        <PeopleSection title="Speaker viết câu" icon={Mic} iconColor={DONE} color={DONE} people={task.assignees} empty="Chưa chia cho speaker nào." />
      )}
      <PeopleSection title="Reviewer duyệt" icon={ShieldCheck} iconColor={REVIEW} color={REVIEW} people={task.reviewers} empty="Chưa giao reviewer nào." />
    </div>
  );
}

export default function TaskManagerCoordinationSample() {
  const [tasks, setTasks] = useState(buildTasks);
  const [stageFilter, setStageFilter] = useState("all");
  const [typeFilter, setTypeFilter] = useState("all");
  const [onlyAction, setOnlyAction] = useState(false);
  const [query, setQuery] = useState("");
  const [openId, setOpenId] = useState(null);
  const [viewStage, setViewStage] = useState(null); // giai đoạn đang xem; null = giai đoạn hiện tại
  const [dialog, setDialog] = useState(null); // { kind, taskId, speakerId? }
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);

  const patch = (id, fn) => setTasks((list) => list.map((t) => (t.taskId === id ? fn(t) : t)));
  const close = () => setDialog(null);
  const dialogTask = dialog ? tasks.find((t) => t.taskId === dialog.taskId) : null;
  const is = (kind) => dialog?.kind === kind;
  const filterBy = (setter) => (v) => {
    setter(v);
    setPage(1);
  };

  const list = tasks.map((t) => ({ ...t, action: actionOf(t) }));
  const stageKey = (t) => (t.closed ? "closed" : !isStaged(t) ? "none" : unsplit(t) ? "unsplit" : t.taskType === "Contribution" && t.stage === 1 ? "c1" : String(t.stage));
  const q = query.trim().toLowerCase();
  const rows = list.filter(
    (t) =>
      (stageFilter === "all" || stageKey(t) === stageFilter) &&
      (typeFilter === "all" || t.taskType === typeFilter) &&
      (!onlyAction || t.action) &&
      (!q || [t.taskName, t.batchName || ""].some((v) => v.toLowerCase().includes(q)))
  );
  const totalPages = Math.max(1, Math.ceil(rows.length / pageSize));
  const current = Math.min(page, totalPages);
  const pageRows = rows.slice((current - 1) * pageSize, current * pageSize);
  const needCount = list.filter((t) => t.action).length;
  const count = (key) => list.filter((t) => stageKey(t) === key).length;

  const toggleRow = (t) => {
    setOpenId(openId === t.taskId ? null : t.taskId);
    setViewStage(null);
  };

  const handleAdvance = () => {
    const next = advance(dialogTask, sentenceOf);
    patch(dialogTask.taskId, () => next);
    setViewStage(null);
    close();
    toast.success(next.closed ? "Đã chốt nhiệm vụ." : `Đã chuyển sang ${stageNameOf(next)}.`);
  };
  const handleSplit = (taskId, changes) => {
    patch(taskId, (t) => {
      if (t.taskType === "Video") {
        const nameOf = (id) => REVIEWERS.find((r) => r.userId === id)?.fullName || null;
        const videos = changes.videos.map((v) => ({ ...v, reviewerName: nameOf(v.reviewerId) }));
        const ids = [...new Set(videos.map((v) => v.reviewerId).filter(Boolean))];
        return { ...t, videos, reviewers: ids.map((id) => ({ userId: id, fullName: nameOf(id), targetQty: videos.filter((v) => v.reviewerId === id).length, done: videos.filter((v) => v.reviewerId === id && v.status === "Approved").length })) };
      }
      if (!isRecording(t)) return { ...t, assignees: changes.assignees, reviewers: changes.reviewers };
      return {
        ...t,
        speakers: changes.assignees.map((p) => ({ recorded: 0, issues: [], ...t.speakers.find((s) => s.userId === p.userId), userId: p.userId, fullName: p.fullName, quota: p.targetQty })),
        reviewers: changes.reviewers.map(({ userId, fullName }) => ({ userId, fullName })),
      };
    });
    close();
    toast.success("Đã chia việc.");
  };
  const handleCreate = (f) => {
    const taskId = Math.max(...tasks.map((t) => t.taskId), 0) + 1;
    const common = { taskId, taskType: f.type, taskName: f.name, closed: false, reviewers: [] };
    const task =
      f.type === "Recording"
        ? { ...common, batchName: f.wave.waveName, domain: f.wave.domain, target: f.target, reserve: f.wave.available - f.target, stage: 1, reviewRatio: 0, schedule: f.schedule, speakers: [], pending: [], redos: [] }
        : f.type === "Contribution"
          ? {
              ...common, batchName: null, domain: f.topic, stage: 1, schedule: f.schedule, startDate: f.start, deadline: f.schedule.reviewEnd,
              status: "InProgress", assignees: [], videos: [], progress: { targetQty: f.target, submitted: 0, reviewed: 0, done: 0 },
            }
          : {
            ...common, batchName: null, domain: f.topic || "DailyLife", startDate: f.start, deadline: f.end, status: "InProgress", assignees: [],
            videos: FREE_VIDEOS.filter((v) => f.videoIds.includes(v.sourceVideoId)).map((v) => ({ ...v, reviewerId: null, reviewerName: null, status: "ReadyForReview" })),
            progress: { targetQty: f.type === "Video" ? f.videoIds.length : f.target, done: 0, submitted: 0 },
          };
    setTasks((all) => [task, ...all]);
    setStageFilter("all");
    setTypeFilter("all");
    setOnlyAction(false);
    setQuery("");
    setPage(1);
    setOpenId(taskId);
    setViewStage(null);
    setDialog({ kind: "split", taskId });
    toast.success("Đã tạo nhiệm vụ. Chia việc luôn nhé.");
  };

  return (
    <div className="w-full h-full min-h-0 flex flex-col gap-3 text-left font-sans p-1">
      <style>{POP_CSS}</style>
      <div className={`${CARD} flex-1 min-h-0 flex flex-col overflow-hidden`}>
        <div className="shrink-0 px-4 py-3 flex flex-wrap items-center gap-2 border-b border-[#E5E2D8] dark:border-gray-800">
          <button
            type="button"
            aria-pressed={onlyAction}
            onClick={() => filterBy(setOnlyAction)(!onlyAction)}
            className={`h-9 px-3 rounded-xl border type-ui inline-flex items-center gap-1.5 cursor-pointer transition-colors whitespace-nowrap ${onlyAction ? "border-[#B42318] bg-[#FDECEC] dark:bg-[#3A1A1A] text-[#B42318] dark:text-[#F59B9B] font-label" : "border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] text-[#16171C] dark:text-gray-100 hover:border-[#C9C6BB]"}`}
          >
            <AlertCircle className="w-4 h-4 text-[#B42318] dark:text-[#F59B9B]" /> Cần xử lý
            <span className="tabular-nums font-label">{needCount}</span>
          </button>
          <FilterDropdown
            label="Giai đoạn"
            value={stageFilter}
            onChange={filterBy(setStageFilter)}
            accent={TASK_MANAGER_ACCENT}
            options={[
              { value: "all", label: "Tất cả", count: list.length },
              { value: "unsplit", label: "Chưa chia việc", count: count("unsplit") },
              { value: "c1", label: "Đóng góp", count: count("c1") },
              ...STAGES.map((s) => ({ value: String(s.key), label: `${s.key}. ${s.name}`, count: count(String(s.key)) })),
              { value: "closed", label: "Hoàn thành", count: count("closed") },
            ]}
          />
          <FilterDropdown
            label="Loại"
            value={typeFilter}
            onChange={filterBy(setTypeFilter)}
            accent={TASK_MANAGER_ACCENT}
            options={[{ value: "all", label: "Tất cả" }, ...Object.entries(TYPE_LABEL).map(([value, label]) => ({ value, label, count: list.filter((t) => t.taskType === value).length }))]}
          />
          <div className="flex-1" />
          <label className="relative block w-60 max-w-full">
            <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-[#6E7078]" />
            <input
              value={query}
              onChange={(e) => filterBy(setQuery)(e.target.value)}
              placeholder="Tìm nhiệm vụ hoặc kho"
              className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#6E7078] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.12)]"
            />
          </label>
          <button type="button" onClick={() => setDialog({ kind: "create" })} className={PRIMARY_BTN}><Plus className="w-4 h-4" /> Tạo nhiệm vụ</button>
        </div>

        <div className="flex-1 min-h-0 overflow-auto">
          <table className="w-full min-w-[920px] table-fixed text-left border-collapse type-ui">
            <thead>
              <tr className="bg-[#F7F5EF] dark:bg-[#25272E] type-label whitespace-nowrap text-[#6E7078] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800">
                <th scope="col" className="pl-4 pr-2 py-2 font-label w-[31%]">Nhiệm vụ</th>
                <th scope="col" className="px-3 py-2 font-label w-[22%]">Giai đoạn</th>
                <th scope="col" className="pl-3 pr-8 py-2 font-label w-[24%]">Tiến độ</th>
                <th scope="col" className="px-3 py-2 font-label">Cần xử lý</th>
                <th className="w-[44px]" aria-label="Mở rộng" />
              </tr>
            </thead>
            <tbody>
              {pageRows.map((t) => {
                const open = openId === t.taskId;
                const { value, total, label } = progressOf(t);
                const pct = total ? Math.min(100, Math.floor((value * 100) / total)) : 0;
                const { Icon, cls } = TYPE_ICON[t.taskType];
                const staged = isStaged(t);
                const people = isRecording(t) ? t.speakers : t.assignees;
                const reviewerCount = new Set([...t.reviewers.map((r) => r.userId), ...coversOf(t).map((c) => c.toId)]).size;
                const stage = Math.min(staged ? lastStage(t) : 1, viewStage ?? t.stage);
                const accent = open ? { boxShadow: `inset 3px 0 0 ${TASK_MANAGER_ACCENT}` } : undefined;
                const openDialog = (kind, extra) => setDialog({ kind, taskId: t.taskId, ...extra });
                const ready = t.action?.label === "Chốt được rồi";
                return (
                  <Fragment key={t.taskId}>
                    <tr
                      onClick={() => toggleRow(t)}
                      style={accent}
                      className={`border-b border-[#EFEDE6] dark:border-gray-800 cursor-pointer transition-colors ${t.closed && !open ? "opacity-65 hover:opacity-100" : ""} ${open ? "bg-[#F7F5EF] dark:bg-[#25272E] border-b-0" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"}`}
                    >
                      <td className="pl-4 pr-2 py-2.5">
                        <div className="flex items-center gap-2.5 min-w-0">
                          <span className={`w-8 h-8 rounded-lg shrink-0 inline-flex items-center justify-center ${cls}`} role="img" aria-label={TYPE_LABEL[t.taskType]}><Icon className="w-4 h-4" /></span>
                          <div className="min-w-0">
                            <p className="font-bold text-[#16171C] dark:text-gray-100 truncate" title={t.taskName}>{t.taskName}</p>
                            <p className="type-caption text-[#6E7078] dark:text-gray-400 truncate">
                              {reviewerCount || people.length ? `${t.taskType === "Video" ? "" : `${people.length} speaker · `}${reviewerCount} reviewer` : "Chưa có ai"}
                            </p>
                          </div>
                        </div>
                      </td>
                      <td className="px-3 py-2.5">{staged ? <StageMini task={t} /> : <DeadlineCell t={t} status={statusOf(t)} />}</td>
                      <td className="pl-3 pr-8 py-2.5">
                        <div className="flex items-center gap-2">
                          <ProgressBar done={value} target={total} />
                          <span className="w-9 shrink-0 text-right font-bold tabular-nums text-[#16171C] dark:text-gray-100">{pct}%</span>
                        </div>
                        <p className="mt-0.5 type-caption text-[#6E7078] dark:text-gray-400 tabular-nums truncate">{fmt(value)} / {fmt(total)} {label}</p>
                      </td>
                      <td className="px-3 py-2.5"><ActionChip action={t.action} closed={t.closed} short={total - value} /></td>
                      <td className="pr-3 py-2.5">
                        <button type="button" aria-expanded={open} aria-label={`${open ? "Thu gọn" : "Mở"} ${t.taskName}`} onClick={(e) => { e.stopPropagation(); toggleRow(t); }} className="w-7 h-7 rounded-lg inline-flex items-center justify-center text-[#6E7078] cursor-pointer hover:bg-white dark:hover:bg-gray-800">
                          <ChevronDown className={`w-4 h-4 transition-transform duration-300 motion-reduce:transition-none ${open ? "rotate-180" : ""}`} />
                        </button>
                      </td>
                    </tr>
                    {open && (
                      <tr style={accent} className="bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#EFEDE6] dark:border-gray-800">
                        <td colSpan={5} className="px-4 pb-4 pt-1">
                          <div className="space-y-3">
                            {t.taskType === "Contribution" ? (
                              <>
                                <StageTimeline task={t} selected={stage} onSelect={setViewStage} />
                                <ContributionPanel task={t} stage={stage} />
                              </>
                            ) : staged ? (
                              <>
                                <StageTimeline task={t} selected={stage} onSelect={setViewStage} />
                                <StagePanel
                                  key={`${t.taskId}-${t.stage}`}
                                  task={t}
                                  stage={stage}
                                  pool={SPEAKERS}
                                  reviewersPool={REVIEWERS}
                                  onReportReviewers={(ids) => {
                                    patch(t.taskId, (x) => ({ ...x, reportReviewerIds: ids }));
                                    toast.success(`Đã giao ${fmt(reportsWaiting(t))} câu báo lỗi cho ${ids.map((id) => REVIEWERS.find((r) => r.userId === id)?.fullName).join(", ")}.`);
                                  }}
                                  onAssign={(choices, n, swaps) => {
                                    patch(t.taskId, (x) => ({ ...assignRedo(x, choices), reserve: x.reserve - swaps }));
                                    toast.success(`Đã giao lại ${fmt(n)} câu cho ${new Set(choices.flatMap((c) => c.splits.map((p) => p.toId))).size} người.`);
                                  }}
                                  onUndo={(id) => patch(t.taskId, (x) => {
                                    const swaps = x.redos.find((r) => r.id === id)?.items.filter((i) => i.kind === "removed").length || 0;
                                    return { ...undoRedo(x, id), reserve: x.reserve + swaps };
                                  })}
                                  onCover={(choices, n) => {
                                    patch(t.taskId, (x) => assignCovers(x, choices));
                                    const ids = [...new Set(choices.flatMap((c) => c.splits.map((p) => p.toId)))];
                                    toast.success(`Đã giao ${fmt(n)} câu cho ${ids.map((id) => REVIEWERS.find((r) => r.userId === id)?.fullName).join(", ")}.`);
                                  }}
                                  onUndoCover={(id) => patch(t.taskId, (x) => undoCover(x, id))}
                                />
                              </>
                            ) : (
                              <SimpleDetail task={t} />
                            )}
                            <div className="flex flex-wrap items-center justify-end gap-2">
                              <button type="button" onClick={() => openDialog("delete")} className={`${DANGER_BTN} mr-auto`}><Trash2 className="w-4 h-4" /> Xóa</button>
                              <button type="button" onClick={() => openDialog("rename")} className={GHOST_BTN}><PencilLine className="w-4 h-4" /> Đổi tên</button>
                              {!t.closed && (!staged || t.stage === 1) && (
                                <button type="button" onClick={() => openDialog("split")} className={unsplit(t) ? PRIMARY_BTN : GHOST_BTN}><Users className="w-4 h-4" /> {people.length || t.reviewers.length ? "Chia lại" : "Chia việc"}</button>
                              )}
                              {!t.closed && !unsplit(t) && <button type="button" onClick={() => openDialog("extend")} className={GHOST_BTN}><CalendarPlus className="w-4 h-4" /> {staged ? `Gia hạn ${stageNameOf(t)}` : "Gia hạn"}</button>}
                              {staged && !t.closed && !unsplit(t) && (
                                <button type="button" onClick={() => openDialog("advance")} className={ready ? PRIMARY_BTN : GHOST_BTN}>{nextLabel(t)} <ArrowRight className="w-4 h-4" /></button>
                              )}
                            </div>
                          </div>
                        </td>
                      </tr>
                    )}
                  </Fragment>
                );
              })}
              {rows.length === 0 && (
                <tr><td colSpan={5} className="px-4 py-12 text-center type-ui text-[#6E7078]">{onlyAction && !needCount ? "Không còn việc nào chờ bạn." : "Không có nhiệm vụ nào khớp bộ lọc."}</td></tr>
              )}
            </tbody>
          </table>
        </div>

        <div className="shrink-0 border-t border-[#F0EEE6] dark:border-gray-800 px-4 sm:px-5">
          <Pagination
            currentPage={current}
            totalPages={totalPages}
            onPageChange={(p) => { setPage(p); setOpenId(null); }}
            pageSize={pageSize}
            onPageSizeChange={(size) => { setPageSize(size); setPage(1); }}
            accent={TASK_MANAGER_ACCENT}
            variant="soft"
            compact
          />
        </div>
      </div>

      {is("create") && <CreateTaskDialog warehouses={WAREHOUSES} topics={TOPICS} videos={FREE_VIDEOS} onClose={close} onCreate={handleCreate} />}
      {is("advance") && <AdvanceDialog task={dialogTask} onClose={close} onConfirm={handleAdvance} />}
      {is("extend") && (isStaged(dialogTask) ? (
        <ExtendStageDialog
          task={dialogTask}
          onClose={close}
          onSave={(schedule, days) => {
            patch(dialogTask.taskId, (t) => ({ ...t, schedule, ...(t.taskType === "Contribution" ? { deadline: schedule.reviewEnd } : {}) }));
            close();
            toast.success(`Đã gia hạn thêm ${days} ngày.`);
          }}
        />
      ) : (
        <ExtendDialog
          task={dialogTask}
          onClose={close}
          onSave={(ext) => {
            patch(dialogTask.taskId, (t) => ({ ...t, deadline: ext.deadline }));
            close();
            toast.success(`Đã gia hạn đến ${dmy(ext.deadline)}.`);
          }}
        />
      ))}
      {is("split") && (dialogTask.taskType === "Contribution" ? (
        <ContributionSplitDialog task={dialogTask} speakersPool={SPEAKERS} reviewersPool={REVIEWERS} topics={TOPICS} onClose={close} onSave={handleSplit} />
      ) : dialogTask.taskType === "Video" ? (
        <VideoSplitDialog task={dialogTask} reviewersPool={REVIEWERS} workload={{}} onClose={close} onSave={handleSplit} />
      ) : (
        <SplitTaskDialog task={asRealTask(dialogTask)} speakersPool={SPEAKERS} reviewersPool={REVIEWERS} minimumReviewers={2} topics={TOPICS} onClose={close} onSave={handleSplit} />
      ))}
      {is("rename") && (
        <RenameTaskDialog
          task={asRealTask(dialogTask)}
          topics={TOPICS}
          accent={TASK_MANAGER_ACCENT}
          onClose={close}
          onConfirm={(task, name) => {
            patch(task.taskId, (t) => ({ ...t, taskName: name }));
            close();
            toast.success("Đã đổi tên nhiệm vụ.");
          }}
        />
      )}
      {is("delete") && (
        <Dialog
          title="Xóa nhiệm vụ"
          width="max-w-[420px]"
          onClose={close}
          footer={
            <button type="button" onClick={() => { setTasks((all) => all.filter((t) => t.taskId !== dialog.taskId)); close(); toast.success("Đã xóa nhiệm vụ."); }} className={PRIMARY_BTN.replace("bg-[#15803D]", "bg-[#B42318]")}>
              <Trash2 className="w-4 h-4" /> Xóa
            </button>
          }
        >
          <p className="type-ui text-[#16171C] dark:text-gray-100">Xóa “{dialogTask.taskName}”? Không khôi phục được.</p>
        </Dialog>
      )}
    </div>
  );
}
