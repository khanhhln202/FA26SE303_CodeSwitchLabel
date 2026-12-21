// Luật giai đoạn của nhiệm vụ ghi âm (4 giai đoạn) và câu đóng góp (2 giai đoạn) (bản mẫu, chạy trên dữ liệu minh hoạ). Không đụng giao diện, không gọi API.
//
// 1 Ghi âm     speaker ghi phần của mình; hết hạn thì khoá, câu chưa ghi dồn sang giai đoạn 3
// 2 Kiểm duyệt reviewer chấm bản ghi và sửa câu speaker báo lỗi
// 3 Ghi bù     manager giao lại câu sai cho đúng người đã ghi, gia hạn câu chưa ghi, rồi reviewer duyệt lại
// 4 Dự phòng   câu vẫn thiếu (speaker bận, ghi mãi không đạt) chuyển cho người khác

export const STAGES = [
  { key: 1, name: "Ghi âm", who: "Speaker" },
  { key: 2, name: "Kiểm duyệt", who: "Reviewer" },
  { key: 3, name: "Ghi bù", who: "Ghi lại, duyệt lại" },
  { key: 4, name: "Dự phòng", who: "Chuyển người khác" },
];
export const FINISHED = 5;
export const stageName = (n) => STAGES[n - 1]?.name || "Hoàn thành";

// Câu đóng góp chỉ có 2 giai đoạn: speaker viết câu, rồi reviewer (1 hoặc nhiều người, chia nhau số câu) duyệt
export const CONTRIB_STAGES = [
  { key: 1, name: "Đóng góp", who: "Speaker viết câu" },
  { key: 2, name: "Kiểm duyệt", who: "Reviewer" },
];
export const CONTRIB_DAYS = { write: 7, review: 4 };
export const isContribution = (t) => t.taskType === "Contribution";
export const hasStages = (t) => t.taskType === "Recording" || isContribution(t);
export const stagesOf = (t) => (isContribution(t) ? CONTRIB_STAGES : STAGES);
export const lastStage = (t) => stagesOf(t).length;
export const stageNameOf = (t, n = t.stage) => stagesOf(t)[n - 1]?.name || "Hoàn thành";

// Số ngày mặc định; giai đoạn 3 gồm phần ghi lại và phần duyệt lại
export const DEFAULT_DAYS = { record: 7, review: 7, redo: 4, redoReview: 3, reserve: 7 };

// Loại câu cần làm lại. resend = manager chỉ cần giao lại, gain = cách câu quay về
export const ISSUE = {
  audio: { label: "ghi sai", hint: "Reviewer không duyệt bản ghi", cls: "bg-[#FDECEC] text-[#B42318] dark:bg-[#3A1A1A] dark:text-[#F59B9B]" },
  missed: { label: "quá hạn", hint: "Hết hạn Ghi âm mà chưa ghi", cls: "bg-[#FEF6E7] text-[#8B5E0F] dark:bg-[#332710] dark:text-[#F4C46A]" },
  text: { label: "đã sửa chữ", hint: "Speaker báo lỗi, reviewer đã sửa lại câu", cls: "bg-[#0052CC]/[0.08] text-[#0B4FB3] dark:text-[#9DBDF2]" },
  removed: { label: "thay câu mới", hint: "Câu hỏng bị xoá, lấy câu khác từ kho dự trữ", cls: "bg-[#EEEDFE] text-[#3C3489] dark:bg-[#26233F] dark:text-[#B7B2F2]" },
};
export const ISSUE_ORDER = ["audio", "missed", "text", "removed"];

/* ---------- Ngày ---------- */
const pad = (n) => String(n).padStart(2, "0");
const toISO = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const fromISO = (iso) => {
  const [y, m, d] = iso.slice(0, 10).split("-").map(Number);
  return new Date(y, m - 1, d);
};
export const todayISO = () => toISO(new Date());
export const addDays = (iso, n) => {
  const d = fromISO(iso);
  d.setDate(d.getDate() + n);
  return toISO(d);
};
export const diffDays = (a, b) => Math.round((fromISO(a) - fromISO(b)) / 86400000);
export const dm = (iso) => (iso ? `${iso.slice(8, 10)}/${iso.slice(5, 7)}` : "");
export const dmy = (iso) => (iso ? `${dm(iso)}/${iso.slice(0, 4)}` : "");
const WEEKDAY = ["CN", "T2", "T3", "T4", "T5", "T6", "T7"];
export const weekday = (iso) => WEEKDAY[fromISO(iso).getDay()];
export const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");

