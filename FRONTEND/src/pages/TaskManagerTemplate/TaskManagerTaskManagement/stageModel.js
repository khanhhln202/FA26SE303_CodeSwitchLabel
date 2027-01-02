// Luật và số liệu của trang Quản lý nhiệm vụ: đổi dữ liệu API sang dạng giao diện cần. Không có JSX, không gọi API.
//
// Ghi âm:   1 Ghi âm (Recording) -> 2 Kiểm duyệt (Review) -> 3 Ghi bù (Retake) -> 4 Dự phòng (Reserve)
// Đóng góp: 1 Đóng góp (Contribution) -> 2 Kiểm duyệt (Review)
// Backend tự chuyển giai đoạn khi hết hạn và tự chốt (Finished) khi đủ câu đạt.

export const RECORD_STAGES = [
  { key: 1, code: "Recording", name: "Ghi âm", who: "Speaker" },
  { key: 2, code: "Review", name: "Kiểm duyệt", who: "Reviewer" },
  { key: 3, code: "Retake", name: "Ghi bù", who: "Ghi lại, duyệt lại" },
  { key: 4, code: "Reserve", name: "Dự phòng", who: "Chuyển người khác" },
];
export const CONTRIB_STAGES = [
  { key: 1, code: "Contribution", name: "Đóng góp", who: "Speaker viết câu" },
  { key: 2, code: "Review", name: "Kiểm duyệt", who: "Reviewer" },
];
// Số ngày mặc định, giống mặc định của backend
export const RECORD_DAYS = { record: 7, review: 7, redo: 4, redoReview: 3, reserve: 7 };
export const CONTRIB_DAYS = { write: 7, review: 4 };

export const isContribution = (t) => t.taskType === "Contribution";
export const isRecording = (t) => t.taskType === "Recording";
export const stagesOf = (t) => (isContribution(t) ? CONTRIB_STAGES : RECORD_STAGES);
export const lastStage = (t) => stagesOf(t).length;
export const stageNameOf = (t, n = t.stage) => stagesOf(t)[n - 1]?.name || "Hoàn thành";

/* ---------- Ngày: mọi mốc tính theo giờ Việt Nam ---------- */
const DAY = 86400000;
const VN_OFFSET = 7 * 3600000;
const vnDay = (ms) => new Date(ms + VN_OFFSET).toISOString().slice(0, 10);
export const todayISO = () => vnDay(Date.now());
export const addDays = (iso, n) => new Date(Date.parse(`${iso}T00:00:00Z`) + n * DAY).toISOString().slice(0, 10);
export const diffDays = (a, b) => Math.round((Date.parse(`${a}T00:00:00Z`) - Date.parse(`${b}T00:00:00Z`)) / DAY);
// Mốc của backend là thời điểm kết thúc (0 giờ ngày hôm sau) -> ngày cuối cùng còn làm được
export const lastDayOf = (until) => (until ? vnDay(Date.parse(until) - 1) : "");
export const endOfDay = (day) => `${day}T23:59:59+07:00`;
export const isPast = (until) => Boolean(until) && Date.parse(until) <= Date.now();
export const dm = (iso) => (iso ? `${iso.slice(8, 10)}/${iso.slice(5, 7)}` : "");
export const dmy = (iso) => (iso ? `${dm(iso)}/${iso.slice(0, 4)}` : "");
const WEEKDAY = ["CN", "T2", "T3", "T4", "T5", "T6", "T7"];
export const weekday = (iso) => WEEKDAY[new Date(`${iso}T00:00:00Z`).getUTCDay()];
export const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");

// Xem trước lịch lúc tạo: số ngày từng phần -> ngày cuối của từng phần
export function previewSchedule(start, days) {
  let end = addDays(start, -1);
  return Object.fromEntries(Object.entries(days).map(([key, n]) => {
    const from = addDays(end, 1);
    end = addDays(end, n);
    return [key, { from, to: end }];
  }));
}

