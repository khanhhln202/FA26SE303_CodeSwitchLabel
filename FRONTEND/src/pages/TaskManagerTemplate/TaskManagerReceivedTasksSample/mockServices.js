/**
 * Service giả cho trang mẫu "Điều phối nhiệm vụ (mẫu)".
 * Cùng tên hàm với taskService/adminService mà trang thật dùng, nhưng chỉ đọc/ghi dữ liệu trong bộ nhớ:
 * không gọi API, tải lại trang là về dữ liệu ban đầu.
 */

const pad = (n) => String(n).padStart(2, "0");
const isoDay = (offset) => {
  const d = new Date();
  d.setDate(d.getDate() + offset);
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
};
const deadlineIn = (days) => `${isoDay(days)}T23:59:59+07:00`;
const createdAgo = (days) => `${isoDay(-days)}T09:00:00+07:00`;
const delay = (value) => new Promise((resolve) => setTimeout(() => resolve(structuredClone(value)), 150));

const SPEAKERS = [
  { userId: 201, fullName: "Nguyễn Minh Anh" },
  { userId: 202, fullName: "Trần Hoàng Nam" },
  { userId: 203, fullName: "Lê Thu Hà" },
  { userId: 204, fullName: "Phạm Quốc Bảo" },
  { userId: 205, fullName: "Võ Ngọc Linh" },
];
const REVIEWERS = [
  { userId: 301, fullName: "Đặng Thanh Tâm" },
  { userId: 302, fullName: "Bùi Gia Huy" },
  { userId: 303, fullName: "Hoàng Mai Phương" },
  { userId: 304, fullName: "Ngô Đức Thịnh" },
];
const TOPICS = [
  { code: "TECH", name: "Công nghệ", isActive: true },
  { code: "DAILY", name: "Đời sống", isActive: true },
  { code: "EDU", name: "Giáo dục", isActive: true },
];
export const MOCK_WAVES = [
  { waveId: 11, waveName: "Kho hằng ngày", domain: "DAILY", startDate: isoDay(-20), counts: { available: 260, inTask: 90, recorded: 50, locked: 0 } },
  { waveId: 12, waveName: "Kho công nghệ tháng 12", domain: "TECH", startDate: isoDay(-10), counts: { available: 380, inTask: 120, recorded: 0, locked: 0 } },
  { waveId: 13, waveName: "Kho giáo dục", domain: "EDU", startDate: isoDay(-40), counts: { available: 40, inTask: 60, recorded: 0, locked: 0 } },
];
const WAVES = MOCK_WAVES;

const person = (u, role, targetQty, done, failed = 0) => ({ ...u, role, targetQty, done, failed });
const nameOf = (id) => [...SPEAKERS, ...REVIEWERS].find((u) => u.userId === id)?.fullName || `Người dùng #${id}`;

let nextTaskId = 1000;