// Số ngày từng phần -> ngày cuối của từng phần (tính cả ngày đầu và ngày cuối)
export function buildSchedule(start, days = DEFAULT_DAYS) {
  const recordEnd = addDays(start, days.record - 1);
  const reviewEnd = addDays(recordEnd, days.review);
  const redoEnd = addDays(reviewEnd, days.redo);
  const redoReviewEnd = addDays(redoEnd, days.redoReview);
  return { start, recordEnd, reviewEnd, redoEnd, redoReviewEnd, reserveEnd: addDays(redoReviewEnd, days.reserve) };
}

export function stageRange(schedule, stage) {
  const { start, recordEnd, reviewEnd, redoReviewEnd, reserveEnd } = schedule;
  if (stage === 1) return { from: start, to: recordEnd };
  if (stage === 2) return { from: addDays(recordEnd, 1), to: reviewEnd };
  if (stage === 3) return { from: addDays(reviewEnd, 1), to: redoReviewEnd };
  return { from: addDays(redoReviewEnd, 1), to: reserveEnd };
}

export function buildContribSchedule(start, days = CONTRIB_DAYS) {
  const writeEnd = addDays(start, days.write - 1);
  return { start, writeEnd, reviewEnd: addDays(writeEnd, days.review) };
}
// Khoảng ngày của một giai đoạn, cho cả ghi âm lẫn câu đóng góp
export function rangeOf(t, key) {
  if (!isContribution(t)) return stageRange(t.schedule, key);
  const { start, writeEnd, reviewEnd } = t.schedule;
  return key === 1 ? { from: start, to: writeEnd } : { from: addDays(writeEnd, 1), to: reviewEnd };
}
// Gia hạn câu đóng góp: kéo dài giai đoạn đang chạy, giai đoạn sau lùi theo
export function extendContrib(schedule, stage, days) {
  return stage === 1
    ? { ...schedule, writeEnd: addDays(schedule.writeEnd, days), reviewEnd: addDays(schedule.reviewEnd, days) }
    : { ...schedule, reviewEnd: addDays(schedule.reviewEnd, days) };
}

export function timeLeft(to, today = todayISO()) {
  const left = diffDays(to, today);
  if (left < 0) return { text: `quá hạn ${-left} ngày`, tone: "late" };
  if (left === 0) return { text: "hạn hôm nay", tone: "soon" };
  return { text: `còn ${left} ngày`, tone: left <= 1 ? "soon" : "ok" };
}

/**
 * Thêm ngày cho giai đoạn đang chạy.
 * keepEnd = lấy ngày từ Dự phòng, ngày chốt giữ nguyên; ngược lại mọi mốc sau lùi theo.
 */
export function extendSchedule(schedule, stage, days, keepEnd) {
  const order = ["recordEnd", "reviewEnd", "redoEnd", "redoReviewEnd", "reserveEnd"];
  const from = { 1: 0, 2: 1, 3: 2, 4: 4 }[stage];
  const next = { ...schedule };
  order.forEach((key, i) => {
    if (i >= from && !(keepEnd && key === "reserveEnd")) next[key] = addDays(schedule[key], days);
  });
  return next;
}
// Dự phòng phải còn ít nhất 1 ngày sau khi bị lấy bớt
export const reserveDays = (schedule) => diffDays(schedule.reserveEnd, schedule.redoReviewEnd);

/* ---------- Câu của từng speaker ---------- */
const countKind = (issues, kind) => issues.filter((i) => i.kind === kind).length;
const isReported = (i) => i.kind === "text" || i.kind === "removed";

