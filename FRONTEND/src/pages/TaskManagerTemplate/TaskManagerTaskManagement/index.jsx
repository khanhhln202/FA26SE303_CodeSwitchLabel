// Quản lý nhiệm vụ: dựng từ trang mẫu TaskManagerCoordinationSample, nối API điều phối thật.
// Dữ liệu và thao tác API ở useTaskManagement.js, luật giai đoạn ở stageModel.js.
import { Fragment, useState } from "react";
import { AlertCircle, ArrowRight, Ban, CalendarPlus, Check, ChevronDown, Clapperboard, Loader2, Mic, PencilLine, Plus, RotateCw, Search, ShieldCheck, Users } from "lucide-react";
import Pagination from "../../../components/Pagination/Pagination";
import { TASK_MANAGER_ACCENT } from "../../../constants/theme";
import { coordinationService as api } from "../../../services/coordinationService";
import { apiMessage } from "../../../services/warehouseService";
import { getCurrentUser } from "../../../utils/authStorage";
import { CARD, DeadlineCell, FilterDropdown, PeopleSection, POP_CSS, ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import RenameTaskDialog from "../../AdminTemplate/AdminAssignTasks/RenameTaskDialog";
import { DONE, REVIEW, TYPE_ICON, TYPE_LABEL, VIDEO_STATUS, statusOf } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import ExtendDialog from "../TaskManagerReceivedTasks/ExtendDialog";
import SplitTaskDialog from "../TaskManagerReceivedTasks/SplitTaskDialog";
import VideoSplitDialog from "../TaskManagerReceivedTasks/VideoSplitDialog";
import { ContributionSplitDialog } from "./ContributionSplitDialog";
import ReviewerDialog from "./ReviewerDialog";
import { AdvanceDialog, CreateTaskDialog, Dialog, ExtendStageDialog } from "./StageDialogs";
import StagePanel from "./StagePanels";
import StageTimeline, { StageMini } from "./StageTimeline";
import {
  RECORD_STAGES, actionOf, advanceBlock, canExtend, childDeadline, dmy, endOfDay, fmt, isContribution, isRecording, isUnsplit, lastStage, nextLabel, progressOf,
  speakersOf, stageNameOf,
} from "./stageModel";
import { DANGER_BTN, GHOST_BTN, PANEL, PRIMARY_BTN } from "./styles";
import { createTask, useTaskAction, useTaskData } from "./useTaskManagement";

// Hộp chia việc cần số đã làm của từng người để không cho giao thấp hơn
const forSplit = (t) => ({
  ...t,
  assignees: speakersOf(t).map((p) => ({ ...p, done: Math.max(p.recorded, p.done) })),
  reviewers: t.reviewers.map((r) => (isRecording(t) ? { ...r, targetQty: t.target, done: Math.min(r.done, t.target) } : r)),
});
const toAssignments = (people) => people.map((p) => ({ userId: Number(p.userId), targetQty: Number(p.targetQty) }));

function ActionChip({ task }) {
  const { action } = task;
  if (task.cancelled) return <span className="type-meta text-[#6E7078] dark:text-gray-400">Đã hủy</span>;
  if (task.closed) return <span className="type-meta text-[#1E7A4F] dark:text-[#7FD3A6] inline-flex items-center gap-1"><Check className="w-3.5 h-3.5" /> Hoàn thành</span>;
  if (task.detailError) return <span className="type-meta text-[#B42318] dark:text-[#F59B9B]">Lỗi tải tiến độ</span>;
  if (action) {
    return (
      <span className={`inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full type-caption font-label whitespace-nowrap ${action.level === "must" ? "bg-[#FDECEC] text-[#B42318] dark:bg-[#3A1A1A] dark:text-[#F59B9B]" : "bg-[#FEF6E7] text-[#8B5E0F] dark:bg-[#332710] dark:text-[#F4C46A]"}`}>
        <span className="w-1.5 h-1.5 rounded-full bg-current" /> {action.label}
      </span>
    );
  }
  return <span className="type-meta text-[#6E7078] dark:text-gray-400">{task.detailPending ? "Đang tải..." : "Đang chạy"}</span>;
}

// Video và nhiệm vụ cũ chưa có lịch giai đoạn
function SimpleDetail({ task }) {
  return (
    <div className="grid gap-3 lg:grid-cols-2">
      {task.taskType === "Video" ? (
        <div className={`${PANEL} px-3.5 py-3`}>
          <p className="type-meta font-label text-[#16171C] dark:text-gray-100 inline-flex items-center gap-1.5"><Clapperboard className="w-3.5 h-3.5 text-[#3C3489]" /> Video hội thoại</p>
          <ul className="mt-2.5 space-y-2">
            {task.videos.map((v) => (
              <li key={v.sourceVideoId} className="grid grid-cols-[minmax(0,1fr)_auto_auto] items-center gap-3 type-meta">
                <span className="truncate text-[#16171C] dark:text-gray-200" title={v.title}>{v.title}</span>
                <span className="text-[#6E7078] dark:text-gray-400">{v.reviewerName || "Chưa giao"}</span>
                <span className={`px-1.5 py-px rounded type-caption ${VIDEO_STATUS[v.status].cls}`}>{VIDEO_STATUS[v.status].label}</span>
              </li>
            ))}
          </ul>
        </div>
      ) : (
        <PeopleSection title={isContribution(task) ? "Speaker viết câu" : "Speaker ghi âm"} icon={Mic} iconColor={DONE} color={DONE} people={task.assignees} empty="Chưa chia cho speaker nào." />
      )}
      <PeopleSection title="Reviewer duyệt" icon={ShieldCheck} iconColor={REVIEW} color={REVIEW} people={task.reviewers} empty="Chưa giao reviewer nào." />
    </div>
  );
}

const Center = ({ children }) => <div className="px-4 py-14 flex flex-col items-center gap-3 text-center type-ui text-[#6E7078] dark:text-gray-400">{children}</div>;
const stageKey = (t) => {
  if (t.cancelled) return "cancelled";
  if (t.closed) return "closed";
  if (isUnsplit(t)) return "unsplit";
  if (!t.staged) return "none";
  return isContribution(t) && t.stage === 1 ? "c1" : String(t.stage);
};

export default function TaskManagerTaskManagement() {
  const managerId = Number(getCurrentUser()?.userId);
  const [stageFilter, setStageFilter] = useState("all");
  const [typeFilter, setTypeFilter] = useState("all");
  const [onlyAction, setOnlyAction] = useState(false);
  const [query, setQuery] = useState("");
  const [openId, setOpenId] = useState(null);
  const [viewStage, setViewStage] = useState(null); // giai đoạn đang xem; null = giai đoạn hiện tại
  const [dialog, setDialog] = useState(null); // { kind, taskId }
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);

  const { list, tasks: loaded, people, topics } = useTaskData(openId);
  const { run, busy } = useTaskAction();
  const tasks = loaded.map((t) => ({ ...t, action: actionOf(t) }));
  const speakers = people.data?.speakers || [];
  const reviewers = people.data?.reviewers || [];

  const close = () => setDialog(null);
  const dialogTask = dialog?.taskId ? tasks.find((t) => t.taskId === dialog.taskId) : null;
  const is = (kind) => dialog?.kind === kind && (kind === "create" || dialogTask);
  const filterBy = (setter) => (v) => {
    setter(v);
    setPage(1);
  };

  const q = query.trim().toLowerCase();
  const rows = tasks.filter(
    (t) =>
      (stageFilter === "all" || stageKey(t) === stageFilter) &&
      (typeFilter === "all" || t.taskType === typeFilter) &&
      (!onlyAction || t.action) &&
      (!q || [t.taskName, t.batchName || ""].some((v) => v.toLowerCase().includes(q)))
  );
  const totalPages = Math.max(1, Math.ceil(rows.length / pageSize));
  const current = Math.min(page, totalPages);
  const pageRows = rows.slice((current - 1) * pageSize, current * pageSize);
  const needCount = tasks.filter((t) => t.action).length;
  const count = (key) => tasks.filter((t) => stageKey(t) === key).length;
  const toggleRow = (t) => {
    setOpenId(openId === t.taskId ? null : t.taskId);
    setViewStage(null);
  };

  const handleCreate = async (form) => {
    const taskId = await run(() => createTask(form, managerId, topics), "Đã tạo nhiệm vụ. Chia việc luôn nhé.", "Không tạo được nhiệm vụ.");
    if (!taskId) return;
    setStageFilter("all");
    setTypeFilter("all");
    setOnlyAction(false);
    setQuery("");
    setPage(1);
    setOpenId(taskId);
    setViewStage(null);
    setDialog({ kind: "split", taskId });
  };
  // Lưu xong mới đóng hộp thoại; lỗi thì giữ nguyên để manager sửa
  const submit = async (work, success, fallback) => {
    const result = await run(work, success, fallback);
    if (result) close();
    return result;
  };
  const handleSplit = (taskId, changes) => {
    const isVideo = dialogTask.taskType === "Video";
    return submit(
      () => (isVideo
        ? api.setTaskVideos(taskId, changes.videos.map((v) => ({ sourceVideoId: v.sourceVideoId, reviewerId: v.reviewerId, transcriptReviewerUserId: v.reviewerId, labelsReviewerUserId: v.reviewerId })))
        : api.setAssignments(taskId, { assignments: toAssignments(changes.assignees), pairedReviewers: toAssignments(changes.reviewers) })),
      "Đã chia việc.", "Không lưu được phần chia việc."
    );
  };
  const handleAdvance = async () => {
    const t = dialogTask;
    const result = await submit(() => api.advance(t.taskId, t.stageCode, t.version), (r) => (r.stage === "Finished" ? "Nhiệm vụ đã hoàn thành." : "Đã chuyển giai đoạn."), "Không chuyển được giai đoạn.");
    if (result) setViewStage(null);
  };
  const handleAssign = (t, picked) => {
    const kind = isContribution(t) ? "Supplement" : "Reserve";
    const total = picked.reduce((n, g) => n + g.count, 0);
    return run(async () => {
      for (const g of picked) {
        await api.assignChild(t.taskId, {
          kind,
          assignments: g.splits.map((p) => ({ userId: p.toId, targetQty: p.count })),
          deadline: childDeadline(t, g.day),
          ...(g.ids ? { taskScriptIds: g.ids } : {}),
          ...(g.fromUserId ? { fromUserId: g.fromUserId } : {}),
        });
      }
    }, `Đã giao ${fmt(total)} câu.`, "Không giao được. Kiểm tra lại phần còn thiếu rồi thử lại.");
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
              { value: "all", label: "Tất cả", count: tasks.length },
              { value: "unsplit", label: "Chưa chia việc", count: count("unsplit") },
              { value: "c1", label: "Đóng góp", count: count("c1") },
              ...RECORD_STAGES.map((s) => ({ value: String(s.key), label: s.name, count: count(String(s.key)) })),
              { value: "none", label: "Không chia giai đoạn", count: count("none") },
              { value: "closed", label: "Hoàn thành", count: count("closed") },
              { value: "cancelled", label: "Đã hủy", count: count("cancelled") },
            ]}
          />
          <FilterDropdown
            label="Loại"
            value={typeFilter}
            onChange={filterBy(setTypeFilter)}
            accent={TASK_MANAGER_ACCENT}
            options={[{ value: "all", label: "Tất cả" }, ...Object.entries(TYPE_LABEL).map(([value, label]) => ({ value, label, count: tasks.filter((t) => t.taskType === value).length }))]}
          />
          <div className="flex-1" />
          <label className="relative block w-60 max-w-full">
            <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-[#6E7078]" />
            <input
              value={query}
              onChange={(e) => filterBy(setQuery)(e.target.value)}
              placeholder="Tìm nhiệm vụ hoặc kho"
              aria-label="Tìm nhiệm vụ hoặc kho"
              className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#6E7078] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.12)]"
            />
          </label>
          <button type="button" onClick={() => setDialog({ kind: "create" })} className={PRIMARY_BTN}><Plus className="w-4 h-4" /> Tạo nhiệm vụ</button>
        </div>

        <div className="flex-1 min-h-0 overflow-auto">
          {list.isPending ? (
            <Center><Loader2 className="w-6 h-6 animate-spin" /> Đang tải nhiệm vụ...</Center>
          ) : list.isError && !list.data ? (
            <Center>
              {apiMessage(list.error, "Không tải được danh sách nhiệm vụ.")}
              <button type="button" onClick={() => list.refetch()} className={GHOST_BTN}><RotateCw className="w-4 h-4" /> Thử lại</button>
            </Center>
          ) : (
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
                  const running = !t.closed && !t.cancelled;
                  const unsplit = isUnsplit(t);
                  const accent = open ? { boxShadow: `inset 3px 0 0 ${TASK_MANAGER_ACCENT}` } : undefined;
                  const openDialog = (kind) => setDialog({ kind, taskId: t.taskId });
                  return (
                    <Fragment key={t.taskId}>
                      <tr
                        onClick={() => toggleRow(t)}
                        style={accent}
                        className={`border-b border-[#EFEDE6] dark:border-gray-800 cursor-pointer transition-colors ${!running && !open ? "opacity-65 hover:opacity-100" : ""} ${open ? "bg-[#F7F5EF] dark:bg-[#25272E] border-b-0" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"}`}
                      >
                        <td className="pl-4 pr-2 py-2.5">
                          <div className="flex items-center gap-2.5 min-w-0">
                            <span className={`w-8 h-8 rounded-lg shrink-0 inline-flex items-center justify-center ${cls}`} role="img" aria-label={TYPE_LABEL[t.taskType]}><Icon className="w-4 h-4" /></span>
                            <div className="min-w-0">
                              <p className="font-bold text-[#16171C] dark:text-gray-100 truncate" title={t.taskName}>{t.taskName}</p>
                              <p className="type-caption text-[#6E7078] dark:text-gray-400 truncate">
                                {t.reviewers.length || t.assignees.length ? `${t.taskType === "Video" ? "" : `${t.assignees.length} speaker · `}${t.reviewers.length} reviewer` : "Chưa có ai"}
                              </p>
                            </div>
                          </div>
                        </td>
                        <td className="px-3 py-2.5">{t.staged ? <StageMini task={t} /> : <DeadlineCell t={t} status={statusOf(t)} />}</td>
                        <td className="pl-3 pr-8 py-2.5">
                          <div className="flex items-center gap-2">
                            <ProgressBar done={value} target={total} />
                            <span className="w-9 shrink-0 text-right font-bold tabular-nums text-[#16171C] dark:text-gray-100">{pct}%</span>
                          </div>
                          <p className="mt-0.5 type-caption text-[#6E7078] dark:text-gray-400 tabular-nums truncate">{fmt(value)} / {fmt(total)} {label}</p>
                        </td>
                        <td className="px-3 py-2.5"><ActionChip task={t} /></td>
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
                              {t.detailError ? (
                                <div className={PANEL}><Center>{t.detailError}<button type="button" onClick={() => t.retryDetail()} className={GHOST_BTN}><RotateCw className="w-4 h-4" /> Thử lại</button></Center></div>
                              ) : t.detailPending ? (
                                <div className={PANEL}><Center><Loader2 className="w-5 h-5 animate-spin" /></Center></div>
                              ) : t.staged && t.loaded && t.schedule ? (
                                <StagedDetail
                                  task={t} viewStage={viewStage} onView={setViewStage} speakers={speakers} reviewers={reviewers} minimumReviewers={people.data?.minimumReviewers} busy={busy}
                                  onAssign={(picked) => handleAssign(t, picked)}
                                  onWithdraw={(childId) => run(() => api.cancelTask(childId), "Đã rút lại phần đã giao.", "Không rút lại được.")}
                                  onEditReviewers={() => openDialog("reviewers")}
                                  onReportReviewers={(ids, n) => run(() => api.setAssignments(t.reports.reportReviewTaskId, { assignments: ids.map((userId) => ({ userId })) }), `Đã giao ${fmt(n)} câu báo lỗi.`, "Không giao được câu báo lỗi.")}
                                />
                              ) : <SimpleDetail task={t} />}
                              {running && <RowActions task={t} unsplit={unsplit} busy={busy} peopleReady={people.isSuccess} onOpen={openDialog} />}
                            </div>
                          </td>
                        </tr>
                      )}
                    </Fragment>
                  );
                })}
                {rows.length === 0 && (
                  <tr><td colSpan={5} className="px-4 py-12 text-center type-ui text-[#6E7078]">{!tasks.length ? "Chưa có nhiệm vụ nào. Bấm “Tạo nhiệm vụ” để bắt đầu." : onlyAction && !needCount ? "Không còn việc nào chờ bạn." : "Không có nhiệm vụ nào khớp bộ lọc."}</td></tr>
                )}
              </tbody>
            </table>
          )}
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

      {is("create") && <CreateTaskDialog managerId={managerId} topics={topics} busy={busy} onClose={close} onCreate={handleCreate} />}
      {is("advance") && dialogTask.totals && <AdvanceDialog task={dialogTask} busy={busy} onClose={close} onConfirm={handleAdvance} />}
      {is("extend") && (dialogTask.staged ? (
        dialogTask.raw && (
          <ExtendStageDialog
            task={dialogTask} busy={busy} onClose={close}
            onSave={(raw, days) => submit(() => (isContribution(dialogTask) ? api.setContributionSchedule : api.setRecordingSchedule)(dialogTask.taskId, raw), `Đã gia hạn thêm ${days} ngày.`, "Không gia hạn được.")}
          />
        )
      ) : (
        <ExtendDialog task={dialogTask} onClose={close} onSave={(ext) => submit(() => api.updateTask(dialogTask.taskId, { deadline: endOfDay(ext.deadline) }), `Đã gia hạn đến ${dmy(ext.deadline)}.`, "Không gia hạn được.")} />
      ))}
      {is("split") && people.isSuccess && !dialogTask.detailPending && (isContribution(dialogTask) ? (
        <ContributionSplitDialog task={forSplit(dialogTask)} speakersPool={speakers} reviewersPool={reviewers} topics={topics} busy={busy} onClose={close} onSave={handleSplit} />
      ) : isRecording(dialogTask) ? (
        <SplitTaskDialog task={forSplit(dialogTask)} speakersPool={speakers} reviewersPool={reviewers} minimumReviewers={people.data.minimumReviewers} topics={topics} onClose={close} onSave={handleSplit} />
      ) : (
        <VideoSplitDialog task={dialogTask} reviewersPool={reviewers} workload={Object.fromEntries(reviewers.map((r) => [r.userId, r.activeVideos]))} onClose={close} onSave={handleSplit} />
      ))}
      {is("reviewers") && people.isSuccess && (
        <ReviewerDialog
          task={dialogTask} pool={reviewers} minimum={people.data.minimumReviewers} busy={busy} onClose={close}
          onSave={(ids) => submit(() => api.setAssignments(dialogTask.reviewTaskId, { assignments: ids.map((userId) => ({ userId })) }), "Đã đổi reviewer.", "Không đổi được reviewer.")}
        />
      )}
      {is("rename") && (
        <RenameTaskDialog task={dialogTask} topics={topics} accent={TASK_MANAGER_ACCENT} onClose={close} onConfirm={(task, name) => submit(() => api.updateTask(task.taskId, { description: name }), "Đã đổi tên nhiệm vụ.", "Không đổi được tên.")} />
      )}
      {is("cancel") && (
        <Dialog
          title="Hủy nhiệm vụ" sub={dialogTask.taskName} width="max-w-[420px]" onClose={close}
          footer={<button type="button" disabled={busy} onClick={() => submit(() => api.cancelTask(dialogTask.taskId), "Đã hủy nhiệm vụ.", "Không hủy được nhiệm vụ.")} className={PRIMARY_BTN.replace("bg-[#15803D]", "bg-[#B42318]")}><Ban className="w-4 h-4" /> Hủy nhiệm vụ</button>}
        >
          <p className="type-ui text-[#16171C] dark:text-gray-100">Speaker và reviewer sẽ không làm tiếp được. Phần đã làm vẫn được giữ lại.</p>
          {dialogTask.children.some((c) => c.status === "InProgress") && <p className="type-meta text-[#8B5E0F] dark:text-[#F4C46A]">Đang có phần giao lại chưa xong. Cần rút lại hoặc chờ xong thì mới hủy được.</p>}
        </Dialog>
      )}
    </div>
  );
}

