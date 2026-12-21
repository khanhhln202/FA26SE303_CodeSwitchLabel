import { Fragment, useState } from "react";
import { ArrowRight, Check, ChevronDown, PackagePlus, Plus, Send, Undo2, X } from "lucide-react";
import { ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { DONE, REVIEW } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { Count } from "./StageTimeline";
import {
  ISSUE, addDays, countIssues, defaultAssignee, diffDays, dm, fmt, handledOf, missedOf, paceOf, passedOf,
  rankSpeakers, reportReviewerIds, reportsOf, reserveDays, reviewCounts, stageRange, timeLeft, todayISO, weekday,
} from "./stageLogic";
import { CANCEL_BTN, PANEL, PRIMARY_BTN, SELECT, TONE } from "./styles";

export const CHIP = "inline-flex items-center px-2 py-0.5 rounded-full type-caption font-label whitespace-nowrap";
const PACE = {
  slow: { label: "Ghi chậm", cls: ISSUE.missed.cls, order: 1 },
  ok: { label: "Đúng tiến độ", cls: "!px-0 !font-normal text-[#6E7078] dark:text-gray-400", order: 2 },
  done: { label: "Đã xong", cls: "bg-[#E3F4EA] text-[#1E7A4F] dark:bg-[#173326] dark:text-[#7FD3A6]", order: 3 },
};

export const Head = ({ title, children }) => (
  <div className="px-4 py-3 flex flex-wrap items-center gap-x-4 gap-y-1">
    <p className="type-ui font-label text-[#16171C] dark:text-gray-100 mr-auto">{title}</p>
    {children}
  </div>
);
export const Note = ({ children }) => <p className="px-4 py-3 type-meta text-[#6E7078] dark:text-gray-400">{children}</p>;

/* ---------- 1. Ghi âm ---------- */
function RecordPanel({ task }) {
  const live = task.stage === 1;
  const paces = new Map(task.speakers.map((s) => [s.userId, paceOf(s, task.schedule)]));
  const rows = live ? [...task.speakers].sort((a, b) => PACE[paces.get(a.userId)].order - PACE[paces.get(b.userId)].order) : task.speakers;
  const total = (key) => [...paces.values()].filter((p) => p === key).length;

  return (
    <div className={PANEL}>
      <Head title={live ? "Speaker đang ghi" : "Kết quả khi hết hạn ghi"}>
        <Count value={rows.reduce((n, s) => n + handledOf(s), 0)} label={`/ ${fmt(task.target)} câu`} />
        <Count value={rows.filter((s) => missedOf(s) === 0).length} label="người xong" color="#1E7A4F" />
        {live && total("slow") > 0 && <Count value={total("slow")} label="ghi chậm" color="#8B5E0F" />}
      </Head>
      <ul className="border-t border-[#EFEDE6] dark:border-gray-800 divide-y divide-[#EFEDE6] dark:divide-gray-800">
        {rows.map((s) => {
          const handled = handledOf(s);
          const missed = missedOf(s);
          const reported = handled - s.recorded;
          const pace = live ? PACE[paces.get(s.userId)] : missed ? { label: `Thiếu ${fmt(missed)} câu`, cls: ISSUE.missed.cls } : { ...PACE.done, label: "Đúng hạn" };
          return (
            <li key={s.userId} className="px-4 py-2 grid grid-cols-[170px_minmax(80px,1fr)_84px_110px_120px] items-center gap-3 type-meta">
              <span className="truncate text-[#16171C] dark:text-gray-100" title={s.fullName}>{s.fullName}</span>
              <ProgressBar done={handled} target={s.quota} color={DONE} />
              <span className="tabular-nums text-right text-[#4A4C53] dark:text-gray-300">{fmt(handled)} / {fmt(s.quota)}</span>
              <span className="text-[#6E7078] dark:text-gray-400 whitespace-nowrap">{reported > 0 && `${reported} câu báo lỗi`}</span>
              <span><span className={`${CHIP} ${pace.cls}`}>{pace.label}</span></span>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

/* ---------- 2. Kiểm duyệt ---------- */
// Khung duyệt dùng chung: xong bao nhiêu -> kết quả (thanh màu + chú thích) -> ai đang duyệt
const BAR = { pass: "#1D9E75", fail: "#D9534A", info: "#3B82C4", next: "#A9C8E6", wait: "#B9B6AC" };
function ReviewCard({ title, hint, value, total, unit, parts, wide, children }) {
  const shown = parts.filter((p) => p.value > 0);
  return (
    <div className={`${PANEL} min-w-0 px-4 py-3.5 type-meta ${wide ? "grid gap-x-8 gap-y-3 lg:grid-cols-2" : ""}`}>
      <div>
        <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
          <p className="type-ui font-label text-[#16171C] dark:text-gray-100" title={hint}>{title}</p>
          <Count value={value} label={`/ ${fmt(total)} ${unit}`} />
        </div>
        <div className="mt-3 h-2 flex gap-0.5 rounded-full overflow-hidden bg-[#EFEDE6] dark:bg-gray-800" role="img" aria-label={shown.map((p) => `${p.label} ${fmt(p.value)}`).join(", ")}>
          {shown.filter((p) => p.color !== BAR.wait).map((p) => <span key={p.label} style={{ width: `${(p.value / Math.max(1, total)) * 100}%`, background: p.color }} />)}
        </div>
        <ul className="mt-2.5 flex flex-wrap gap-x-4 gap-y-1 text-[#6E7078] dark:text-gray-400">
          {shown.map((p) => (
            <li key={p.label} className="inline-flex items-center gap-1.5 whitespace-nowrap">
              <span className="w-2 h-2 rounded-full" style={{ background: p.color }} /> {p.label}
              <span className="tabular-nums font-label text-[#16171C] dark:text-gray-100">{fmt(p.value)}</span>
            </li>
          ))}
        </ul>
      </div>
      <div className={wide ? "lg:border-l border-[#EFEDE6] dark:border-gray-800 lg:pl-8" : "mt-3 pt-2 border-t border-[#EFEDE6] dark:border-gray-800"}>{children}</div>
    </div>
  );
}

// Một dòng cho mỗi reviewer: tên (hoặc ô chọn), thanh tiến độ, số đã duyệt / được giao
const PERSON = "min-h-8 grid grid-cols-[minmax(110px,150px)_minmax(48px,1fr)_auto] items-center gap-3";
const PersonRow = ({ name, done, total, children }) => (
  <li className={PERSON}>
    {typeof name === "string" ? <span className="truncate text-[#16171C] dark:text-gray-100" title={name}>{name}</span> : name}
    <ProgressBar done={done} target={total} color={REVIEW} />
    <span className="min-w-[68px] inline-flex items-center justify-end gap-1 tabular-nums text-[#6E7078] dark:text-gray-400">{fmt(done)} / {fmt(total)}{children}</span>
  </li>
);

// Mọi reviewer cùng duyệt mọi bản ghi; duyệt hết giai đoạn thì ai cũng đủ
const reviewerRows = (task, total, reviewed) =>
  task.reviewers.map((r, i) => ({ ...r, done: reviewed >= total ? total : Math.round(reviewed * (1 - (i * 0.12) / task.reviewers.length)) }));
function ReviewerList({ people, total }) {
  if (!people.length) return <p className="py-1.5 text-[#6E7078] dark:text-gray-400">Chưa có reviewer nào.</p>;
  return (
    <ul>
      {people.map((p) => <PersonRow key={p.userId} name={p.fullName} done={p.done} total={total} />)}
    </ul>
  );
}

const OUTCOME = {
  fixed: { label: "Đã sửa", color: BAR.pass, cls: "text-[#1E7A4F] dark:text-[#7FD3A6]" },
  valid: { label: "Không lỗi", color: BAR.info, cls: "text-[#0B4FB3] dark:text-[#9DBDF2]" },
  removed: { label: "Đã bỏ", color: BAR.fail, cls: "text-[#B42318] dark:text-[#F59B9B]" },
};
const LINK = "inline-flex items-center gap-1 cursor-pointer hover:text-[#15803D] transition-colors";

const PICK = "h-8 px-2 rounded-lg border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-meta text-[#16171C] dark:text-gray-100 outline-none cursor-pointer hover:border-[#15803D] focus:border-[#15803D] focus:shadow-[0_0_0_3px_rgba(22,163,74,0.12)]";

const AddReviewer = ({ free, onAdd }) => (
  <label className={`${LINK} relative font-label text-[#15803D] dark:text-[#86EFAC] rounded focus-within:shadow-[0_0_0_2px_#15803D]`}>
    <Plus className="w-3.5 h-3.5" /> Thêm reviewer
    <select value="" aria-label="Thêm reviewer duyệt câu báo lỗi" onChange={(e) => e.target.value && onAdd(Number(e.target.value))} className="absolute inset-0 w-full opacity-0 cursor-pointer">
      <option value="">Chọn reviewer</option>
      {free.map((p) => <option key={p.userId} value={p.userId}>{p.fullName}</option>)}
    </select>
  </label>
);

// Chọn reviewer mới là nháp, bấm "Giao" mới lưu; "Huỷ" thì về người đã giao trước đó
function useReviewerDraft(task, onSave) {
  const [draft, setDraft] = useState(null);
  const saved = reportReviewerIds(task);
  const ids = draft ?? saved;
  return {
    ids,
    setIds: setDraft,
    dirty: ids.join() !== saved.join(),
    reports: reportsOf({ ...task, reportReviewerIds: ids }),
    cancel: () => setDraft(null),
    save: () => {
      onSave(ids);
      setDraft(null);
    },
  };
}
const ConfirmAssign = ({ draft, count, pool }) => (
  <span className="inline-flex flex-wrap items-center gap-2">
    <button type="button" onClick={draft.cancel} className={`${CANCEL_BTN} !h-8 !px-3 !rounded-lg`}>Huỷ</button>
    <button type="button" onClick={draft.save} className={`${PRIMARY_BTN} !h-8 !px-3 !rounded-lg`}>
      <Check className="w-4 h-4" /> Giao {fmt(count)} câu cho {draft.ids.length === 1 ? pool.find((p) => p.userId === draft.ids[0])?.fullName : `${draft.ids.length} người`}
    </button>
  </span>
);

// Chưa giao cho ai: ô chọn viền đỏ
const FirstReviewer = ({ pool, onPick }) => (
  <select value="" aria-label="Chọn reviewer duyệt câu báo lỗi" onChange={(e) => e.target.value && onPick([Number(e.target.value)])} className={PICK.replace("border-[#E5E2D8] dark:border-gray-700", "border-[#B42318] dark:border-[#F59B9B]")}>
    <option value="">Chọn reviewer</option>
    {pool.map((p) => <option key={p.userId} value={p.userId}>{p.fullName}</option>)}
  </select>
);

// Giai đoạn Ghi âm: speaker vừa báo lỗi là manager giao reviewer được ngay, tới Kiểm duyệt thì duyệt
function ReportStrip({ task, pool, onSave }) {
  const [open, setOpen] = useState(false);
  const draft = useReviewerDraft(task, onSave);
  const { ids, reports, setIds: onChange } = draft;
  if (!reports.length) return null;
  const free = pool.filter((p) => !ids.includes(p.userId));
  return (
    <div className="space-y-3">
      <div className={`${PANEL} px-4 py-2.5 flex flex-wrap items-center gap-x-3 gap-y-2 type-meta`}>
        <p className="type-ui font-label text-[#16171C] dark:text-gray-100">{fmt(reports.length)} câu báo lỗi</p>
        <span className="text-[#6E7078] dark:text-gray-400">Giao cho reviewer</span>
        {!ids.length && <FirstReviewer pool={pool} onPick={onChange} />}
        {ids.map((id) => (
          <span key={id} className="inline-flex items-center gap-1">
            <select value={id} aria-label="Đổi reviewer phụ trách" onChange={(e) => onChange(ids.map((x) => (x === id ? Number(e.target.value) : x)))} className={PICK}>
              {pool.filter((p) => p.userId === id || !ids.includes(p.userId)).map((p) => <option key={p.userId} value={p.userId}>{p.fullName}</option>)}
            </select>
            {ids.length > 1 && (
              <>
                <span className="tabular-nums text-[#6E7078] dark:text-gray-400">{reports.filter((r) => r.reviewerId === id).length} câu</span>
                <button type="button" onClick={() => onChange(ids.filter((x) => x !== id))} aria-label={`Bỏ ${pool.find((p) => p.userId === id)?.fullName}`} title="Bỏ người này, chia đều lại" className="w-6 h-6 rounded inline-flex items-center justify-center text-[#6E7078] hover:text-[#B42318] cursor-pointer"><X className="w-3.5 h-3.5" /></button>
              </>
            )}
          </span>
        ))}
        {ids.length > 0 && free.length > 0 && ids.length < reports.length && <AddReviewer free={free} onAdd={(id) => onChange([...ids, id])} />}
        {draft.dirty && <ConfirmAssign draft={draft} count={reports.length} pool={pool} />}
        <span className="ml-auto inline-flex items-center gap-4 text-[#6E7078] dark:text-gray-400">
          Duyệt từ {dm(stageRange(task.schedule, 2).from)}
          <button type="button" aria-expanded={open} onClick={() => setOpen(!open)} className={LINK}>
            {open ? "Thu gọn" : `Xem ${fmt(reports.length)} câu`} <ChevronDown className={`w-3.5 h-3.5 transition-transform ${open ? "rotate-180" : ""}`} />
          </button>
        </span>
      </div>
      {open && <ReportList reports={reportsOf(task)} pool={pool} />}
    </div>
  );
}

// Câu speaker báo lỗi: đọc câu chữ chứ không nghe audio, mỗi câu 1 reviewer. Mặc định 1 người lo hết, thêm người thì chia đều
function ReportCard({ task, pool, open, onToggle, onSave }) {
  const draft = useReviewerDraft(task, onSave);
  const { ids, reports, setIds: onChange } = draft;
  const waiting = reports.filter((r) => !r.outcome);
  const nameOf = (id) => pool.find((p) => p.userId === id)?.fullName || "—";
  const free = pool.filter((p) => !ids.includes(p.userId));
  const canEdit = task.stage === 2 && waiting.length > 0;
  // Người đang được giao, rồi tới người đã duyệt trước khi manager đổi
  const people = [...new Set([...(canEdit ? ids : []), ...reports.map((r) => r.reviewerId)])].filter(Boolean);
  return (
    <ReviewCard
      title="Câu báo lỗi" hint="Speaker đã nhận câu thay ngay lúc báo lỗi nên không phải chờ. Câu đã sửa hoặc không lỗi thì trả về kho."
      value={reports.length - waiting.length} total={reports.length} unit="đã duyệt"
      parts={[
        ...Object.entries(OUTCOME).map(([key, o]) => ({ label: o.label, color: o.color, value: reports.filter((r) => r.outcome === key).length })),
        { label: "Chờ", color: BAR.wait, value: waiting.length },
      ]}
    >
      {canEdit && <p className="pt-1 text-[#6E7078] dark:text-gray-400">Giao cho reviewer</p>}
      {canEdit && !ids.length && (
        <div className="py-1 flex items-center justify-between gap-3">
          <FirstReviewer pool={pool} onPick={onChange} />
          <span className="text-[#B42318] dark:text-[#F59B9B]">{fmt(waiting.length)} câu chưa giao</span>
        </div>
      )}
      <ul>
        {people.map((id) => {
          const mine = reports.filter((r) => r.reviewerId === id);
          const editable = canEdit && ids.includes(id);
          return (
            <PersonRow
              key={id} done={mine.filter((r) => r.outcome).length} total={mine.length}
              name={editable ? (
                <select value={id} aria-label="Đổi reviewer phụ trách" title="Đổi reviewer phụ trách" onChange={(e) => onChange(ids.map((x) => (x === id ? Number(e.target.value) : x)))} className={`${PICK} w-full my-1`}>
                  {pool.filter((p) => p.userId === id || !ids.includes(p.userId)).map((p) => <option key={p.userId} value={p.userId}>{p.fullName}</option>)}
                </select>
              ) : nameOf(id)}
            >
              {editable && ids.length > 1 && (
                <button type="button" onClick={() => onChange(ids.filter((x) => x !== id))} aria-label={`Bỏ ${nameOf(id)}`} title="Bỏ người này, chia đều lại" className="w-6 h-6 -mr-1 rounded inline-flex items-center justify-center hover:text-[#B42318] cursor-pointer"><X className="w-3.5 h-3.5" /></button>
              )}
            </PersonRow>
          );
        })}
      </ul>
      <div className="min-h-8 flex items-center justify-between gap-3 text-[#6E7078] dark:text-gray-400">
        {canEdit && ids.length > 0 && free.length > 0 && ids.length < waiting.length ? (
          <AddReviewer free={free} onAdd={(id) => onChange([...ids, id])} />
        ) : <span />}
        <button type="button" aria-expanded={open} onClick={onToggle} className={LINK}>
          {open ? "Thu gọn" : `Xem ${fmt(reports.length)} câu`} <ChevronDown className={`w-3.5 h-3.5 transition-transform ${open ? "rotate-180" : ""}`} />
        </button>
      </div>
      {canEdit && draft.dirty && <div className="pt-2 flex justify-end"><ConfirmAssign draft={draft} count={waiting.length} pool={pool} /></div>}
    </ReviewCard>
  );
}

// Chỉ hiện lý do và kết quả, không hiện nội dung câu. Câu chờ duyệt lên trước
function ReportList({ reports, pool }) {
  const rows = [...reports].sort((a, b) => Boolean(a.outcome) - Boolean(b.outcome));
  const many = new Set(reports.map((r) => r.reviewerId)).size > 1;
  return (
    <ul className={`${PANEL} divide-y divide-[#EFEDE6] dark:divide-gray-800 max-h-64 overflow-y-auto`}>
      {rows.map((r) => (
        <li key={r.id} className={`px-4 py-2 grid ${many ? "grid-cols-[minmax(0,1fr)_minmax(0,1fr)_minmax(0,1fr)_100px]" : "grid-cols-[minmax(0,1fr)_minmax(0,1fr)_100px]"} items-center gap-3 type-meta`}>
          <span className="text-[#16171C] dark:text-gray-100">{r.reason}</span>
          <span className="truncate text-[#6E7078] dark:text-gray-400">{r.speakerName} báo</span>
          {many && <span className="truncate text-[#6E7078] dark:text-gray-400">{r.reviewerId ? `${pool.find((p) => p.userId === r.reviewerId)?.fullName} duyệt` : "Chưa giao"}</span>}
          <span className={`text-right font-label ${OUTCOME[r.outcome]?.cls || "text-[#8B5E0F] dark:text-[#F4C46A]"}`}>{OUTCOME[r.outcome]?.label || "Chờ duyệt"}</span>
        </li>
      ))}
    </ul>
  );
}

function ReviewPanel({ task, reviewersPool, onReportReviewers }) {
  const [open, setOpen] = useState(false);
  const { total, reviewed, passed, failed, waiting } = reviewCounts(task);
  const reports = reportsOf(task);
  return (
    <div className="space-y-3">
      <div className={`grid gap-3 ${reports.length ? "lg:grid-cols-2" : ""}`}>
        <ReviewCard
          title="Bản ghi" value={reviewed} total={total} unit="đã duyệt" wide={!reports.length}
          parts={[
            { label: "Đạt", value: passed, color: BAR.pass },
            { label: "Ghi lại", value: failed, color: BAR.fail },
            { label: "Chờ", value: waiting, color: BAR.wait },
          ]}
        >
          <ReviewerList people={reviewerRows(task, total, reviewed)} total={total} />
        </ReviewCard>
        {reports.length > 0 && <ReportCard task={task} pool={reviewersPool} open={open} onToggle={() => setOpen(!open)} onSave={onReportReviewers} />}
      </div>
      {open && reports.length > 0 && <ReportList reports={reports} pool={reviewersPool} />}
    </div>
  );
}

/* ---------- 3. Ghi bù và 4. Dự phòng ---------- */
// Hạn ghi lại phải nằm trong khoảng ghi lại của giai đoạn:
// Ghi bù: từ ngày bắt đầu đến hết phần "ghi lại" (phần sau dành cho reviewer duyệt lại); Dự phòng: đến ngày chốt.
// Nếu đã quá phần ghi lại thì cho chọn tới hết giai đoạn.
function deadlineOptions(task) {
  const tomorrow = addDays(todayISO(), 1);
  const { redoEnd, redoReviewEnd, reserveEnd } = task.schedule;
  const range = stageRange(task.schedule, task.stage);
  const last = task.stage === 4 ? reserveEnd : redoEnd >= tomorrow ? redoEnd : redoReviewEnd;
  const first = range.from > tomorrow ? range.from : tomorrow;
  const days = diffDays(last, first);
  return days >= 0 ? Array.from({ length: days + 1 }, (_, i) => addDays(first, i)) : [last];
}

const IssueChips = ({ items }) => (
  <span className="flex flex-wrap gap-1">
    {countIssues(items).map(({ kind, count }) => (
      <span key={kind} title={ISSUE[kind].hint} className={`${CHIP} ${ISSUE[kind].cls}`}>{count} {ISSUE[kind].label}</span>
    ))}
  </span>
);

// Danh sách câu cụ thể: luôn hiện nguyên nhãn [vi]/[en]
const SentenceList = ({ items }) => (
  <ul className="max-h-56 overflow-y-auto rounded-lg bg-[#F7F5EF] dark:bg-[#25272E] px-3 py-1 divide-y divide-[#E5E2D8] dark:divide-gray-700">
    {items.map((i) => (
      <li key={i.id} className="py-2 grid grid-cols-[minmax(0,1fr)_170px_104px] items-center gap-3 type-meta">
        <span className={`text-[#16171C] dark:text-gray-100 ${i.kind === "removed" ? "line-through decoration-[#9A9CA3]" : ""}`}>{i.text}</span>
        <span className="text-[#6E7078] dark:text-gray-400">{i.reason || ""}</span>
        <span className="text-right"><span className={`${CHIP} ${ISSUE[i.kind].cls}`}>{ISSUE[i.kind].label}</span></span>
      </li>
    ))}
  </ul>
);

const GRID = "grid grid-cols-[20px_minmax(140px,0.9fr)_minmax(110px,0.7fr)_minmax(300px,1.6fr)_112px_28px] items-start gap-3";
// Chia đều n câu cho các người nhận, người đứng trước nhận phần dư
const evenSplit = (ids, total) => ids.map((toId, i) => ({ toId, count: Math.floor(total / ids.length) + (i < total % ids.length ? 1 : 0) }));

// Giao một nhóm câu cho một hoặc nhiều người: mỗi người một dòng (chọn người + số câu), thêm/bớt thì chia đều lại
function SplitEditor({ row, others, disabled, onChange }) {
  const total = row.items.length;
  const used = new Set(row.splits.map((p) => p.toId));
  const free = others.filter((p) => !used.has(p.userId));
  const sum = row.splits.reduce((n, p) => n + (p.count || 0), 0);
  const ids = row.splits.map((p) => p.toId);
  const setAt = (i, patch) => onChange(row.splits.map((p, j) => (j === i ? { ...p, ...patch } : p)));
  return (
    <div className="min-w-0 space-y-1.5">
      {row.splits.map((p, i) => (
        <div key={p.toId} className="grid grid-cols-[minmax(0,1fr)_72px_24px] items-center gap-1.5">
          <select value={p.toId} disabled={disabled} onChange={(e) => setAt(i, { toId: Number(e.target.value) })} aria-label={`Người ghi thứ ${i + 1}`} className={SELECT}>
            {others.filter((o) => o.userId === p.toId || !used.has(o.userId)).map((o) => (
              <option key={o.userId} value={o.userId}>{o.fullName} · đạt {o.passRate}%</option>
            ))}
          </select>
          <input
            inputMode="numeric"
            disabled={disabled}
            value={p.count || ""}
            onChange={(e) => setAt(i, { count: Math.min(total, Number(e.target.value.replace(/\D/g, "")) || 0) })}
            aria-label={`Số câu giao cho người thứ ${i + 1}`}
            className={`${SELECT} text-right tabular-nums cursor-text`}
          />
          {row.splits.length > 1 ? (
            <button type="button" disabled={disabled} onClick={() => onChange(evenSplit(ids.filter((_, j) => j !== i), total))} aria-label="Bỏ người này" title="Bỏ người này, chia đều lại" className="w-6 h-6 rounded inline-flex items-center justify-center text-[#6E7078] hover:text-[#B42318] cursor-pointer">
              <X className="w-3.5 h-3.5" />
            </button>
          ) : <span />}
        </div>
      ))}
      <div className="flex items-center gap-3 type-caption">
        {free.length > 0 && total > row.splits.length && (
          <button type="button" disabled={disabled} onClick={() => onChange(evenSplit([...ids, free[0].userId], total))} className="inline-flex items-center gap-1 font-label text-[#15803D] dark:text-[#86EFAC] hover:underline cursor-pointer disabled:opacity-50">
            <Plus className="w-3.5 h-3.5" /> Thêm người
          </button>
        )}
        {(row.splits.length > 1 || sum !== total) && (
          <span className={`ml-auto tabular-nums ${sum === total ? "text-[#6E7078] dark:text-gray-400" : "text-[#B42318] font-label"}`}>
            {sum === total ? `Chia ${row.splits.length} người, đủ ${fmt(total)} câu` : `Đã chia ${fmt(sum)} / ${fmt(total)} câu`}
          </span>
        )}
      </div>
    </div>
  );
}

function RedoPanel({ task, stage, pool, onAssign, onUndo }) {
  const live = task.stage === stage && !task.closed;
  const [edits, setEdits] = useState({}); // fromId -> { off, splits, deadline }: chỉ giữ chỗ manager đã đổi
  const [openId, setOpenId] = useState(null);
  const nameOf = (id) => task.speakers.find((s) => s.userId === id)?.fullName || pool.find((p) => p.userId === id)?.fullName || "—";
  const edit = (id, patch) => setEdits((e) => ({ ...e, [id]: { ...e[id], ...patch } }));

  const dates = deadlineOptions(task);
  // Mặc định: hết phần ghi lại; Dự phòng chừa 2 ngày cuối để duyệt
  const defaultDate = stage === 4 ? dates[Math.max(0, dates.length - 3)] : dates[dates.length - 1];
  const rows = (live ? task.pending : []).map((g, i) => ({
    ...g,
    owner: task.speakers.find((s) => s.userId === g.fromId),
    suggested: defaultAssignee(g, i, task, pool),
    on: !edits[g.fromId]?.off,
    splits: edits[g.fromId]?.splits ?? [{ toId: defaultAssignee(g, i, task, pool), count: g.items.length }],
    deadline: dates.includes(edits[g.fromId]?.deadline) ? edits[g.fromId].deadline : defaultDate,
  }));
  const splitSum = (r) => r.splits.reduce((n, p) => n + (p.count || 0), 0);
  const picked = rows.filter((r) => r.on);
  const badSplit = picked.some((r) => splitSum(r) !== r.items.length || r.splits.some((p) => !p.count));
  const total = picked.reduce((n, r) => n + r.items.length, 0);
  const swaps = picked.reduce((n, r) => n + r.items.filter((i) => i.kind === "removed").length, 0);
  const lackReserve = swaps > task.reserve;
  const redos = task.redos.filter((r) => r.stage === stage);

  return (
    <div className="space-y-3">
      {rows.length > 0 && (
        <div className={PANEL}>
          <Head title={stage === 3 ? "Câu cần ghi lại" : "Câu vẫn còn thiếu"}>
            <span className="type-meta text-[#6E7078] dark:text-gray-400">
              {stage === 3 ? "Mặc định giao lại cho chính người đã ghi. Muốn chuyển ai thì đổi ở cột Giao cho." : "Gợi ý sẵn người ghi đạt cao nhất đang rảnh."}
            </span>
          </Head>
          <div className={`${GRID} px-4 py-1.5 border-y border-[#EFEDE6] dark:border-gray-800 bg-[#F7F5EF]/60 dark:bg-[#25272E]/60 type-caption text-[#6E7078] dark:text-gray-400`}>
            <input
              type="checkbox"
              aria-label="Chọn tất cả"
              checked={picked.length === rows.length}
              onChange={(e) => rows.forEach((r) => edit(r.fromId, { off: !e.target.checked }))}
              className="w-4 h-4 accent-[#15803D] cursor-pointer"
            />
            <span>Speaker</span><span>Cần làm lại</span><span title="Người sẽ ghi lại các câu này">Giao cho ai ghi</span><span title="Ngày cuối phải ghi lại xong, sau đó reviewer duyệt lại">Hạn ghi xong</span><span />
          </div>
          <ul className="divide-y divide-[#EFEDE6] dark:divide-gray-800">
            {rows.map((r) => {
              const open = openId === r.fromId;
              const others = rankSpeakers(pool, task, r.fromId);
              return (
                <li key={r.fromId} className={`px-4 py-2 ${r.on ? "" : "opacity-55"}`}>
                  <div className={GRID}>
                    <input type="checkbox" aria-label={`Chọn câu của ${r.owner.fullName}`} checked={r.on} onChange={(e) => edit(r.fromId, { off: !e.target.checked })} className="w-4 h-4 accent-[#15803D] cursor-pointer" />
                    <span className="min-w-0">
                      <span className="block truncate type-ui text-[#16171C] dark:text-gray-100">{r.owner.fullName}</span>
                      <span className="block truncate type-caption text-[#6E7078] dark:text-gray-400">
                        đạt {fmt(passedOf(r.owner))} / {fmt(r.owner.quota)}
                      </span>
                    </span>
                    <IssueChips items={r.items} />
                    <SplitEditor row={r} others={others} disabled={!r.on} onChange={(splits) => edit(r.fromId, { splits })} />
                    <select value={r.deadline} onChange={(e) => edit(r.fromId, { deadline: e.target.value })} disabled={!r.on} aria-label={`Hạn ghi lại của ${r.owner.fullName}`} className={`${SELECT} tabular-nums`}>
                      {dates.map((d) => <option key={d} value={d}>{weekday(d)}, {dm(d)}</option>)}
                    </select>
                    <button type="button" onClick={() => setOpenId(open ? null : r.fromId)} aria-expanded={open} aria-label={`Xem ${r.items.length} câu của ${r.owner.fullName}`} title="Xem từng câu" className="w-7 h-7 rounded-lg inline-flex items-center justify-center text-[#6E7078] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer">
                      <ChevronDown className={`w-4 h-4 transition-transform ${open ? "rotate-180" : ""}`} />
                    </button>
                  </div>
                  {open && <div className="mt-2 ml-8"><SentenceList items={r.items} /></div>}
                </li>
              );
            })}
          </ul>
          <div className="sticky bottom-0 rounded-b-xl bg-white dark:bg-[#1C1D22] px-4 py-3 border-t border-[#EFEDE6] dark:border-gray-800 flex flex-wrap items-center gap-3">
            <p className={`mr-auto type-meta inline-flex items-center gap-1.5 ${lackReserve ? "text-[#B42318]" : "text-[#6E7078] dark:text-gray-400"}`}>
              {swaps > 0 && <PackagePlus className="w-4 h-4" />}
              {swaps === 0
                ? `Ghi xong, ${task.reviewers.length} reviewer duyệt đến ${dm(stageRange(task.schedule, stage).to)}.`
                : lackReserve
                  ? `Cần ${swaps} câu thay mới nhưng kho dự trữ chỉ còn ${fmt(task.reserve)}.`
                  : `Tự lấy ${swaps} câu thay mới từ kho dự trữ (còn ${fmt(task.reserve)}).`}
            </p>
            <button type="button" disabled={!total || lackReserve || badSplit} onClick={() => onAssign(picked.map(({ fromId, splits, deadline }) => ({ fromId, deadline, splits })), total, swaps)} className={PRIMARY_BTN}>
              <Send className="w-4 h-4" /> {total ? `Giao lại ${fmt(total)} câu` : "Chọn speaker để giao"}
            </button>
          </div>
        </div>
      )}

      {redos.length > 0 && (
        <div className={PANEL}>
          <Head title="Đã giao lại">
            <Count value={redos.reduce((n, r) => n + r.done, 0)} label={`/ ${fmt(redos.reduce((n, r) => n + r.items.length, 0))} câu đạt`} color="#1E7A4F" />
          </Head>
          <ul className="border-t border-[#EFEDE6] dark:border-gray-800 divide-y divide-[#EFEDE6] dark:divide-gray-800">
            {redos.map((r) => (
              <li key={r.id} className="px-4 py-2 grid grid-cols-[minmax(170px,1.4fr)_minmax(80px,1fr)_70px_90px_92px] items-center gap-3 type-meta">
                <span className="min-w-0 flex items-center gap-1.5 text-[#16171C] dark:text-gray-100">
                  <span className="truncate">{nameOf(r.fromId)}</span>
                  {r.toId !== r.fromId && <><ArrowRight className="w-3.5 h-3.5 shrink-0 text-[#6E7078]" aria-label="chuyển cho" /><span className="truncate font-label">{nameOf(r.toId)}</span></>}
                </span>
                <ProgressBar done={r.done} target={r.items.length} color={DONE} />
                <span className="tabular-nums text-right text-[#4A4C53] dark:text-gray-300">{r.done} / {r.items.length}</span>
                <span className="text-[#6E7078] dark:text-gray-400 tabular-nums whitespace-nowrap">hạn {dm(r.deadline)}</span>
                <span className="text-right">
                  {live && r.done === 0 && (
                    <button type="button" onClick={() => onUndo(r.id)} className="type-meta text-[#6E7078] dark:text-gray-400 hover:text-[#15803D] inline-flex items-center gap-1 cursor-pointer"><Undo2 className="w-3.5 h-3.5" /> Rút lại</button>
                  )}
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}

      {!rows.length && !redos.length && (
        <div className={PANEL}><Note>{stage === 3 ? "Không có câu nào phải ghi lại." : "Không cần dùng tuần dự phòng."}</Note></div>
      )}

      {stage === 4 && (rows.length > 0 || redos.length > 0) && (
        <ReviewBlock
          task={task} title="Kết quả duyệt" from={stageRange(task.schedule, 4).from} to={task.schedule.reserveEnd}
          total={(live ? task.pending : []).reduce((n, g) => n + g.items.length, 0) + redos.reduce((n, r) => n + r.items.length, 0)}
          done={redos.reduce((n, r) => n + r.done, 0)}
          reviewed={redos.reduce((n, r) => n + (r.reviewed ?? 0), 0)}
          passed={redos.reduce((n, r) => n + (r.passed ?? 0), 0)}
          waitLabel="Chờ ghi"
        />
      )}
    </div>
  );
}

/* ---------- 3. Ghi bù: tự giao lại cho người đã ghi ---------- */
const RSTATE = {
  late: { label: "Quá hạn", cls: "bg-[#FDECEC] text-[#B42318] dark:bg-[#3A1A1A] dark:text-[#F59B9B]" },
  recording: { label: "Đang ghi lại", cls: "!px-0 !font-normal text-[#6E7078] dark:text-gray-400" },
  waiting: { label: "Chờ duyệt lại", cls: ISSUE.text.cls },
  done: { label: "Xong", cls: PACE.done.cls },
};

function rowState(r) {
  const left = r.items.length - r.done;
  if (left > 0) {
    return todayISO() > r.deadline ? "late" : "recording";
  }
  return r.reviewed < r.done ? "waiting" : "done";
}

// Mốc thời gian của một phần trong Ghi bù, đặt ngay cạnh tiêu đề: ngày + còn bao lâu
export function PhaseTag({ from, to }) {
  const today = todayISO();
  const left = today >= from && today <= to ? timeLeft(to) : null;
  return (
    <span className="ml-2 type-meta font-normal tabular-nums text-[#6E7078] dark:text-gray-400 whitespace-nowrap">
      {weekday(from)} {dm(from)} – {weekday(to)} {dm(to)}
      <span className={left ? `font-label ${TONE[left.tone]}` : ""}> · {left ? left.text : today > to ? "đã xong" : `bắt đầu ${dm(from)}`}</span>
    </span>
  );
}

const RGRID = "grid grid-cols-[170px_minmax(170px,1.3fr)_minmax(80px,1fr)_64px_112px_28px] items-center gap-3";
// Trạng thái từng câu trong Ghi bù (theo thứ tự: câu đầu đã ghi lại trước)
const ITEM_STATE = [
  { label: "Đạt", cls: PACE.done.cls },
  { label: "Vẫn chưa đạt", cls: RSTATE.late.cls },
  { label: "Chờ duyệt lại", cls: ISSUE.text.cls },
  { label: "Chờ ghi lại", cls: "bg-[#F0EEE6] text-[#6E7078] dark:bg-gray-800 dark:text-gray-400" },
];
const itemState = (r, i) => (i < r.passed ? 0 : i < r.reviewed ? 1 : i < r.done ? 2 : 3);

// Ghi bù trình bày giống 2 giai đoạn trước: phần speaker như Ghi âm, phần reviewer như Kiểm duyệt
function RetakePanel({ task, pool }) {
  const [openId, setOpenId] = useState(null);
  const redos = task.redos.filter((r) => r.stage === 3);
  const nameOf = (id) => task.speakers.find((s) => s.userId === id)?.fullName || pool.find((p) => p.userId === id)?.fullName || "—";
  if (!redos.length) return <div className={PANEL}><Note>Không có câu nào phải ghi lại.</Note></div>;

  const { reviewEnd, redoEnd, redoReviewEnd } = task.schedule;
  const sum = (k) => redos.reduce((n, r) => n + (k === "items" ? r.items.length : r[k]), 0);
  const total = sum("items");
  const done = sum("done");
  const reviewed = sum("reviewed");
  const passed = sum("passed");
  const swaps = redos.reduce((n, r) => n + r.items.filter((i) => i.kind === "removed").length, 0);
  const STATE_ORDER = ["late", "recording", "waiting", "done"];
  const rows = redos
    .map((r) => ({ r, state: rowState(r) }))
    .sort((a, b) => STATE_ORDER.indexOf(a.state) - STATE_ORDER.indexOf(b.state));

  return (
    <div className="space-y-3">
      <div className={PANEL}>
        <Head title={<>Speaker ghi lại<PhaseTag from={addDays(reviewEnd, 1)} to={redoEnd} /></>}>
          <Count value={done} label={`/ ${fmt(total)} câu đã ghi lại`} />
          <Count value={rows.filter((x) => x.r.done >= x.r.items.length).length} label={`/ ${rows.length} người xong`} color="#1E7A4F" />
        </Head>
        <div className={`${RGRID} px-4 py-1.5 border-y border-[#EFEDE6] dark:border-gray-800 bg-[#F7F5EF]/60 dark:bg-[#25272E]/60 type-caption text-[#6E7078] dark:text-gray-400`}>
          <span>Speaker</span><span>Cần ghi lại</span><span>Tiến độ</span><span className="text-right">Đã ghi</span><span>Trạng thái</span><span />
        </div>
        <ul className="divide-y divide-[#EFEDE6] dark:divide-gray-800">
          {rows.map(({ r, state }) => {
            const st = RSTATE[state];
            const open = openId === r.id;
            return (
              <li key={r.id} className="px-4 py-2">
                <div className={RGRID}>
                  <span className="min-w-0">
                    <span className="block truncate type-ui text-[#16171C] dark:text-gray-100">{nameOf(r.toId)}</span>
                  </span>
                  <IssueChips items={r.items} />
                  <ProgressBar done={r.done} target={r.items.length} color={DONE} />
                  <span className="type-meta tabular-nums text-right text-[#4A4C53] dark:text-gray-300">{r.done} / {r.items.length}</span>
                  <span><span className={`${CHIP} ${st.cls}`}>{st.label}</span></span>
                  <button type="button" onClick={() => setOpenId(open ? null : r.id)} aria-expanded={open} aria-label={`Xem lý do ${r.items.length} câu của ${nameOf(r.toId)}`} title="Xem lý do từng câu" className="w-7 h-7 rounded-lg inline-flex items-center justify-center text-[#6E7078] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer">
                    <ChevronDown className={`w-4 h-4 transition-transform ${open ? "rotate-180" : ""}`} />
                  </button>
                </div>
                {/* Chỉ hiện lý do và trạng thái từng câu, không hiện nội dung câu có nhãn */}
                {open && (
                  <ul className="mt-2 max-h-56 overflow-y-auto rounded-lg bg-[#F7F5EF] dark:bg-[#25272E] px-3 py-1 divide-y divide-[#E5E2D8] dark:divide-gray-700">
                    {r.items.map((it, i) => {
                      const s = ITEM_STATE[itemState(r, i)];
                      return (
                        <li key={it.id} className="py-1.5 grid grid-cols-[52px_minmax(0,1fr)_96px_104px] items-center gap-3 type-meta">
                          <span className="tabular-nums text-[#9A9CA3]">Câu {i + 1}</span>
                          <span className="text-[#4A4C53] dark:text-gray-300">{it.reason || "Hết hạn Ghi âm mà chưa ghi"}</span>
                          <span><span className={`${CHIP} ${ISSUE[it.kind].cls}`}>{ISSUE[it.kind].label}</span></span>
                          <span className="text-right"><span className={`${CHIP} ${s.cls}`}>{s.label}</span></span>
                        </li>
                      );
                    })}
                  </ul>
                )}
              </li>
            );
          })}
        </ul>
        <p className="px-4 py-3 border-t border-[#EFEDE6] dark:border-gray-800 type-meta text-[#6E7078] dark:text-gray-400 inline-flex items-center gap-1.5 w-full">
          {swaps > 0 && <PackagePlus className="w-4 h-4 shrink-0" />}
          {swaps > 0 && `Đã lấy ${swaps} câu thay mới từ kho dự trữ (còn ${fmt(task.reserve)}). `}
          Câu sai tự giao lại cho chính người đã ghi. Hết {dm(redoEnd)} ai chưa ghi xong thì phần còn lại sang Dự phòng.
        </p>
      </div>

      <ReviewBlock
        task={task} title="Kết quả duyệt lại" from={addDays(redoEnd, 1)} to={redoReviewEnd}
        total={total} done={done} reviewed={reviewed} passed={passed} waitLabel="Chờ speaker ghi lại"
      />
    </div>
  );
}

// Phần reviewer dùng chung cho Ghi bù và Dự phòng: kết quả duyệt + từng reviewer (mọi reviewer cùng duyệt mọi câu)
function ReviewBlock({ task, title, from, to, total, done, reviewed, passed, waitLabel }) {
  return (
    <ReviewCard
      wide title={<>{title}<PhaseTag from={from} to={to} /></>} value={reviewed} total={total} unit="đã duyệt"
      parts={[
        { label: "Đạt", value: passed, color: BAR.pass },
        { label: "Vẫn chưa đạt", value: reviewed - passed, color: BAR.fail },
        { label: "Chờ duyệt", value: done - reviewed, color: BAR.next },
        { label: waitLabel, value: total - done, color: BAR.wait },
      ]}
    >
      <ReviewerList people={reviewerRows(task, total, reviewed)} total={total} />
    </ReviewCard>
  );
}

/* ---------- Giai đoạn chưa tới ---------- */
function FuturePanel({ task, stage }) {
  const { from } = stageRange(task.schedule, stage);
  const { redoEnd, redoReviewEnd } = task.schedule;
  const names = task.reviewers.map((r) => r.fullName).join(", ");
  const text = {
    2: `Tự bắt đầu ngày ${dm(from)}. ${names || "Reviewer"} cùng duyệt toàn bộ bản ghi. Câu speaker báo lỗi chỉ cần reviewer được giao duyệt, chọn ở giai đoạn Ghi âm hoặc Kiểm duyệt.`,
    3: `Bắt đầu ngày ${dm(from)}. Câu ghi sai và câu chưa ghi tự giao lại cho chính người đã ghi: ghi lại đến ${dm(redoEnd)}, reviewer cũ duyệt lại đến ${dm(redoReviewEnd)}.`,
    4: `Có ${reserveDays(task.schedule)} ngày từ ${dm(from)} để chuyển câu còn thiếu cho người khác. Đủ câu sớm thì chốt luôn, không cần tới đây.`,
  }[stage];
  return <div className={PANEL}><Note>{text}</Note></div>;
}

export default function StagePanel({ task, stage, pool, reviewersPool, onReportReviewers, onAssign, onUndo }) {
  if (!task.speakers.length) return <div className={PANEL}><Note>Chưa chia cho ai. Bấm “Chia việc” để chọn speaker và reviewer, cả hai bên nhận lịch ngay từ đầu.</Note></div>;
  if (stage > task.stage) return <FuturePanel task={task} stage={stage} />;
  return (
    <Fragment key={stage}>
      {stage === 1 && (
        <div className="space-y-3">
          {task.stage === 1 && <ReportStrip task={task} pool={reviewersPool} onSave={onReportReviewers} />}
          <RecordPanel task={task} />
        </div>
      )}
      {stage === 2 && <ReviewPanel task={task} reviewersPool={reviewersPool} onReportReviewers={onReportReviewers} />}
      {stage === 3 && <RetakePanel task={task} pool={pool} />}
      {stage === 4 && <RedoPanel task={task} stage={stage} pool={pool} onAssign={onAssign} onUndo={onUndo} />}
    </Fragment>
  );
}