export function rangeOf(t, key) {
  const s = t.schedule;
  if (isContribution(t)) return key === 1 ? { from: s.start, to: s.writeEnd } : { from: addDays(s.writeEnd, 1), to: s.reviewEnd };
  if (key === 1) return { from: s.start, to: s.recordEnd };
  if (key === 2) return { from: addDays(s.recordEnd, 1), to: s.reviewEnd };
  if (key === 3) return { from: addDays(s.reviewEnd, 1), to: s.redoReviewEnd };
  return { from: addDays(s.redoReviewEnd, 1), to: s.reserveEnd };
}

export function timeLeft(to) {
  const left = diffDays(to, todayISO());
  if (left < 0) return { text: `quá hạn ${-left} ngày`, tone: "late" };
  if (left === 0) return { text: "hạn hôm nay", tone: "soon" };
  return { text: `còn ${left} ngày`, tone: left <= 1 ? "soon" : "ok" };
}

/* ---------- API -> dữ liệu của trang ---------- */
const person = (p) => ({ userId: Number(p.userId), fullName: p.fullName, targetQty: p.targetQty ?? 0, done: p.done ?? 0, failed: p.failed ?? 0 });

function scheduleOf(row, coord) {
  const r = coord?.recordingSchedule;
  const c = coord?.contributionSchedule;
  if (r) {
    const recordEnd = lastDayOf(r.recordingUntil);
    return {
      start: row.startDate || lastDayOf(row.createdAt), recordEnd, reviewEnd: lastDayOf(r.reviewUntil), redoEnd: lastDayOf(r.retakeUntil),
      redoReviewEnd: lastDayOf(r.finalReviewUntil), reserveEnd: lastDayOf(r.reserveUntil || r.finalReviewUntil),
    };
  }
  return c ? { start: row.startDate || lastDayOf(row.createdAt), writeEnd: lastDayOf(c.writeUntil), reviewEnd: lastDayOf(c.reviewUntil) } : null;
}

// Nhiệm vụ gốc để hiện ở danh sách: bỏ nhiệm vụ duyệt và nhiệm vụ con (chúng nằm trong phần mở rộng)
export function rootTasks(rows) {
  const reviewOf = new Map();
  rows.filter((r) => r.taskType === "Review" && r.status !== "Cancelled").forEach((r) => {
    const source = r.recordingTaskId ?? r.contributionTaskId;
    if (source != null) reviewOf.set(source, r);
  });
  return rows
    .filter((r) => r.taskType !== "Review" && r.parentTaskId == null)
    .map((r) => ({ ...r, review: reviewOf.get(r.taskId) || null }))
    .sort((a, b) => (a.status === "Cancelled") - (b.status === "Cancelled") || b.taskId - a.taskId);
}

export function buildTask(row, coord, videos) {
  const stageCode = coord?.stage ?? row.stage ?? null;
  const staged = Boolean(stageCode);
  const cancelled = row.status === "Cancelled";
  const closed = row.status === "Completed" || stageCode === "Finished";
  const stages = isContribution(row) ? CONTRIB_STAGES : RECORD_STAGES;
  const assignees = (coord?.speakers?.length ? coord.speakers : row.assignees || []).map(person);
  const reviewers = (coord?.reviewers?.length ? coord.reviewers : row.review?.assignees?.length ? row.review.assignees : row.reviewers || []).map(person);
  const task = {
    taskId: row.taskId,
    reviewTaskId: row.review?.taskId ?? null,
    taskType: row.taskType,
    taskName: row.description || row.waveName || `Nhiệm vụ #${row.taskId}`,
    domain: row.domain,
    batchId: row.waveId ?? null,
    batchName: row.waveName || null,
    status: closed ? "Completed" : row.status,
    startDate: row.startDate || "",
    deadline: lastDayOf(row.deadline),
    staged, stageCode, closed, cancelled,
    stage: closed ? stages.length + 1 : stages.find((s) => s.code === stageCode)?.key ?? 1,
    loaded: Boolean(coord),
    schedule: scheduleOf(row, coord),
    raw: coord?.recordingSchedule || coord?.contributionSchedule || null,
    version: coord?.version,
    target: row.progress.targetQty,
    progress: { targetQty: row.progress.targetQty, done: row.progress.done, submitted: row.progress.submitted },
    recordedPairs: row.progress.submittedPairs ?? null, // số câu đã ghi đủ 2 bản ngay trong giai đoạn Ghi âm
    totals: coord?.progress || null,
    items: coord?.items || [],
    children: coord?.children || [],
    reports: coord?.reportReview || null,
    assignees, reviewers,
    videos: videos || [],
  };
  if (row.taskType === "Video") {
    const byId = new Map();
    task.videos.filter((v) => v.reviewerId).forEach((v) => {
      const r = byId.get(v.reviewerId) || { userId: v.reviewerId, fullName: v.reviewerName || `Reviewer #${v.reviewerId}`, targetQty: 0, done: 0 };
      r.targetQty += 1;
      if (v.status === "Approved") r.done += 1;
      byId.set(v.reviewerId, r);
    });
    task.assignees = [];
    if (videos) {
      task.reviewers = [...byId.values()];
      task.progress = { targetQty: videos.length, done: videos.filter((v) => v.status === "Approved").length, submitted: 0 };
    } else {
      task.reviewers = assignees;
    }
  }
  return task;
}

