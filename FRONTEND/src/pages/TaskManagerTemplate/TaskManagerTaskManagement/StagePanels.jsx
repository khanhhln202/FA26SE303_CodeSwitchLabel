// Nội dung từng giai đoạn trong phần mở rộng của một nhiệm vụ
import { useState } from "react";
import { Check, PackagePlus, Plus, X } from "lucide-react";
import { ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { DONE } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { AssignPanel, AssignedChildren } from "./AssignPanel";
import { Chip, Head, Note, PersonRow, PhaseTag, ReviewCard, ReviewerList } from "./shared";
import { Count } from "./StageTimeline";
import { BAR, childrenOf, dm, evenSplit, fmt, isContribution, mergeReviewers, missingContrib, needsReplacement, rangeOf, redoGroups, speakerPace, speakersOf } from "./stageModel";
import { CANCEL_BTN, PANEL, PRIMARY_BTN, SELECT } from "./styles";

/* ---------- 1. Ghi âm / Đóng góp ---------- */
function WorkPanel({ task }) {
  const contrib = isContribution(task);
  const live = task.stage === 1;
  const verb = contrib ? "viết" : "ghi";
  const { from, to } = rangeOf(task, 1);
  const PACE = {
    slow: { label: contrib ? "Viết chậm" : "Ghi chậm", tone: "warn", order: 0 },
    ok: { label: "Đúng tiến độ", tone: "plain", order: 1 },
    done: { label: "Đã xong", tone: "good", order: 2 },
  };
  const rows = speakersOf(task).map((p) => {
    // Ghi âm qua giai đoạn sau: phần ghi bù đã trộn vào, nên hiện số câu đạt tới hiện tại
    const value = live || contrib ? p.recorded : p.passed;
    const missing = Math.max(0, p.targetQty - value);
    const pace = live ? PACE[speakerPace(task, p)] : missing ? { label: `Thiếu ${fmt(missing)} câu`, tone: "warn", order: 0 } : PACE.done;
    return { ...p, value, missing, pace };
  }).sort((a, b) => a.pace.order - b.pace.order);
  const slow = rows.filter((p) => p.pace === PACE.slow).length;
  return (
    <div className={PANEL}>
      <Head title={<>{live ? `Speaker đang ${verb}` : contrib ? "Speaker đã viết" : "Kết quả của từng speaker tới hiện tại"}<PhaseTag from={from} to={to} /></>}>
        <Count value={rows.reduce((n, p) => n + p.value, 0)} label={`/ ${fmt(task.target)} câu ${live || contrib ? `đã ${verb}` : "đạt"}`} />
        <Count value={rows.filter((p) => !p.missing).length} label={`/ ${rows.length} người xong`} color="#1E7A4F" />
        {slow > 0 && <Count value={slow} label={`${verb} chậm`} color="#8B5E0F" />}
      </Head>
      <ul className="border-t border-[#EFEDE6] dark:border-gray-800 divide-y divide-[#EFEDE6] dark:divide-gray-800">
        {rows.map((p) => (
          <li key={p.userId} className="px-4 py-2 grid grid-cols-[170px_minmax(80px,1fr)_84px_120px] items-center gap-3 type-meta">
            <span className="truncate text-[#16171C] dark:text-gray-100" title={p.fullName}>{p.fullName}</span>
            <ProgressBar done={p.value} target={p.targetQty} color={DONE} />
            <span className="tabular-nums text-right text-[#4A4C53] dark:text-gray-300">{fmt(p.value)} / {fmt(p.targetQty)}</span>
            <span><Chip tone={p.pace.tone}>{p.pace.label}</Chip></span>
          </li>
        ))}
      </ul>
    </div>
  );
}

/* ---------- Câu báo lỗi đã hết câu thay ---------- */
function ReplacePanel({ task, count, busy, onReplace }) {
  return (
    <div className={`${PANEL} px-4 py-3 flex flex-wrap items-center gap-3 type-meta`}>
      <p className="mr-auto text-[#16171C] dark:text-gray-100">
        <b className="font-label">{fmt(count)} câu báo lỗi chưa có câu thay.</b>{" "}
        <span className="text-[#6E7078] dark:text-gray-400">{task.batchId ? `Lấy câu sẵn sàng từ ${task.batchName || "kho"} để speaker ghi tiếp.` : "Nhiệm vụ không gắn với kho nào nên không lấy thêm câu được."}</span>
      </p>
      {task.batchId && <button type="button" disabled={busy} onClick={() => onReplace(count)} className={PRIMARY_BTN}><PackagePlus className="w-4 h-4" /> Bổ sung {fmt(count)} câu</button>}
    </div>
  );
}

/* ---------- 2. Kiểm duyệt ---------- */
// API chỉ trả số lượng theo từng reviewer, không trả lý do hay kết quả của từng câu báo lỗi
function ReportCard({ task, pool, busy, onSave }) {
  const [draft, setDraft] = useState(null); // chọn xong phải bấm Giao mới lưu
  const { total, done, waiting, loads } = task.reports;
  const saved = loads.filter((l) => l.reviewerId && l.waiting > 0).map((l) => l.reviewerId);
  const ids = draft ?? saved;
  const dirty = draft !== null && draft.join() !== saved.join();
  const canEdit = !task.closed && !task.cancelled && waiting > 0;
  const nameOf = (id) => pool.find((p) => p.userId === id)?.fullName || task.reviewers.find((p) => p.userId === id)?.fullName || `Reviewer #${id}`;
  const free = pool.filter((p) => !ids.includes(p.userId));
  const planned = new Map(evenSplit(ids, waiting).map((p) => [p.toId, p.count]));
  const finished = loads.filter((l) => l.reviewerId && !ids.includes(l.reviewerId) && l.total > l.waiting);
  const save = async () => {
    if (await onSave(ids, waiting)) setDraft(null);
  };
  return (
    <ReviewCard
      title="Câu báo lỗi"
      hint="Mỗi câu chỉ cần 1 reviewer duyệt."
      value={done} total={total} unit="đã duyệt"
      parts={[{ label: "Đã duyệt", value: done, color: BAR.pass }, { label: "Chờ", value: waiting, color: BAR.wait }]}
    >
      {canEdit && <p className="pt-1 text-[#6E7078] dark:text-gray-400">Giao cho reviewer{!ids.length && <span className="text-[#B42318] dark:text-[#F59B9B]"> · {fmt(waiting)} câu chưa giao</span>}</p>}
      <ul>
        {canEdit && ids.map((id) => {
          const load = loads.find((l) => l.reviewerId === id);
          return (
            <PersonRow
              key={id}
              done={dirty ? 0 : load.total - load.waiting}
              total={dirty ? planned.get(id) : load.total}
              name={
                <select value={id} disabled={busy} aria-label="Đổi reviewer phụ trách" onChange={(e) => setDraft(ids.map((x) => (x === id ? Number(e.target.value) : x)))} className={`${SELECT} !h-8 my-1`}>
                  {!pool.some((p) => p.userId === id) && <option value={id}>{nameOf(id)}</option>}
                  {pool.filter((p) => p.userId === id || !ids.includes(p.userId)).map((p) => <option key={p.userId} value={p.userId}>{p.fullName}</option>)}
                </select>
              }
            >
              {ids.length > 1 && <button type="button" onClick={() => setDraft(ids.filter((x) => x !== id))} aria-label={`Bỏ ${nameOf(id)}`} title="Bỏ người này, chia đều lại" className="w-6 h-6 -mr-1 rounded inline-flex items-center justify-center hover:text-[#B42318] cursor-pointer"><X className="w-3.5 h-3.5" /></button>}
            </PersonRow>
          );
        })}
        {(canEdit ? finished : loads.filter((l) => l.reviewerId)).map((l) => <PersonRow key={l.reviewerId} name={nameOf(l.reviewerId)} done={l.total - l.waiting} total={canEdit ? l.total - l.waiting : l.total} />)}
      </ul>
      {canEdit && free.length > 0 && ids.length < waiting && (
        <label className="relative mt-1 inline-flex items-center gap-1 font-label text-[#15803D] dark:text-[#86EFAC] cursor-pointer rounded focus-within:shadow-[0_0_0_2px_#15803D]">
          <Plus className="w-3.5 h-3.5" /> Thêm reviewer
          <select value="" aria-label="Thêm reviewer duyệt câu báo lỗi" onChange={(e) => e.target.value && setDraft([...ids, Number(e.target.value)])} className="absolute inset-0 w-full opacity-0 cursor-pointer">
            <option value="">Chọn reviewer</option>
            {free.map((p) => <option key={p.userId} value={p.userId}>{p.fullName}</option>)}
          </select>
        </label>
      )}
      {canEdit && dirty && (
        <div className="pt-2 flex justify-end gap-2">
          <button type="button" onClick={() => setDraft(null)} className={`${CANCEL_BTN} !h-8 !px-3 !rounded-lg`}>Hủy</button>
          <button type="button" disabled={busy || !ids.length} onClick={save} className={`${PRIMARY_BTN} !h-8 !px-3 !rounded-lg`}><Check className="w-4 h-4" /> Giao {fmt(waiting)} câu cho {ids.length === 1 ? nameOf(ids[0]) : `${ids.length} người`}</button>
        </div>
      )}
    </ReviewCard>
  );
}

function RecordingReview({ task, reviewersPool, busy, onReportReviewers }) {
  const p = task.totals;
  const past = task.stage > 2;
  // Sang Ghi bù thì câu chưa đạt chuyển vào nhiệm vụ con; câu còn ở nhiệm vụ gốc và đạt là đạt ngay lần đầu
  const firstPass = task.items.filter((i) => i.taskId === task.taskId && i.status === "Approved").length;
  const { from, to } = rangeOf(task, 2);
  return (
    <div className={`grid gap-3 ${task.reports ? "lg:grid-cols-2" : ""}`}>
      <ReviewCard
        title={<>Bản ghi<PhaseTag from={from} to={to} /></>}
        wide={!task.reports}
        value={past ? firstPass : p.reviewed} total={past ? task.target : p.submitted} unit={past ? "câu đạt ngay" : "câu đã duyệt"}
        parts={past
          ? [{ label: "Đạt ngay", value: firstPass, color: BAR.pass }, { label: "Chuyển sang ghi bù", value: task.target - firstPass, color: BAR.fail }]
          : [{ label: "Đạt", value: p.approved, color: BAR.pass }, { label: "Ghi lại", value: p.rejected, color: BAR.fail }, { label: "Chờ", value: p.pendingReview, color: BAR.wait }]}
      >
        {past ? (
          <ul>{task.reviewers.map((r) => <li key={r.userId} className="min-h-8 flex items-center justify-between gap-3"><span className="truncate text-[#16171C] dark:text-gray-100">{r.fullName}</span><span className="tabular-nums text-[#6E7078] dark:text-gray-400">{fmt(r.done)} bản ghi đã duyệt</span></li>)}</ul>
        ) : <ReviewerList people={task.reviewers} unit="bản ghi" />}
      </ReviewCard>
      {task.reports && <ReportCard task={task} pool={reviewersPool} busy={busy} onSave={onReportReviewers} />}
    </div>
  );
}

function ContributionReview({ task, pool, busy, onAssign, onWithdraw }) {
  const p = task.totals;
  const { from, to } = rangeOf(task, 2);
  const extra = childrenOf(task, "Supplement");
  const missing = task.closed || task.cancelled ? 0 : missingContrib(task);
  return (
    <div className="space-y-3">
      <ReviewCard
        wide title={<>Câu đóng góp<PhaseTag from={from} to={to} /></>} value={p.reviewed} total={p.submitted} unit="câu đã duyệt"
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
  const { from, to } = rangeOf(task, stage);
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
          <AssignedChildren title={stage === 3 ? <>Chính người đã ghi đang ghi lại<PhaseTag from={from} to={to} /></> : "Đã giao cho người khác"} rows={rows} live={live && stage === 4} busy={busy} onWithdraw={onWithdraw} doneLabel="đã ghi" />
          <ReviewCard
            wide title="Duyệt lại" value={sum("passed") + sum("failed")} total={sum("recorded")} unit="câu đã duyệt"
            parts={[{ label: "Đạt", value: sum("passed"), color: BAR.pass }, { label: "Chưa đạt", value: sum("failed"), color: BAR.fail }, { label: "Chờ", value: sum("waiting"), color: BAR.wait }]}
          >
            <ReviewerList people={mergeReviewers(rows)} unit="bản ghi" />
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

export default function StagePanel({ task, stage, pool, reviewersPool, busy, onAssign, onWithdraw, onReplace, onReportReviewers }) {
  if (!task.assignees.length) return <div className={PANEL}><Note>Chưa chia cho ai. Bấm “Chia việc” để chọn speaker và reviewer.</Note></div>;
  if (stage > task.stage) return <FuturePanel task={task} stage={stage} />;
  const lack = task.closed || task.cancelled ? 0 : needsReplacement(task);
  const common = { task, pool, busy, onAssign, onWithdraw };
  return (
    <div className="space-y-3">
      {lack > 0 && <ReplacePanel task={task} count={lack} busy={busy} onReplace={onReplace} />}
      {stage === 1 ? <WorkPanel task={task} />
        : isContribution(task) ? <ContributionReview {...common} />
          : stage === 2 ? <RecordingReview task={task} reviewersPool={reviewersPool} busy={busy} onReportReviewers={onReportReviewers} />
            : <RedoPanel key={stage} stage={stage} {...common} />}
    </div>
  );
}