// Câu speaker đã xử lý xong ở giai đoạn 1: đã ghi hoặc đã báo lỗi (báo lỗi vẫn tính là làm xong phần mình)
export const handledOf = (s) => s.recorded + s.issues.filter(isReported).length;
export const missedOf = (s) => Math.max(0, s.quota - handledOf(s));
// Câu báo lỗi đã được kho tự thay câu khác và speaker ghi luôn trong giai đoạn Ghi âm, nên tính là xong
export const passedOf = (s) => s.recorded - countKind(s.issues, "audio") + s.issues.filter(isReported).length;

export const countIssues = (items) =>
  ISSUE_ORDER.map((kind) => ({ kind, count: countKind(items, kind) })).filter((x) => x.count > 0);

// Speaker ghi chậm: làm được dưới 70% phần lẽ ra phải xong tới hôm nay
export function paceOf(s, schedule, today = todayISO()) {
  if (missedOf(s) === 0) return "done";
  const total = diffDays(schedule.recordEnd, schedule.start) + 1;
  const passed = Math.min(total, Math.max(0, diffDays(today, schedule.start)));
  return handledOf(s) < s.quota * (passed / total) * 0.7 ? "slow" : "ok";
}

/* ---------- Số liệu của nhiệm vụ ---------- */
export const recordedOf = (t) => t.speakers.reduce((n, s) => n + s.recorded, 0);
export const pendingCount = (t) => t.pending.reduce((n, g) => n + g.items.length, 0);
// done = đã ghi lại, reviewed = reviewer đã duyệt lại, passed = duyệt lại đạt
const redoDone = (t) => t.redos.reduce((n, r) => n + r.passed, 0);
export const redoOpen = (t) => t.redos.reduce((n, r) => n + (r.items.length - r.done), 0);

export function reviewCounts(t) {
  const total = recordedOf(t);
  const fails = t.speakers.reduce((n, s) => n + countKind(s.issues, "audio"), 0);
  const ratio = t.stage > 2 ? 1 : t.stage === 2 ? t.reviewRatio : 0;
  const reviewed = Math.round(total * ratio);
  const failed = Math.round(fails * ratio);
  return { total, reviewed, passed: reviewed - failed, failed, waiting: total - reviewed };
}

/* ---------- Câu speaker báo lỗi ---------- */
// Số câu báo lỗi ít nên mặc định giao hết cho reviewer đầu tiên; manager đổi hoặc thêm người thì câu chưa duyệt chia đều lại
export const reportReviewerIds = (t) => t.reportReviewerIds ?? t.reviewers.slice(0, 1).map((r) => r.userId);
// reportReviewerIds = [] nghĩa là manager chưa giao cho ai.
// Mỗi câu đúng 1 reviewer duyệt. outcome = null khi chưa duyệt
export function reportsOf(t) {
  const ids = reportReviewerIds(t);
  const decided = t.reportDone || 0;
  return t.speakers
    .flatMap((s) => s.issues.filter(isReported).map((i) => ({ ...i, speakerName: s.fullName })))
    .map((i, k) => ({
      ...i,
      reviewerId: k < decided || (t.stage > 2 && !ids.length) ? t.reviewers[0]?.userId : ids[(k - decided) % ids.length],
      outcome: t.stage > 2 || k < decided ? i.outcome : null,
    }));
}
export const reportsWaiting = (t) => reportsOf(t).filter((r) => !r.outcome).length;

// Tiến độ ở hàng danh sách: mỗi giai đoạn đếm đúng việc của giai đoạn đó
export function progressOf(t) {
  if (isContribution(t)) {
    const { targetQty, submitted, reviewed, done } = t.progress;
    if (t.closed) return { value: done, total: targetQty, label: "câu đạt" };
    if (t.stage === 2) return { value: reviewed, total: submitted, label: "câu đã duyệt" };
    return { value: submitted, total: targetQty, label: "câu đã viết" };
  }
  if (t.taskType !== "Recording") return { value: t.progress.done, total: t.progress.targetQty, label: t.taskType === "Video" ? "video đã duyệt" : "câu đã duyệt" };
  if (!t.speakers.length) return { value: 0, total: t.target, label: "câu đã ghi" };
  if (t.stage === 1) return { value: t.speakers.reduce((n, s) => n + handledOf(s), 0), total: t.target, label: "câu đã ghi" };
  if (t.stage === 2) {
    const { reviewed, total } = reviewCounts(t);
    return { value: reviewed, total, label: "bản đã duyệt" };
  }
  return { value: passedTotal(t), total: t.target, label: "câu đạt" };
}
export const passedTotal = (t) => t.speakers.reduce((n, s) => n + passedOf(s), 0) + redoDone(t);