const initialTasks = () => [
  // Mới nhận, chưa chia cho ai -> "Cần chia"
  {
    taskId: 501, taskType: "Recording", description: "Ghi âm kho công nghệ tháng 12", waveId: 12, waveName: "Kho công nghệ tháng 12",
    domain: "TECH", status: "InProgress", createdAt: createdAgo(0), deadline: deadlineIn(20),
    progress: { targetQty: 120, done: 0, submitted: 0 }, assignees: [],
  },
  // Đang làm, đã chia đủ speaker + reviewer (Ghi âm: mỗi reviewer nhận chung cả pool bản thu của task)
  {
    taskId: 502, taskType: "Recording", description: "Ghi âm kho hằng ngày", waveId: 11, waveName: "Kho hằng ngày",
    domain: "DAILY", status: "InProgress", createdAt: createdAgo(3), deadline: deadlineIn(12),
    progress: { targetQty: 90, done: 41, submitted: 58 },
    assignees: [person(SPEAKERS[0], "Speaker", 30, 18), person(SPEAKERS[1], "Speaker", 30, 13), person(SPEAKERS[2], "Speaker", 30, 10)],
  },
  {
    taskId: 503, taskType: "Review", description: "Duyệt · Ghi âm kho hằng ngày", waveId: 11, recordingTaskId: 502,
    domain: "DAILY", status: "InProgress", createdAt: createdAgo(3), deadline: deadlineIn(12),
    progress: { targetQty: 90, done: 41 },
    assignees: [person(REVIEWERS[0], "Reviewer", 90, 16, 2), person(REVIEWERS[1], "Reviewer", 90, 14, 1), person(REVIEWERS[2], "Reviewer", 90, 11)],
  },
  // Trễ hạn
  {
    taskId: 504, taskType: "Recording", description: "Ghi âm kho giáo dục", waveId: 13, waveName: "Kho giáo dục",
    domain: "EDU", status: "InProgress", createdAt: createdAgo(30), deadline: deadlineIn(-2),
    progress: { targetQty: 60, done: 38, submitted: 44 },
    assignees: [person(SPEAKERS[3], "Speaker", 30, 21), person(SPEAKERS[4], "Speaker", 30, 17)],
  },
  {
    taskId: 505, taskType: "Review", description: "Duyệt · Ghi âm kho giáo dục", waveId: 13, recordingTaskId: 504,
    domain: "EDU", status: "InProgress", createdAt: createdAgo(30), deadline: deadlineIn(-2),
    progress: { targetQty: 60, done: 38 },
    assignees: [person(REVIEWERS[0], "Reviewer", 60, 14), person(REVIEWERS[2], "Reviewer", 60, 13, 1), person(REVIEWERS[3], "Reviewer", 60, 11)],
  },
  // Câu đóng góp (không thuộc kho nào)
  {
    taskId: 506, taskType: "Contribution", description: "Câu về đời sống văn phòng", waveId: null,
    domain: "DAILY", status: "InProgress", createdAt: createdAgo(2), deadline: deadlineIn(15),
    progress: { targetQty: 40, done: 12, submitted: 19 },
    assignees: [person(SPEAKERS[1], "Speaker", 20, 7), person(SPEAKERS[4], "Speaker", 20, 5)],
  },
  {
    taskId: 507, taskType: "Review", description: "Duyệt · Câu về đời sống văn phòng", waveId: null, contributionTaskId: 506,
    domain: "DAILY", status: "InProgress", createdAt: createdAgo(2), deadline: deadlineIn(15),
    progress: { targetQty: 40, done: 12 },
    assignees: [person(REVIEWERS[1], "Reviewer", 40, 12, 3)],
  },
  // Video hội thoại
  {
    taskId: 508, taskType: "Video", description: "Duyệt video hội thoại tuần này", waveId: null,
    domain: "TECH", status: "InProgress", createdAt: createdAgo(1), deadline: deadlineIn(7),
    progress: { targetQty: 3, done: 1 }, assignees: [],
  },
  // Đã hoàn thành
  {
    taskId: 509, taskType: "Recording", description: "Ghi âm kho hằng ngày (đợt đầu)", waveId: 11, waveName: "Kho hằng ngày",
    domain: "DAILY", status: "Completed", createdAt: createdAgo(25), deadline: deadlineIn(-5), completedAt: createdAgo(6),
    progress: { targetQty: 50, done: 50, submitted: 50 },
    assignees: [person(SPEAKERS[0], "Speaker", 25, 25), person(SPEAKERS[2], "Speaker", 25, 25)],
  },
  {
    taskId: 510, taskType: "Review", description: "Duyệt · Ghi âm kho hằng ngày (đợt đầu)", waveId: 11, recordingTaskId: 509,
    domain: "DAILY", status: "Completed", createdAt: createdAgo(25), deadline: deadlineIn(-5),
    progress: { targetQty: 50, done: 50 },
    assignees: [person(REVIEWERS[0], "Reviewer", 50, 17), person(REVIEWERS[1], "Reviewer", 50, 17, 2), person(REVIEWERS[3], "Reviewer", 50, 16)],
  },
];

// Video đã duyệt transcript, chưa nằm trong nhiệm vụ nào: dùng cho form "Tạo nhiệm vụ" loại Video
const ASSIGNABLE_VIDEOS = [
  { sourceVideoId: 4, title: "Học tiếng Anh qua podcast mỗi ngày", durationSec: 742, segmentCount: 28 },
  { sourceVideoId: 5, title: "Review laptop cho sinh viên IT", durationSec: 1105, segmentCount: 51 },
  { sourceVideoId: 6, title: "Một ngày làm việc của designer", durationSec: 860, segmentCount: 33 },
];

const initialVideos = () => ({
  508: [
    { sourceVideoId: 1, title: "Sống Xê Dịch - Xu thế thời đại hay trào lưu nhất thời", durationSec: 1326, segmentCount: 7, status: "Reviewed", reviewerId: 301, reviewerName: REVIEWERS[0].fullName },
    { sourceVideoId: 2, title: "Làm việc remote - Tự do hay áp lực?", durationSec: 954, segmentCount: 42, status: "InReview", reviewerId: 302, reviewerName: REVIEWERS[1].fullName },
    { sourceVideoId: 3, title: "Startup công nghệ ở Việt Nam năm 2026", durationSec: 1810, segmentCount: 65, status: "ReadyForTranscriptReview", reviewerId: null, reviewerName: null },
  ],
});

let tasks = initialTasks();
let videosByTask = initialVideos();

const findTask = (id) => {
  const t = tasks.find((x) => Number(x.taskId) === Number(id));
  if (!t) throw { response: { data: { title: `Không tìm thấy nhiệm vụ #${id}.` } } };
  return t;
};

