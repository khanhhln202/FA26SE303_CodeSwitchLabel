// Câu đóng góp: 2 giai đoạn. 1 Đóng góp: speaker viết câu; 2 Kiểm duyệt: reviewer (1 hoặc nhiều người) chia nhau duyệt.
import { MessageSquarePlus, ShieldCheck } from "lucide-react";
import { PeopleSection, ProgressBar } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { DONE, REVIEW } from "../../AdminTemplate/AdminAssignTasks/taskShared";
import { CHIP, Head, Note, PhaseTag } from "./StagePanels";
import { Count } from "./StageTimeline";
import { contribPace, dm, fmt, rangeOf, reviewShare } from "./stageLogic";
import { PANEL } from "./styles";

const PACE = {
  slow: { label: "Viết chậm", cls: "bg-[#FEF6E7] text-[#8B5E0F] dark:bg-[#332710] dark:text-[#F4C46A]", order: 0 },
  ok: { label: "Đúng tiến độ", cls: "!px-0 !font-normal text-[#6E7078] dark:text-gray-400", order: 1 },
  done: { label: "Đã xong", cls: "bg-[#E3F4EA] text-[#1E7A4F] dark:bg-[#173326] dark:text-[#7FD3A6]", order: 2 },
};

function WritePanel({ task }) {
  const live = task.stage === 1 && !task.closed;
  const { from, to } = rangeOf(task, 1);
  const rows = task.assignees
    .map((p) => ({ ...p, pace: live ? contribPace(p, task.schedule) : p.done >= p.targetQty ? "done" : "short" }))
    .sort((a, b) => (PACE[a.pace]?.order ?? -1) - (PACE[b.pace]?.order ?? -1));
  return (
    <div className={PANEL}>
      <Head title={<>Speaker viết câu<PhaseTag from={from} to={to} /></>}>
        <Count value={task.progress.submitted} label={`/ ${fmt(task.progress.targetQty)} câu đã viết`} />
        <Count value={rows.filter((p) => p.done >= p.targetQty).length} label={`/ ${rows.length} người xong`} color="#1E7A4F" />
      </Head>
      <ul className="border-t border-[#EFEDE6] dark:border-gray-800 divide-y divide-[#EFEDE6] dark:divide-gray-800">
        {rows.map((p) => {
          const pace = PACE[p.pace] || { label: `Thiếu ${fmt(p.targetQty - p.done)} câu`, cls: PACE.slow.cls };
          return (
            <li key={p.userId} className="px-4 py-2 grid grid-cols-[170px_minmax(80px,1fr)_84px_120px] items-center gap-3 type-meta">
              <span className="truncate text-[#16171C] dark:text-gray-100" title={p.fullName}>{p.fullName}</span>
              <ProgressBar done={p.done} target={p.targetQty} color={DONE} />
              <span className="tabular-nums text-right text-[#4A4C53] dark:text-gray-300">{fmt(p.done)} / {fmt(p.targetQty)}</span>
              <span><span className={`${CHIP} ${pace.cls}`}>{pace.label}</span></span>
            </li>
          );
        })}
      </ul>
      {live && <Note>Hết {dm(to)} speaker không viết thêm được, toàn bộ câu chuyển sang Kiểm duyệt.</Note>}
    </div>
  );
}

function ReviewPanel({ task }) {
  const { from, to } = rangeOf(task, 2);
  const { submitted, reviewed, done } = task.progress;
  const people = task.reviewers.map((r) => ({ ...r, targetQty: reviewShare(r, task), done: Math.min(r.done || 0, reviewShare(r, task)) }));
  return (
    <div className="grid gap-3 lg:grid-cols-2">
      <div className={PANEL}>
        <Head title={<>Kết quả duyệt<PhaseTag from={from} to={to} /></>}>
          <Count value={reviewed} label={`/ ${fmt(submitted)} câu`} />
        </Head>
        <dl className="border-t border-[#EFEDE6] dark:border-gray-800 px-4 py-3 grid grid-cols-2 gap-x-6 gap-y-2 type-meta">
          {[
            ["Đạt", done, "#1E7A4F"],
            ["Không đạt", reviewed - done, "#B42318"],
            ["Chờ duyệt", submitted - reviewed, undefined],
          ].map(([label, value, color]) => (
            <div key={label} className="flex items-baseline justify-between gap-3">
              <dt className="text-[#6E7078] dark:text-gray-400">{label}</dt>
              <dd className="font-label tabular-nums text-[#16171C] dark:text-gray-100" style={color ? { color } : undefined}>{fmt(value)}</dd>
            </div>
          ))}
        </dl>
        <Note>{people.length > 1 ? `${people.length} reviewer chia nhau duyệt theo số câu được giao.` : "1 reviewer duyệt toàn bộ câu."} Câu đạt được đưa vào kho.</Note>
      </div>
      <PeopleSection title="Reviewer duyệt" icon={ShieldCheck} iconColor={REVIEW} color={REVIEW} people={people} empty="Chưa có reviewer. Bấm “Chia lại” để chọn người duyệt." />
    </div>
  );
}

export default function ContributionPanel({ task, stage }) {
  if (!task.assignees.length) {
    return <div className={PANEL}><Note>Chưa chia cho ai. Bấm “Chia việc” để chọn speaker viết câu và reviewer duyệt.</Note></div>;
  }
  if (stage > task.stage) {
    const { from, to } = rangeOf(task, stage);
    return (
      <div className={PANEL}>
        <Note>
          <MessageSquarePlus className="inline w-4 h-4 mr-1.5 -mt-0.5 text-[#6E7078]" />
          Bắt đầu ngày {dm(from)}. {task.reviewers.length > 1 ? `${task.reviewers.length} reviewer chia nhau duyệt` : `${task.reviewers[0]?.fullName || "Reviewer"} duyệt`} câu đã viết đến {dm(to)}.
        </Note>
      </div>
    );
  }
  return stage === 1 ? <WritePanel task={task} /> : <ReviewPanel task={task} />;
}