// Việc manager phải làm ngay ở nhiệm vụ này; null = cứ để chạy
export function actionOf(t) {
  if (t.closed) return null;
  if (isContribution(t)) {
    if (!t.assignees.length || !t.reviewers.length) return { label: "Chia việc", level: "must" };
    if (t.stage === 1) {
      const slow = t.assignees.filter((p) => contribPace(p, t.schedule) === "slow").length;
      return slow ? { label: `${slow} speaker viết chậm`, level: "watch" } : null;
    }
    return t.progress.reviewed >= t.progress.submitted ? { label: "Chốt được rồi", level: "must" } : null;
  }
  if (t.taskType !== "Recording") {
    const empty = t.taskType === "Video" ? t.videos.some((v) => !v.reviewerId) : !t.assignees.length;
    return empty ? { label: "Chia việc", level: "must" } : null;
  }
  if (!t.speakers.length || !t.reviewers.length) return { label: "Chia việc", level: "must" };
  if (t.stage <= 2 && !reportReviewerIds(t).length && reportsWaiting(t)) return { label: `Giao ${fmt(reportsWaiting(t))} câu báo lỗi`, level: "must" };
  if (t.stage === 1) {
    const slow = t.speakers.filter((s) => paceOf(s, t.schedule) === "slow").length;
    return slow ? { label: `${slow} speaker ghi chậm`, level: "watch" } : null;
  }
  if (t.stage === 2) {
    const waiting = reportsWaiting(t);
    return waiting && diffDays(t.schedule.reviewEnd, todayISO()) <= 1 ? { label: `${fmt(waiting)} câu báo lỗi chờ duyệt`, level: "watch" } : null;
  }
  if (t.stage === 3) {
    const open = (r) => r.items.length > r.done;
    const late = t.redos.filter((r) => r.stage === 3 && open(r)).length;
    if (late && todayISO() > t.schedule.redoEnd) return { label: `${late} speaker quá hạn ghi lại`, level: "watch" };
  }
  const left = pendingCount(t);
  if (left) return { label: t.stage === 3 ? `Giao lại ${fmt(left)} câu` : `${fmt(left)} câu cần người ghi`, level: "must" };
  if (redoOpen(t) === 0) return { label: t.stage === 4 || passedTotal(t) >= t.target ? "Chốt được rồi" : "Xem lại", level: "must" };
  return null;
}

/* ---------- Chọn người ghi ---------- */
// Người ghi đạt cao đứng trước
export function rankSpeakers(pool, t, exceptId) {
  return pool.filter((p) => p.userId !== exceptId).sort((a, b) => b.passRate - a.passRate);
}
// Giai đoạn 3 luôn trả đúng người đã ghi;
// giai đoạn 4 thì gợi ý người đạt cao, chia đều 3 người đầu
export function defaultAssignee(group, index, t, pool) {
  if (t.stage === 3) return group.fromId;
  const best = rankSpeakers(pool, t, group.fromId).slice(0, 3);
  return best.length ? best[index % best.length].userId : group.fromId;
}

let redoSeq = 0; // mã riêng cho từng phần giao, không trùng kể cả sau khi rút lại
const newRedo = (t, stage, g, extra) => ({
  id: `${stage}-${g.fromId}-${(redoSeq += 1)}`, stage, fromId: g.fromId, toId: g.fromId, items: g.items,
  // Mọi reviewer của nhiệm vụ cùng duyệt lại (giống lúc duyệt lần đầu: cùng một pool bản ghi)
  done: 0, reviewed: 0, passed: 0, ...extra,
});