export const mockTaskService = {
  getTasks: () => delay({ items: tasks.filter((t) => t.status !== "Deleted") }),
  getWaves: () => delay({ items: WAVES }),
  getAssignableUsers: () => delay(REVIEWERS.map((u, i) => ({ ...u, activeVideoCount: i % 2 }))),
  getMinimumRecordingReviewers: () => delay(3),
  getTaskVideos: (taskId) => delay(videosByTask[taskId] || []),
  // Trang chỉ cần summary.progress và items (từng câu); dữ liệu mẫu không có từng câu nên trả items rỗng
  getTaskById: (taskId) => {
    const t = findTask(taskId);
    return delay({ summary: { ...t }, items: [] });
  },
  setTaskVideos: (taskId, payload) => {
    const current = videosByTask[taskId] || [];
    videosByTask = {
      ...videosByTask,
      [taskId]: current.map((v) => {
        const next = payload.find((p) => Number(p.sourceVideoId) === Number(v.sourceVideoId));
        const reviewerId = next?.reviewerId ?? null;
        return { ...v, reviewerId, reviewerName: reviewerId ? nameOf(reviewerId) : null };
      }),
    };
    return delay({ ok: true });
  },
  setAssignments: (taskId, { assignments = [] }) => {
    const t = findTask(taskId);
    const role = t.taskType === "Review" ? "Reviewer" : "Speaker";
    const old = new Map((t.assignees || []).map((a) => [a.userId, a]));
    t.assignees = assignments.map((a) => ({
      userId: a.userId,
      fullName: nameOf(a.userId),
      role,
      targetQty: a.targetQty ?? 0,
      done: Math.min(old.get(a.userId)?.done ?? 0, a.targetQty ?? 0),
      failed: old.get(a.userId)?.failed ?? 0,
    }));
    return delay({ ok: true });
  },
  getAssignableVideos: () => delay(ASSIGNABLE_VIDEOS.filter((v) => !Object.values(videosByTask).flat().some((x) => x.sourceVideoId === v.sourceVideoId))),
  assignWave: () => delay({ ok: true }),
  getAdminRecordingBatchScripts: () => delay({ items: [], totalCount: 0 }),
  // Dữ liệu mẫu không có từng câu: coi như lấy đủ số câu yêu cầu từ kho
  addTaskItems: (_taskId, body) => delay({ added: body?.autoFill?.count ?? body?.scriptIds?.length ?? 0 }),
  createTask: (body) => {
    const wave = WAVES.find((w) => w.waveId === Number(body.waveId));
    const task = {
      ...body,
      // Nhiệm vụ do chính Task Manager tạo: không gắn managerId để luôn hiện trong danh sách của mình
      managerId: null,
      assignedToUserId: null,
      waveName: wave?.waveName ?? null,
      taskId: ++nextTaskId,
      status: "InProgress",
      createdAt: new Date().toISOString(),
      progress: { targetQty: body.targetQty, done: 0, submitted: 0 },
      assignees: [],
    };
    tasks = [...tasks, task];
    if (body.taskType === "Video" && Array.isArray(body.videoIds)) {
      videosByTask = {
        ...videosByTask,
        [task.taskId]: ASSIGNABLE_VIDEOS.filter((v) => body.videoIds.includes(v.sourceVideoId)).map((v) => ({ ...v, status: "ReadyForTranscriptReview", reviewerId: null, reviewerName: null })),
      };
    }
    return delay({ summary: task });
  },
  updateTask: (taskId, changes) => {
    const t = findTask(taskId);
    if (changes.description) t.description = changes.description;
    if (changes.deadline) t.deadline = changes.deadline;
    if (changes.targetQty != null) t.progress = { ...t.progress, targetQty: changes.targetQty };
    if (changes.status) {
      t.status = changes.status;
      t.completedAt = changes.status === "Completed" ? new Date().toISOString() : null;
    }
    return delay({ ok: true });
  },
  cancelTask: (taskId) => {
    findTask(taskId).status = "Cancelled";
    return delay({ ok: true });
  },
  deleteTask: (taskId) => {
    tasks = tasks.filter((t) => Number(t.taskId) !== Number(taskId) && Number(t.recordingTaskId) !== Number(taskId) && Number(t.contributionTaskId) !== Number(taskId));
    return delay({ ok: true });
  },
  deleteTaskFromWave: (_waveId, taskId) => mockTaskService.deleteTask(taskId),
};

export const mockAdminService = {
  getUsers: ({ role } = {}) => delay({ items: role === "Reviewer" ? REVIEWERS : SPEAKERS }),
  getTopics: () => delay(TOPICS),
  getRecordings: () => delay({ items: [] }),
  getImportBatchDetail: () => delay(null),
};
