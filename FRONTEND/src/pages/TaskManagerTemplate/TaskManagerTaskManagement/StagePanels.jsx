// Nội dung từng giai đoạn trong phần mở rộng của một nhiệm vụ
import { useQuery } from "@tanstack/react-query";
import { coordinationService } from "../../../services/coordinationService";
import { useState } from "react";
import { Check, ChevronDown, Users } from "lucide-react";
import { ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { DONE } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { AssignPanel, AssignedChildren } from "./AssignPanel";
import { Chip, Head, Note, PersonRow, PhaseTag, ReviewCard, ReviewerList } from "./shared";
import { Count } from "./StageTimeline";
import { BAR, childrenOf, dm, evenSplit, fmt, isContribution, mergeReviewers, missingContrib, rangeOf, recordedInStage1, redoGroups, speakerPace, stage1Speakers } from "./stageModel";
import { CANCEL_BTN, GHOST_BTN, PANEL, PRIMARY_BTN, SELECT } from "./styles";
import { useStage1Recordings } from "./useTaskManagement";

/* ---------- 1. Ghi âm / Đóng góp ---------- */
function WorkPanel({ task }) {
  const contrib = isContribution(task);
  const live = task.stage === 1;
  const verb = contrib ? "viết" : "ghi";
  // Từ Ghi bù mới có câu đạt sau khi ghi lại, lúc đó cần thêm số câu đạt tới hiện tại của từng người
  const showPassed = !contrib && task.stage > 2;
  const { bySpeaker, failed } = useStage1Recordings(task);
  const PACE = {
    slow: { label: contrib ? "Viết chậm" : "Ghi chậm", tone: "warn", order: 0 },
    ok: { label: "Đúng tiến độ", tone: "plain", order: 1 },
    done: { label: "Đã xong", tone: "good", order: 2 },
    unknown: { label: failed ? "Không tải được" : "Đang tải...", tone: "plain", order: 1 },
  };
  const rows = stage1Speakers(task, bySpeaker).map((p) => {
    const missing = Math.max(0, p.targetQty - p.recorded);
    const pace = p.recorded == null ? PACE.unknown : live ? PACE[speakerPace(task, p)] : missing ? { label: `Thiếu ${fmt(missing)} câu`, tone: "warn", order: 0 } : PACE.done;
    return { ...p, missing, pace };
  }).sort((a, b) => a.pace.order - b.pace.order);
  const slow = rows.filter((p) => p.pace === PACE.slow).length;
  const known = rows.every((p) => p.recorded != null);
  return (
    <div className={PANEL}>
      <Head title={<>{live ? `Speaker đang ${verb}` : `Speaker đã ${verb}`}<PhaseTag task={task} stage={1} /></>}>
        <Count value={known ? rows.reduce((n, p) => n + p.recorded, 0) : recordedInStage1(task)} label={`/ ${fmt(task.target)} câu đã ${verb}`} />
        {known && <Count value={rows.filter((p) => !p.missing).length} label={`/ ${rows.length} người xong`} color="#1E7A4F" />}
        {slow > 0 && <Count value={slow} label={`${verb} chậm`} color="#8B5E0F" />}
      </Head>
      <ul className="border-t border-[#EFEDE6] dark:border-gray-800 divide-y divide-[#EFEDE6] dark:divide-gray-800">
        {rows.map((p) => (
          <li key={p.userId} className={`px-4 py-2 grid ${showPassed ? "grid-cols-[170px_minmax(80px,1fr)_84px_120px_130px]" : "grid-cols-[170px_minmax(80px,1fr)_84px_120px]"} items-center gap-3 type-meta`}>
            <span className="truncate text-[#16171C] dark:text-gray-100" title={p.fullName}>{p.fullName}</span>
            <ProgressBar done={p.recorded ?? 0} target={p.targetQty} color={DONE} />
            <span className="tabular-nums text-right text-[#4A4C53] dark:text-gray-300">{p.recorded == null ? "–" : fmt(p.recorded)} / {fmt(p.targetQty)}</span>
            <span><Chip tone={p.pace.tone}>{p.pace.label}</Chip></span>
            {showPassed && <span className="tabular-nums text-right whitespace-nowrap text-[#6E7078] dark:text-gray-400" title="Tính cả câu đã ghi lại">hiện đạt {fmt(p.passed)} câu</span>}
          </li>
        ))}
      </ul>
    </div>
  );
}

/* ---------- 2. Kiểm duyệt ---------- */
// Danh sách reviewer để tick, mở ngay trong khung nên không bị bảng cắt mất.
// people: [{ userId, fullName, tag, locked }], extra(p): phần hiện bên phải khi đã tick
function ReviewerChecklist({ people, ids, busy, onToggle, extra }) {
  const [query, setQuery] = useState("");
  const q = query.trim().toLowerCase();
  const shown = people.filter((p) => p.fullName.toLowerCase().includes(q));
  return (
    <>
      {people.length > 6 && <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Tìm reviewer" aria-label="Tìm reviewer" className={`${SELECT} mt-2 !cursor-text`} />}
      <ul aria-label="Danh sách reviewer" className="mt-2 max-h-[184px] overflow-y-auto rounded-lg border border-[#E5E2D8] dark:border-gray-700 divide-y divide-[#EFEDE6] dark:divide-gray-800">
        {shown.map((p) => {
          const on = ids.includes(p.userId);
          const locked = busy || p.locked;
          return (
            <li key={p.userId}>
              <label className={`min-h-10 px-3 flex items-center gap-2.5 ${on ? "bg-[#15803D]/[0.06]" : ""} ${locked ? "opacity-50 cursor-not-allowed" : "cursor-pointer hover:bg-[#F7F5EF] dark:hover:bg-gray-800"}`}>
                <input type="checkbox" checked={on} disabled={locked} onChange={() => onToggle(p.userId)} className="w-4 h-4 shrink-0 accent-[#15803D] cursor-[inherit]" />
                <span className="min-w-0 truncate text-[#16171C] dark:text-gray-100" title={p.fullName}>{p.fullName}</span>
                {p.tag && <span className="shrink-0 type-caption text-[#6E7078] dark:text-gray-400">{p.tag}</span>}
                {on && extra?.(p)}
              </label>
            </li>
          );
        })}
        {!shown.length && <li className="px-3 py-3 text-[#6E7078] dark:text-gray-400">{people.length ? "Không tìm thấy reviewer nào." : "Chưa có reviewer nào để giao."}</li>}
      </ul>
    </>
  );
}

const SMALL = "!h-8 !px-3 !rounded-lg";

// Giao câu báo lỗi: lúc mở chưa ai được chọn
function ReviewerPicker({ people, saved, waiting, busy, onCancel, onSave }) {
  const [ids, setIds] = useState([]);
  const planned = new Map(evenSplit(ids, waiting).map((p) => [p.toId, p.count]));
  const full = ids.length >= waiting; // mỗi người ít nhất 1 câu
  const rows = people.map((p) => ({ ...p, tag: saved.includes(p.userId) ? "đang giữ câu" : "", locked: !ids.includes(p.userId) && full && waiting !== 1 }));
  const nameOf = (id) => people.find((p) => p.userId === id)?.fullName;
  const toggle = (id) => setIds(ids.includes(id) ? ids.filter((x) => x !== id) : waiting === 1 ? [id] : [...ids, id]);
  return (
    <div>
      <ReviewerChecklist people={rows} ids={ids} busy={busy} onToggle={toggle} extra={(p) => <span className="ml-auto shrink-0 tabular-nums font-label text-[#15803D] dark:text-[#86EFAC]">{fmt(planned.get(p.userId))} câu</span>} />
      <div className="pt-2.5 flex flex-wrap items-center justify-end gap-2">
        <span className="mr-auto text-[#6E7078] dark:text-gray-400" aria-live="polite">
          {!ids.length ? "Chưa chọn ai" : ids.length > 1 ? `Đã chọn ${ids.length} người, số câu chia đều` : "Đã chọn 1 người"}
        </span>
        <button type="button" disabled={busy} onClick={onCancel} className={`${CANCEL_BTN} ${SMALL}`}>Hủy</button>
        <button type="button" disabled={busy || !ids.length || ids.length > waiting} onClick={() => onSave(ids)} className={`${PRIMARY_BTN} ${SMALL}`}><Check className="w-4 h-4" /> Giao {fmt(waiting)} câu{ids.length ? ` cho ${ids.length === 1 ? nameOf(ids[0]) : `${ids.length} người`}` : ""}</button>
      </div>
    </div>
  );
}

// API chỉ trả số lượng theo từng reviewer, không trả lý do hay kết quả của từng câu báo lỗi.
// BE tự giao sẵn cho một reviewer khi có câu báo lỗi, nên phải ghi rõ câu đã được giao cho ai
function ReportPicker({ taskId, nameOf, onSave, ...picker }) {
  const [selected, setSelected] = useState([]);
  const { data = [], isPending, isError, refetch } = useQuery({
    queryKey: ["manager-tasks", "reports", taskId],
    queryFn: () => coordinationService.getReports(taskId),
  });
  const ids = data.filter((row) => selected.includes(row.proposalId)).map((row) => row.proposalId);
  if (isPending) return <p>Đang tải câu báo lỗi…</p>;
  if (isError) return <button type="button" onClick={() => refetch()}>Không tải được. Thử lại</button>;
  if (!data.length) return <p>Không còn câu chờ duyệt.</p>;
  return (
    <>
      <div className="max-h-56 overflow-auto py-2">
        {data.map(({ proposalId, scriptId, assignedReviewerId }) => (
          <label key={proposalId} className="flex items-center gap-2 py-1">
            <input type="checkbox" disabled={picker.busy} checked={selected.includes(proposalId)}
              onChange={(e) => setSelected(e.target.checked ? [...selected, proposalId] : selected.filter((id) => id !== proposalId))} />
            {scriptId} · {assignedReviewerId ? nameOf(assignedReviewerId) : "Chưa giao"}
          </label>
        ))}
      </div>
      <ReviewerPicker {...picker} waiting={ids.length} onSave={(users) => onSave(users, ids)} />
    </>
  );
}

function ReportCard({ task, pool, busy, onSave }) {
  const [picking, setPicking] = useState(false);
  const { total, done, waiting, loads } = task.reports;
  const assigned = loads.filter((l) => l.reviewerId);
  const saved = assigned.filter((l) => l.waiting > 0).map((l) => l.reviewerId);
  const unassigned = waiting - assigned.reduce((n, l) => n + l.waiting, 0);
  const canEdit = !task.closed && !task.cancelled && waiting > 0;
  const nameOf = (id) => pool.find((p) => p.userId === id)?.fullName || task.reviewers.find((p) => p.userId === id)?.fullName || `Reviewer #${id}`;
  // Người đang giữ câu có thể không còn trong danh sách reviewer đang hoạt động
  const people = [...saved.filter((id) => !pool.some((p) => p.userId === id)).map((userId) => ({ userId, fullName: nameOf(userId) })), ...pool];
  const open = canEdit && picking;
  const save = async (ids, proposalIds) => {
    if (await onSave(ids, proposalIds)) setPicking(false);
  };
  return (
    <ReviewCard
      title="Câu báo lỗi"
      hint="Mỗi câu chỉ cần 1 reviewer duyệt."
      value={done} total={total} unit="đã duyệt"
      parts={[{ label: "Đã duyệt", value: done, color: BAR.pass }, { label: "Chờ", value: waiting, color: BAR.wait }]}
    >
      {canEdit && (
        <button type="button" disabled={busy} aria-expanded={open} onClick={() => setPicking(!open)} className={`${SELECT} mt-1 flex items-center justify-between gap-2 text-left hover:border-[#15803D] ${open ? "!border-[#15803D]" : ""}`}>
          Chọn người kiểm duyệt
          <ChevronDown className={`w-4 h-4 shrink-0 text-[#6E7078] transition-transform duration-200 ${open ? "rotate-180" : ""}`} />
        </button>
      )}
      {open ? <ReportPicker taskId={task.taskId} nameOf={nameOf} people={people} saved={saved} busy={busy} onCancel={() => setPicking(false)} onSave={save} /> : (
        <>
          <p className="pt-2 text-[#6E7078] dark:text-gray-400">
            {assigned.length ? (canEdit ? "Đang giao cho" : "Đã giao cho") : "Chưa giao cho ai"}
            {canEdit && assigned.length > 0 && unassigned > 0 && <span className="text-[#B42318] dark:text-[#F59B9B]"> · {fmt(unassigned)} câu chưa giao</span>}
          </p>
          <ul>{assigned.map((l) => <PersonRow key={l.reviewerId} name={nameOf(l.reviewerId)} done={l.total - l.waiting} total={l.total} />)}</ul>
        </>
      )}
    </ReviewCard>
  );
}

function RecordingReview({ task, reviewersPool, minimumReviewers, busy, onEditReviewers, onReportReviewers }) {
  const p = task.totals;
  const past = task.stage > 2;
  // Sang Ghi bù thì câu chưa đạt chuyển vào nhiệm vụ con; câu còn ở nhiệm vụ gốc và đạt là đạt ngay lần đầu
  const firstPass = task.items.filter((i) => i.taskId === task.taskId && i.status === "Approved").length;
  // Hết hạn mà chưa duyệt kịp thì câu vẫn nằm chờ ở nhiệm vụ gốc
  const recorded = recordedInStage1(task);
  const waiting = task.items.filter((i) => i.taskId === task.taskId && i.status === "PendingReview").length;
  const reviewed = Math.max(firstPass, recorded - waiting);
  // Chưa duyệt hết mới đổi được người; BE không cho sửa nhiệm vụ duyệt đã xong
  const canEdit = task.stage === 2 && !task.cancelled && task.reviewTaskId && minimumReviewers && p.reviewed < p.targetQty;
  return (
    <div className={`grid gap-3 ${task.reports ? "lg:grid-cols-2" : ""}`}>
      <ReviewCard
        title={<>Bản ghi<PhaseTag task={task} stage={2} /></>}
        wide={!task.reports}
        value={past ? reviewed : p.reviewed} total={past ? recorded : p.submitted} unit="câu đã duyệt"
        parts={past
          ? [{ label: "Đạt ngay", value: firstPass, color: BAR.pass }, { label: "Ghi lại", value: reviewed - firstPass, color: BAR.fail }, { label: "Chờ", value: recorded - reviewed, color: BAR.wait }]
          : [{ label: "Đạt", value: p.approved, color: BAR.pass }, { label: "Ghi lại", value: p.rejected, color: BAR.fail }, { label: "Chờ", value: p.pendingReview, color: BAR.wait }]}
      >
        {past ? (
          <ul>{task.reviewers.map((r) => <li key={r.userId} className="min-h-8 flex items-center justify-between gap-3"><span className="truncate text-[#16171C] dark:text-gray-100">{r.fullName}</span><span className="tabular-nums text-[#6E7078] dark:text-gray-400">{fmt(r.done)} câu đã duyệt</span></li>)}</ul>
        ) : (
          <ReviewerList
            people={task.reviewers} unit="câu"
            action={canEdit && <button type="button" disabled={busy} onClick={onEditReviewers} className={GHOST_BTN}><Users className="w-4 h-4" /> Đổi reviewer</button>}
          />
        )}
      </ReviewCard>
      {task.reports && <ReportCard task={task} pool={reviewersPool} busy={busy} onSave={onReportReviewers} />}
    </div>
  );
}

function ContributionReview({ task, pool, busy, onAssign, onWithdraw }) {
  const p = task.totals;
  const extra = childrenOf(task, "Supplement");
  const missing = task.closed || task.cancelled ? 0 : missingContrib(task);
  return (
    <div className="space-y-3">
      <ReviewCard
        wide title={<>Câu đóng góp<PhaseTag task={task} stage={2} /></>} value={p.reviewed} total={p.submitted} unit="câu đã duyệt"
        parts={[{ label: "Đạt", value: p.approved, color: BAR.pass }, { label: "Không đạt", value: p.rejected, color: BAR.fail }, { label: "Chờ", value: p.pendingReview, color: BAR.wait }]}
      >
        <ReviewerList people={task.reviewers} unit="câu được giao" />
      </ReviewCard>
      {missing > 0 && (
        <AssignPanel
          task={task} title={`Còn thiếu ${fmt(missing)} câu so với chỉ tiêu`} hint="Giao speaker viết bổ sung trong giai đoạn này."
          groups={[{ key: "supplement", name: "Đóng góp bổ sung", sub: `${fmt(missing)} câu cần viết thêm`, count: missing }]}
          pool={pool} busy={busy} onAssign={onAssign}
        />
      )}
      <AssignedChildren title="Đóng góp bổ sung" rows={extra} live={!task.closed && !task.cancelled} busy={busy} onWithdraw={onWithdraw} doneLabel="đã viết" />
    </div>
  );
}

/* ---------- 3. Ghi bù, 4. Dự phòng ---------- */
const REASON = { Rejected: "ghi sai", Missing: "chưa ghi", Partial: "ghi thiếu 1 bản" };
const reasonText = (items) => Object.entries(REASON).map(([s, label]) => [items.filter((i) => i.status === s).length, label]).filter(([n]) => n).map(([n, label]) => `${fmt(n)} ${label}`).join(", ");

function RedoPanel({ task, stage, pool, busy, onAssign, onWithdraw }) {
  const live = task.stage === stage && !task.cancelled;
  const rows = childrenOf(task, stage === 3 ? "Retake" : "Reserve");
  const nameOf = (id) => [...task.assignees, ...pool].find((p) => p.userId === id)?.fullName || (id ? `Speaker #${id}` : "Chưa có người ghi");
  const groups = stage === 4 && live
    ? redoGroups(task).map((g) => ({ key: String(g.fromUserId), fromUserId: g.fromUserId, ids: g.items.map((i) => i.taskScriptId), name: nameOf(g.fromUserId), sub: reasonText(g.items), count: g.items.length }))
    : [];
  const sum = (key) => rows.reduce((n, r) => n + r[key], 0);
  return (
    <div className="space-y-3">
      {groups.length > 0 && <AssignPanel key={groups.map((g) => g.key).join()} task={task} title="Câu vẫn còn thiếu" hint="Chuyển cho người khác, gợi ý sẵn người ghi đạt cao nhất." groups={groups} pool={pool} busy={busy} onAssign={onAssign} />}
      {rows.length > 0 && (
        <>
          <AssignedChildren title={stage === 3 ? <>{live ? "Chính người đã ghi đang ghi lại" : "Chính người đã ghi ghi lại"}<PhaseTag task={task} stage={3} /></> : <>Đã giao cho người khác<PhaseTag task={task} stage={4} /></>} rows={rows} live={live && stage === 4} busy={busy} onWithdraw={onWithdraw} doneLabel="đã ghi" />
          <ReviewCard
            wide title="Duyệt lại" value={sum("passed") + sum("failed")} total={sum("recorded")} unit="câu đã duyệt"
            parts={[{ label: "Đạt", value: sum("passed"), color: BAR.pass }, { label: "Chưa đạt", value: sum("failed"), color: BAR.fail }, { label: "Chờ", value: sum("waiting"), color: BAR.wait }]}
          >
            <ReviewerList people={mergeReviewers(rows)} unit="câu" />
          </ReviewCard>
        </>
      )}
      {!groups.length && !rows.length && <div className={PANEL}><Note>{live ? "Không có câu nào cần giao lại." : `Không có câu nào phải ${stage === 3 ? "ghi bù" : "chuyển người khác"}.`}</Note></div>}
    </div>
  );
}

function FuturePanel({ task, stage }) {
  const { from, to } = rangeOf(task, stage);
  const s = task.schedule;
  const text = isContribution(task)
    ? `Reviewer duyệt câu đã viết đến ${dm(to)}.`
    : {
        2: `Reviewer duyệt bản ghi đến ${dm(to)}.`,
        3: `Câu chưa đạt tự giao lại cho chính người đã ghi, ghi lại đến ${dm(s.redoEnd)}, duyệt lại đến ${dm(s.redoReviewEnd)}.`,
        4: `Câu vẫn chưa đạt thì bạn chuyển cho người khác ghi đến ${dm(to)}.`,
      }[stage];
  return <div className={PANEL}><Note>Bắt đầu ngày {dm(from)}. {text}</Note></div>;
}

export default function StagePanel({ task, stage, pool, reviewersPool, minimumReviewers, busy, onAssign, onWithdraw, onEditReviewers, onReportReviewers }) {
  if (!task.assignees.length) return <div className={PANEL}><Note>Chưa chia cho ai. Bấm “Chia việc” để chọn speaker và reviewer.</Note></div>;
  if (stage > task.stage) return <FuturePanel task={task} stage={stage} />;
  const common = { task, pool, busy, onAssign, onWithdraw };
  return (
    <div className="space-y-3">
      {stage === 1 ? <WorkPanel task={task} />
        : isContribution(task) ? <ContributionReview {...common} />
          : stage === 2 ? <RecordingReview task={task} reviewersPool={reviewersPool} minimumReviewers={minimumReviewers} busy={busy} onEditReviewers={onEditReviewers} onReportReviewers={onReportReviewers} />
            : <RedoPanel key={stage} stage={stage} {...common} />}
    </div>
  );
}