/* ---------- Chuyển giai đoạn ---------- */
function collectPending(t, sentenceOf) {
  return t.speakers
    .map((s) => {
      const missed = Array.from({ length: missedOf(s) }, (_, i) => ({ id: `${s.userId}-m${i}`, kind: "missed", ...sentenceOf(s.userId * 7 + i) }));
      // Ghi bù chỉ gồm câu ghi sai và câu quá hạn chưa ghi; câu báo lỗi đã được kho thay ngay từ lúc báo
      const issues = s.issues.filter((i) => !isReported(i));
      return { fromId: s.userId, items: [...issues, ...missed] };
    })
    .filter((g) => g.items.length);
}

// Câu đã giao lại mà hết giai đoạn 3 vẫn chưa xong thì quay về danh sách chờ để chuyển người khác
function reclaim(t) {
  const groups = new Map(t.pending.map((g) => [g.fromId, [...g.items]]));
  let reserve = t.reserve; // câu thay mới chưa ghi thì trả về kho dự trữ, giao lần sau mới trừ lại
  t.redos.forEach((r) => {
    const rest = r.items.slice(r.done);
    reserve += countKind(rest, "removed");
    if (rest.length) groups.set(r.fromId, [...(groups.get(r.fromId) || []), ...rest]);
  });
  return {
    reserve,
    pending: [...groups].map(([fromId, items]) => ({ fromId, items })),
    // Hết giai đoạn thì bản mẫu coi như reviewer đã duyệt đạt các câu đã ghi lại
    redos: t.redos.filter((r) => r.done > 0).map((r) => ({ ...r, items: r.items.slice(0, r.done), reviewed: r.done, passed: r.done })),
  };
}

// Speaker viết câu chậm: viết được dưới 70% phần lẽ ra phải xong tới hôm nay
export function contribPace(p, schedule, today = todayISO()) {
  if (p.done >= p.targetQty) return "done";
  const total = diffDays(schedule.writeEnd, schedule.start) + 1;
  const passed = Math.min(total, Math.max(0, diffDays(today, schedule.start)));
  return p.done < p.targetQty * (passed / total) * 0.7 ? "slow" : "ok";
}

// Phần câu mỗi reviewer phải duyệt: chia theo tỉ lệ được giao trên số câu speaker đã viết
export const reviewShare = (r, t) => Math.round((t.progress.submitted * (r.targetQty || 0)) / (t.progress.targetQty || 1));

export function advance(t, sentenceOf) {
  const today = todayISO();
  if (isContribution(t)) {
    if (t.stage === 1) return { ...t, stage: 2 };
    // Bản mẫu: chốt thì coi như reviewer duyệt hết, khoảng 9/10 câu còn lại đạt
    const { submitted, reviewed, done } = t.progress;
    const progress = { ...t.progress, reviewed: submitted, done: done + Math.round((submitted - reviewed) * 0.9) };
    const reviewers = t.reviewers.map((r) => ({ ...r, done: reviewShare(r, t) }));
    return { ...t, progress, reviewers, stage: 3, closed: true, status: "Completed", completedAt: today };
  }
  if (t.stage === 1) return { ...t, stage: 2, reviewRatio: 0 };
  if (t.stage === 2) {
    // Ghi bù: câu ghi sai, chưa ghi tự giao lại cho chính người đã ghi, hạn là hết phần ghi lại
    const groups = collectPending(t, sentenceOf);
    const redos = groups.map((g, i) => newRedo({ ...t, redos: Array(i) }, 3, g, { deadline: t.schedule.redoEnd }));
    const swaps = groups.reduce((n, g) => n + countKind(g.items, "removed"), 0);
    return { ...t, stage: 3, reviewRatio: 1, pending: [], redos, reserve: t.reserve - swaps };
  }
  if (t.stage === 3) {
    const next = { ...t, ...reclaim(t), stage: 4 };
    // Đủ câu rồi thì khỏi cần tuần dự phòng
    return pendingCount(next) === 0 ? { ...next, stage: FINISHED, closed: true, completedAt: today } : next;
  }
  return { ...t, ...reclaim(t), stage: FINISHED, closed: true, completedAt: today };
}