/* ---------- Số liệu ---------- */
const RECORDED = ["PendingReview", "Approved", "Rejected"]; // đã ghi đủ 2 bản
const REDO = ["Missing", "Partial", "Rejected"]; // còn giao lại được
const countIn = (items, ...statuses) => items.filter((i) => statuses.includes(i.status)).length;

// Từng speaker: số câu đã ghi đủ 2 bản (ghi âm) hoặc đã viết (đóng góp), và số câu đạt
export const speakersOf = (t) =>
  t.assignees.map((p) => {
    if (!t.loaded) return { ...p, recorded: p.done, passed: p.done };
    const mine = t.items.filter((i) => i.userId === p.userId && (!isContribution(t) || i.taskId === t.taskId));
    return { ...p, recorded: isContribution(t) ? mine.length : countIn(mine, ...RECORDED), passed: countIn(mine, "Approved") };
  });

// Từ Ghi bù trở đi, câu chưa đạt rời nhiệm vụ gốc nên `items` không còn cho biết lúc Ghi âm đã ghi được bao nhiêu.
// Backend vẫn giữ tổng đó ở submittedPairs; chỉ thiếu số của từng người khi có nhiều speaker mà chưa ghi đủ.
export const recordedInStage1 = (t) => (t.stage > 2 && t.recordedPairs != null ? Math.min(t.target, t.recordedPairs) : speakersOf(t).reduce((n, p) => n + p.recorded, 0));
export const needsRecordings = (t) => !isContribution(t) && t.stage > 2 && t.assignees.length > 1 && recordedInStage1(t) < t.target;
// bySpeaker: Map(userId -> số câu đã ghi), chỉ cần khi needsRecordings; recorded = null nghĩa là chưa biết
export function stage1Speakers(t, bySpeaker) {
  return speakersOf(t).map((p) => {
    if (isContribution(t) || t.stage <= 2) return p;
    if (needsRecordings(t)) return { ...p, recorded: bySpeaker ? Math.min(p.targetQty, bySpeaker.get(p.userId) || 0) : null };
    return { ...p, recorded: t.assignees.length === 1 ? recordedInStage1(t) : p.targetQty };
  });
}
export function countPairs(recordings) {
  const pairs = new Map();
  recordings.filter((r) => r.status !== "QcFailed").forEach((r) => {
    const key = `${r.speakerId}|${r.scriptId}`;
    if (!pairs.has(key)) pairs.set(key, { userId: Number(r.speakerId), variants: new Set() });
    pairs.get(key).variants.add(r.sentenceVariant);
  });
  const bySpeaker = new Map();
  pairs.forEach(({ userId, variants }) => variants.size === 2 && bySpeaker.set(userId, (bySpeaker.get(userId) || 0) + 1));
  return bySpeaker;
}

const paceOf = (done, target, from, to) => {
  if (done >= target) return "done";
  const total = diffDays(to, from) + 1;
  const passed = Math.min(total, Math.max(0, diffDays(todayISO(), from)));
  // Làm được dưới 70% phần lẽ ra phải xong tới hôm nay
  return done < target * (passed / total) * 0.7 ? "slow" : "ok";
};
export const speakerPace = (t, p) => {
  const { from, to } = rangeOf(t, 1);
  return paceOf(p.recorded, p.targetQty, from, to);
};