function StagedDetail({ task, viewStage, onView, speakers, reviewers, busy, ...handlers }) {
  const stage = Math.min(lastStage(task), viewStage ?? task.stage);
  return (
    <>
      <StageTimeline task={task} selected={stage} onSelect={onView} />
      <StagePanel key={`${task.stage}-${stage}`} task={task} stage={stage} pool={speakers} reviewersPool={reviewers} busy={busy} {...handlers} />
    </>
  );
}

function RowActions({ task, unsplit, busy, peopleReady, onOpen }) {
  const ready = !task.staged || task.loaded;
  const next = task.staged && task.loaded && !unsplit ? nextLabel(task) : "";
  const block = task.staged && task.loaded && !unsplit ? advanceBlock(task) : "";
  return (
    <div className="flex flex-wrap items-center justify-end gap-2">
      <button type="button" disabled={busy} onClick={() => onOpen("cancel")} className={`${DANGER_BTN} mr-auto`}><Ban className="w-4 h-4" /> Hủy nhiệm vụ</button>
      {block && <p className="type-meta text-[#6E7078] dark:text-gray-400">{block}</p>}
      <button type="button" disabled={busy} onClick={() => onOpen("rename")} className={GHOST_BTN}><PencilLine className="w-4 h-4" /> Đổi tên</button>
      {ready && peopleReady && (!task.staged || task.stage === 1) && (
        <button type="button" disabled={busy} onClick={() => onOpen("split")} className={unsplit ? PRIMARY_BTN : GHOST_BTN}><Users className="w-4 h-4" /> {unsplit ? "Chia việc" : "Chia lại"}</button>
      )}
      {!unsplit && (!task.staged || canExtend(task)) && <button type="button" disabled={busy} onClick={() => onOpen("extend")} className={GHOST_BTN}><CalendarPlus className="w-4 h-4" /> {task.staged ? `Gia hạn ${stageNameOf(task)}` : "Gia hạn"}</button>}
      {next && (
        <button type="button" disabled={busy || Boolean(block)} onClick={() => onOpen("advance")} className={`${task.action?.label === "Chuyển được rồi" ? PRIMARY_BTN : GHOST_BTN} disabled:opacity-45 disabled:cursor-not-allowed`}>{next} <ArrowRight className="w-4 h-4" /></button>
      )}
    </div>
  );
}