// Nói trước cho manager biết bấm chuyển thì câu dang dở đi đâu
export function advanceNote(t) {
  const n = fmt;
  if (isContribution(t)) {
    const { targetQty, submitted, reviewed } = t.progress;
    if (t.stage === 1) {
      const short = targetQty - submitted;
      return `Speaker không viết thêm được nữa${short > 0 ? `, còn thiếu ${n(short)} câu so với chỉ tiêu` : ""}. ${t.reviewers.length} reviewer chia nhau duyệt ${n(submitted)} câu đến ${dm(t.schedule.reviewEnd)}.`;
    }
    const waiting = submitted - reviewed;
    return waiting ? `Còn ${n(waiting)} câu chưa duyệt, bản mẫu coi như đã duyệt hết. Chốt xong không sửa được nữa.` : "Đã duyệt hết. Chốt xong không sửa được nữa.";
  }
  if (t.stage === 1) {
    const left = t.speakers.reduce((sum, s) => sum + missedOf(s), 0);
    return left ? `${n(left)} câu chưa ghi sẽ khoá lại, tới Ghi bù thì tự giao lại cho chính người đó.` : "Mọi speaker đã ghi xong phần của mình.";
  }
  if (t.stage === 2) {
    const { waiting } = reviewCounts(t);
    const reports = reportsWaiting(t);
    const rest = [waiting && `${n(waiting)} bản ghi`, reports && `${n(reports)} câu báo lỗi`].filter(Boolean).join(" và ");
    const head = rest ? `Còn ${rest} chưa duyệt, bản mẫu coi như đã duyệt hết. ` : "";
    return `${head}Câu ghi sai và chưa ghi tự giao lại cho chính người đã ghi, ghi lại đến ${dm(t.schedule.redoEnd)}, reviewer cũ duyệt lại đến ${dm(t.schedule.redoReviewEnd)}.`;
  }
  const left = pendingCount(t) + redoOpen(t);
  if (t.stage === 3) return left ? `${n(left)} câu chưa xong sẽ sang Dự phòng để chuyển người khác.` : "Đủ câu đạt. Nhiệm vụ hoàn thành sớm, không cần Dự phòng.";
  return left ? `Chốt thiếu ${n(left)} câu. Các câu này trả về kho, không giao nữa.` : "Đủ câu đạt. Chốt xong không sửa được nữa.";
}
export const nextLabel = (t) => (isContribution(t) ? (t.stage === 1 ? "Chuyển sang Kiểm duyệt" : "Chốt nhiệm vụ") : (t.stage === 4 || (t.stage === 3 && pendingCount(t) + redoOpen(t) === 0) ? "Chốt nhiệm vụ" : `Chuyển sang ${stageName(t.stage + 1)}`));

/* ---------- Giao lại ---------- */
// choices: [{ fromId, deadline, splits: [{ toId, count }] }]; một nhóm câu có thể chia cho nhiều người
export function assignRedo(t, choices) {
  const picked = new Map(choices.map((c) => [c.fromId, c]));
  const added = t.pending
    .filter((g) => picked.has(g.fromId))
    .flatMap((g) => {
      const { deadline, splits } = picked.get(g.fromId);
      let at = 0;
      return splits
        .map(({ toId, count }) => {
          const items = g.items.slice(at, (at += count));
          return items.length ? newRedo(t, t.stage, { ...g, items }, { toId, deadline }) : null;
        })
        .filter(Boolean);
    });
  return { ...t, pending: t.pending.filter((g) => !picked.has(g.fromId)), redos: [...t.redos, ...added] };
}
export function undoRedo(t, redoId) {
  const r = t.redos.find((x) => x.id === redoId);
  if (!r || r.done > 0) return t;
  // Trả câu về đúng nhóm của speaker cũ (nhóm có thể đã chia cho nhiều người)
  const has = t.pending.some((g) => g.fromId === r.fromId);
  const pending = has ? t.pending.map((g) => (g.fromId === r.fromId ? { ...g, items: [...g.items, ...r.items] } : g)) : [...t.pending, { fromId: r.fromId, items: r.items }];
  return { ...t, redos: t.redos.filter((x) => x.id !== redoId), pending };
}