// Kết quả của 1 nhiệm vụ con (ghi lại, dự phòng, đóng góp bổ sung)
export function childStats(t, child) {
  const items = t.items.filter((i) => i.taskId === child.taskId);
  const total = child.progress.targetQty;
  const contrib = isContribution(t);
  const passed = countIn(items, "Approved");
  const waiting = countIn(items, "PendingReview");
  // Câu đã rời nhiệm vụ con này vì được giao tiếp cho người khác
  const moved = contrib ? 0 : Math.max(0, total - items.length);
  const here = contrib ? items.length : countIn(items, ...RECORDED);
  // Câu đã chuyển đi vẫn tính là người này đã ghi, nếu họ có ghi
  const recorded = moved ? Math.min(total, Math.max(here, child.progress.submittedPairs ?? 0)) : here;
  const failed = recorded - passed - waiting;
  const open = Math.max(0, total - here - moved);
  const state = open > 0 ? (isPast(child.deadline) ? "late" : "recording") : waiting > 0 ? "waiting" : failed > 0 && !moved ? "failed" : moved ? "moved" : "done";
  return { child, items, total, recorded, passed, failed, waiting, moved, open, state };
}
export const childrenOf = (t, kind) => t.children.filter((c) => c.childKind === kind).map((c) => childStats(t, c));
export const canWithdraw = ({ child, recorded }) => child.status === "InProgress" && !recorded && !child.progress.submitted;

// Câu còn thiếu chưa có ai đang ghi, gom theo speaker đang giữ -> giao ở Dự phòng
export function redoGroups(t) {
  const running = new Set(t.children.filter((c) => !isPast(c.deadline)).map((c) => c.taskId));
  const groups = new Map();
  t.items.filter((i) => REDO.includes(i.status) && !running.has(i.taskId)).forEach((i) => {
    if (!groups.has(i.userId)) groups.set(i.userId, []);
    groups.get(i.userId).push(i);
  });
  return [...groups].map(([fromUserId, items]) => ({ fromUserId, items }));
}
export const missingContrib = (t) => (isContribution(t) && t.stage === 2 ? t.totals?.unassignedQty || 0 : 0);

// Tiến độ ở hàng danh sách: mỗi giai đoạn đếm đúng việc của giai đoạn đó
export function progressOf(t) {
  const p = t.totals;
  if (t.taskType === "Video") return { value: t.progress.done, total: t.progress.targetQty, label: "video đã duyệt" };
  if (!t.staged || !p) return { value: t.progress.done, total: t.target, label: isContribution(t) ? "câu đã viết" : "câu đạt" };
  if (isContribution(t)) {
    if (t.closed) return { value: p.approved, total: p.submitted, label: "câu đạt" };
    return t.stage === 2 ? { value: p.reviewed, total: p.submitted, label: "câu đã duyệt" } : { value: p.submitted, total: p.targetQty, label: "câu đã viết" };
  }
  if (t.stage === 1) return { value: p.submitted, total: p.targetQty, label: "câu đã ghi" };
  if (t.stage === 2) return { value: p.reviewed, total: p.submitted, label: "câu đã duyệt" };
  return { value: p.approved, total: p.targetQty, label: "câu đạt" };
}

export const isUnsplit = (t) =>
  t.taskType === "Video" ? !t.videos.some((v) => v.reviewerId) && !t.reviewers.length : !t.assignees.length || !t.reviewers.length;

/* ---------- Chuyển giai đoạn: cùng luật với backend để không bấm rồi mới báo lỗi ---------- */
const UNTIL = { Recording: "recordingUntil", Contribution: "writeUntil", Review: "reviewUntil", Retake: "finalReviewUntil", Reserve: "reserveUntil" };
export const stageUntil = (t) => t.raw?.[UNTIL[t.stageCode]];
const isComplete = (t) => {
  const p = t.totals;
  return p.pendingReview === 0 && (isContribution(t) ? p.submitted >= p.targetQty && p.reviewed === p.submitted : p.approved >= p.targetQty);
};
// "" = chuyển được; ngược lại là lý do chưa chuyển được
export function advanceBlock(t) {
  if (!t.totals) return "Đang tải tiến độ.";
  const p = t.totals;
  if (t.stage === 1) return isUnsplit(t) ? "Chia việc trước khi chuyển." : "";
  if (isComplete(t)) return "";
  const due = isPast(stageUntil(t));
  const waiting = p.pendingReview ? `Còn ${fmt(p.pendingReview)} câu chờ duyệt` : "";
  if (isContribution(t)) {
    const short = p.targetQty - p.submitted;
    return `${[waiting, short > 0 && `thiếu ${fmt(short)} câu`].filter(Boolean).join(", ")}. Duyệt hết và đủ chỉ tiêu thì tự hoàn thành.`.replace(/^t/, "T");
  }
  if (t.stage === 2) return due || !p.pendingReview ? "" : `${waiting}. Duyệt hết hoặc hết hạn mới chuyển được.`;
  if (t.stage === 3) {
    if (due || (!p.pendingReview && p.submitted >= p.targetQty && p.unassignedQty > 0)) return "";
    return `${waiting || `Còn ${fmt(p.missingQty)} câu chưa đạt`}. Hết hạn Ghi bù sẽ tự sang Dự phòng.`;
  }
  return `Còn thiếu ${fmt(p.missingQty)} câu. Đủ câu đạt thì tự hoàn thành.`;
}
export const nextLabel = (t) => (t.stage > 1 && t.totals && isComplete(t) ? "Chốt nhiệm vụ" : t.stage >= lastStage(t) ? "" : `Chuyển sang ${stageNameOf(t, t.stage + 1)}`);

export function advanceNote(t) {
  const p = t.totals;
  const s = t.schedule;
  if (t.stage > 1 && isComplete(t)) return "Đủ câu đạt. Nhiệm vụ sẽ hoàn thành.";
  if (t.stage === 1) {
    const left = Math.max(0, p.targetQty - p.submitted);
    if (isContribution(t)) return `Speaker không viết thêm được nữa${left ? `, còn thiếu ${fmt(left)} câu so với chỉ tiêu` : ""}. Reviewer duyệt ${fmt(p.submitted)} câu đến ${dm(s.reviewEnd)}.`;
    return left ? `${fmt(left)} câu chưa ghi sẽ khoá lại, tới Ghi bù thì tự giao lại cho chính người đó.` : "Mọi speaker đã ghi xong phần của mình.";
  }
  if (t.stage === 2) return `Câu không đạt và chưa ghi tự giao lại cho chính người đã ghi, ghi lại đến ${dm(s.redoEnd)}, reviewer cũ duyệt lại đến ${dm(s.redoReviewEnd)}.`;
  return `${fmt(p.missingQty)} câu chưa đạt sang Dự phòng để bạn chuyển cho người khác.`;
}

/* ---------- Gia hạn ---------- */
const RECORD_KEYS = ["recordingUntil", "reviewUntil", "retakeUntil", "finalReviewUntil", "reserveUntil"];
const CONTRIB_KEYS = ["writeUntil", "reviewUntil"];
// Backend chỉ cho gia hạn mốc chưa hết hạn
export const canExtend = (t) => Boolean(t.raw) && !isPast(stageUntil(t));
export const reserveDays = (t) => diffDays(t.schedule.reserveEnd, t.schedule.redoReviewEnd);
// keepEnd = lấy ngày từ Dự phòng, ngày chốt giữ nguyên. Mốc không đổi phải gửi lại đúng giá trị cũ
export function extendRaw(t, days, keepEnd) {
  const keys = isContribution(t) ? CONTRIB_KEYS : RECORD_KEYS;
  let from = keys.indexOf(UNTIL[t.stageCode]);
  if (t.stageCode === "Retake" && !isPast(t.raw.retakeUntil)) from = keys.indexOf("retakeUntil");
  return {
    ...Object.fromEntries(keys.map((key, i) => [key, i < from || (keepEnd && key === "reserveUntil") ? t.raw[key] : new Date(Date.parse(t.raw[key]) + days * DAY).toISOString()])),
    version: t.version,
  };
}
export const withRaw = (t, raw) => ({
  ...t,
  schedule: isContribution(t)
    ? { ...t.schedule, writeEnd: lastDayOf(raw.writeUntil), reviewEnd: lastDayOf(raw.reviewUntil) }
    : { ...t.schedule, recordEnd: lastDayOf(raw.recordingUntil), reviewEnd: lastDayOf(raw.reviewUntil), redoEnd: lastDayOf(raw.retakeUntil), redoReviewEnd: lastDayOf(raw.finalReviewUntil), reserveEnd: lastDayOf(raw.reserveUntil) },
});

/* ---------- Việc manager phải làm ngay; null = cứ để chạy ---------- */
export function actionOf(t) {
  if (t.closed || t.cancelled) return null;
  if (isUnsplit(t) && (t.taskType !== "Video" || t.videos.length)) return { label: "Chia việc", level: "must" };
  if (!t.staged) return t.deadline && t.deadline < todayISO() ? { label: "Quá hạn", level: "watch" } : null;
  if (!t.totals) return null;
  if (t.stage === 1) {
    if (t.totals.submitted >= t.totals.targetQty) return { label: "Chuyển được rồi", level: "must" };
    const slow = speakersOf(t).filter((p) => speakerPace(t, p) === "slow").length;
    return slow ? { label: `${slow} speaker ${isContribution(t) ? "viết" : "ghi"} chậm`, level: "watch" } : null;
  }
  const missing = missingContrib(t);
  if (missing) return { label: `Còn thiếu ${fmt(missing)} câu`, level: "must" };
  if (t.stage === 4) {
    const left = redoGroups(t).reduce((n, g) => n + g.items.length, 0);
    if (left) return { label: `${fmt(left)} câu cần người ghi`, level: "must" };
  } else if (!isContribution(t) && !advanceBlock(t)) return { label: "Chuyển được rồi", level: "must" };
  const late = t.children.map((c) => childStats(t, c)).filter((c) => c.state === "late").length;
  if (late) return { label: `${late} phần giao lại quá hạn`, level: "watch" };
  if (t.reports?.waiting && diffDays(lastDayOf(stageUntil(t)), todayISO()) <= 1) return { label: `${fmt(t.reports.waiting)} câu báo lỗi chờ duyệt`, level: "watch" };
  return isPast(stageUntil(t)) ? { label: `Quá hạn ${stageNameOf(t)}`, level: "watch" } : null;
}

/* ---------- Giao lại ---------- */
// Chia đều n câu cho các người nhận, người đứng trước nhận phần dư
export const evenSplit = (ids, total) => ids.map((toId, i) => ({ toId, count: Math.floor(total / ids.length) + (i < total % ids.length ? 1 : 0) }));
// Ngày hạn chọn được: từ mai (hoặc hôm nay nếu là ngày cuối) đến hết giai đoạn
export function deadlineDays(t) {
  const today = todayISO();
  const last = lastDayOf(stageUntil(t));
  if (isPast(stageUntil(t))) return [];
  const first = last > today ? addDays(today, 1) : today;
  return Array.from({ length: diffDays(last, first) + 1 }, (_, i) => addDays(first, i));
}
// Hạn gửi lên không được vượt mốc của giai đoạn
export const childDeadline = (t, day) => (Date.parse(endOfDay(day)) > Date.parse(stageUntil(t)) ? stageUntil(t) : endOfDay(day));

/* ---------- Tạo nhiệm vụ ---------- */
// Giữ thêm khoảng 10% câu trong kho để thay câu bị speaker báo lỗi
export const spareOf = (target, available) => Math.max(0, Math.min(Math.ceil(target * 0.1), available - target));

/* ---------- Khung duyệt ---------- */
export const BAR = { pass: "#1D9E75", fail: "#D9534A", wait: "#B9B6AC" };
// Reviewer của các nhiệm vụ ghi lại: cộng đúng done / targetQty API trả (tính theo câu, duyệt đủ cả 2 bản mới là 1 câu)
export function mergeReviewers(rows) {
  const byId = new Map();
  rows.forEach(({ child }) => (child.reviewers || []).forEach((r) => {
    const p = byId.get(r.userId) || { userId: r.userId, fullName: r.fullName, targetQty: 0, done: 0 };
    byId.set(r.userId, { ...p, targetQty: p.targetQty + (r.targetQty || 0), done: p.done + (r.done || 0) });
  }));
  return [...byId.values()];
}
