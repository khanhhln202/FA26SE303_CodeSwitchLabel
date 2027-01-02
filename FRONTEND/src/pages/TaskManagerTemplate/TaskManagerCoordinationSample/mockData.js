// Dữ liệu minh hoạ cho trang Điều phối nhiệm vụ (mẫu). Ngày tính theo hôm nay để lúc nào mở cũng đủ 4 giai đoạn.
import { addDays, advance, buildContribSchedule, buildSchedule, stageRange, todayISO } from "./stageLogic";

export const SPEAKERS = [
  { userId: 11, fullName: "Trần Minh Khoa", passRate: 98 },
  { userId: 12, fullName: "Lê Thảo Vy", passRate: 97 },
  { userId: 13, fullName: "Phạm Quốc Huy", passRate: 95 },
  { userId: 14, fullName: "Nguyễn Hà My", passRate: 93 },
  { userId: 15, fullName: "Võ Thành Đạt", passRate: 90 },
  { userId: 16, fullName: "Đỗ Ngọc Anh", passRate: 88 },
  { userId: 17, fullName: "Bùi Gia Bảo", passRate: 86 },
  { userId: 18, fullName: "Huỳnh Kim Ngân", passRate: 84 },
  { userId: 19, fullName: "Phan Tuấn Kiệt", passRate: 79 },
  { userId: 20, fullName: "Trương Mỹ Linh", passRate: 74 },
];
export const REVIEWERS = [
  { userId: 31, fullName: "Đặng Hoài Nam" },
  { userId: 32, fullName: "Ngô Bảo Châu" },
  { userId: 33, fullName: "Lý Thu Trang" },
  { userId: 34, fullName: "Mai Đức Long" },
  { userId: 35, fullName: "Hồ Ngọc Mai" },
  { userId: 36, fullName: "Tạ Quang Huy" },
];
export const TOPICS = [
  { code: "Technology", name: "Công nghệ" },
  { code: "Education", name: "Giáo dục" },
  { code: "DailyLife", name: "Đời sống" },
  { code: "Travel", name: "Du lịch" },
];
export const WAREHOUSES = [
  { waveId: 1, waveName: "Công nghệ tháng 12", domain: "Technology", available: 1200 },
  { waveId: 2, waveName: "Giáo dục tháng 12", domain: "Education", available: 640 },
  { waveId: 3, waveName: "Hội thoại hàng ngày", domain: "DailyLife", available: 310 },
];
export const FREE_VIDEOS = [
  { sourceVideoId: 301, title: "Talkshow khởi nghiệp công nghệ", sentenceCount: 96, durationSec: 1104 },
  { sourceVideoId: 302, title: "Vlog một ngày đi làm ở Sài Gòn", sentenceCount: 58, durationSec: 742 },
  { sourceVideoId: 303, title: "Phỏng vấn du học sinh", sentenceCount: 73, durationSec: 915 },
];

const SENTENCES = [
  "[vi]Em nhớ [en]upload [vi]tài liệu trước [en]deadline [vi]nhé",
  "[vi]Sáng nay team mình có [en]meeting [vi]lúc chín giờ",
  "[vi]Bạn [en]check [vi]giúp mình giờ bay với",
  "[vi]Chị gửi lại [en]file [vi]báo cáo cho khách hàng rồi",
  "[vi]Cái [en]laptop [vi]này chạy hơi chậm nên em muốn đổi",
  "[vi]Anh [en]review [vi]giúp em đoạn này trước khi gửi đi",
  "[vi]Cuối tuần mình đi [en]camping [vi]ở ngoại ô nhé",
  "[vi]Tối qua mình bị [en]stress [vi]vì bài thi cuối kỳ",
  "[vi]Nhóm em sẽ làm [en]slide [vi]thuyết trình tối nay",
  "[vi]Em đặt [en]appointment [vi]với bác sĩ vào thứ sáu",
  "[vi]Mình cần [en]feedback [vi]của mọi người trước chiều mai",
  "[vi]Quán này có [en]menu [vi]mới nhìn ngon lắm",
];
const REASONS = {
  audio: ["Đọc thiếu từ", "Có tiếng xe chạy ngang", "Âm rè, nghe không rõ", "Đọc sai từ tiếng Anh"],
  text: ["Lỗi chính tả", "Lỗi ngữ pháp", "Câu không tự nhiên"], // text, removed: lý do speaker báo lỗi
  removed: ["Câu không có nghĩa"],
};
export const sentenceOf = (n) => ({ text: SENTENCES[Math.abs(n) % SENTENCES.length] });

const issuesOf = (userId, { audio = 0, text = 0, removed = 0 }) =>
  Object.entries({ audio, text, removed }).flatMap(([kind, n], k) =>
    Array.from({ length: n }, (_, i) => ({
      id: `${userId}-${kind}${i}`,
      kind,
      reason: REASONS[kind][(userId + i) % REASONS[kind].length],
      ...(kind === "audio" ? {} : { outcome: kind === "removed" ? "removed" : i % 2 ? "valid" : "fixed" }), // reviewer kết luận câu báo lỗi
      ...sentenceOf(userId * 3 + k * 5 + i),
    }))
  );
// [userId, chỉ tiêu, đã ghi, lỗi, lý do bận]
const speaker = ([userId, quota, recorded, issues = {}]) => ({
  userId,
  fullName: SPEAKERS.find((p) => p.userId === userId).fullName,
  quota,
  recorded,
  issues: issuesOf(userId, issues),
});

function recording({ taskId, taskName, batchName, domain, startOffset, speakers = [], reviewers = [31, 32, 33], reserve, reviewRatio = 0, target }) {
  const rows = speakers.map(speaker);
  return {
    taskId,
    taskType: "Recording",
    taskName,
    batchName,
    domain,
    target: target ?? rows.reduce((n, s) => n + s.quota, 0),
    reserve, // câu dự trữ còn trong kho, dùng để thay câu bị xoá
    stage: 1,
    closed: false,
    reviewRatio,
    schedule: buildSchedule(addDays(todayISO(), startOffset)),
    speakers: rows,
    reviewers: reviewers.map((id) => REVIEWERS.find((r) => r.userId === id)),
    pending: [],
    redos: [],
  };
}
function contribution({ startOffset, ...rest }) {
  const schedule = buildContribSchedule(addDays(todayISO(), startOffset));
  return { taskType: "Contribution", batchName: null, closed: false, status: "InProgress", videos: [], schedule, startDate: schedule.start, deadline: schedule.reviewEnd, ...rest };
}

// Kiểm duyệt đã qua thì coi như duyệt hết, trừ nhiệm vụ có reviewDemo (số liệu riêng từng reviewer)
const go = (task, stage) => {
  let t = task;
  while (t.stage < stage) t = advance(t.stage === 2 && !t.reviewDemo ? { ...t, reviewRatio: 1 } : t, sentenceOf);
  return t;
};

export function buildTasks() {
  const today = todayISO();

  // Giai đoạn 1: còn 2 ngày, có người ghi chậm
  const recordingNow = recording({
    taskId: 1, taskName: "Ghi âm công nghệ tháng 12", batchName: "Công nghệ tháng 12", domain: "Technology", startOffset: -4, reserve: 120,
    speakers: [
      [11, 100, 100], [12, 100, 92], [13, 100, 81, { text: 2 }], [14, 100, 74], [15, 100, 69, { text: 1 }],
      [16, 100, 63], [17, 100, 58], [18, 100, 31], [19, 100, 22], [20, 100, 40],
    ],
  });

  // Giai đoạn 2: các trường hợp của reviewer với 100 câu x 2 lượt. day = ngày thứ mấy của Kiểm duyệt (7 ngày)
  const reviewCase = (taskId, name, { day, done, reviewed, split = 0, ties = 0, recorded = 100, reviewers }) => ({
    ...go(recording({ taskId, taskName: name.includes(":") ? name : `100 câu: ${name}`, batchName: "Hội thoại hàng ngày", domain: "DailyLife", startOffset: -(6 + day), reserve: 20, reviewers, speakers: [[11, 50, 50, { audio: 3 }], [13, 50, recorded - 50, { audio: 2 }]] }), 2),
    reviewRatio: reviewed / recorded,
    reviewDemo: { done, split, ties },
  });
  const reviewCases = [
    reviewCase(21, "đúng tiến độ", { day: 3, done: [40, 38, 36], reviewed: 45 }),
    reviewCase(22, "2 người xong sớm, 1 chưa duyệt", { day: 3, done: [67, 67, 0], reviewed: 34 }),
    reviewCase(23, "1 reviewer duyệt chậm", { day: 4, done: [67, 52, 9], reviewed: 43 }),
    reviewCase(25, "AI hết token, cần lượt 3", { day: 6, done: [100, 92, 66], reviewed: 58, split: 100, ties: 100 }),
    reviewCase(26, "4 reviewer, 20 câu phân xử", { day: 5, done: [55, 55, 52, 50], reviewed: 92, split: 24, ties: 20, reviewers: [31, 32, 33, 34] }),
    reviewCase(27, "6 reviewer", { day: 3, done: [21, 20, 19, 18, 20, 17], reviewed: 45, reviewers: [31, 32, 33, 34, 35, 36] }),
    reviewCase(28, "speaker chỉ ghi được 80", { day: 6, done: [54, 53, 53], reviewed: 80, recorded: 80 }),
    reviewCase(29, "duyệt xong hết", { day: 5, done: [67, 67, 66], reviewed: 100 }),
  ];

  // Một reviewer duyệt không kịp, đi lần lượt qua Kiểm duyệt -> Ghi bù -> Dự phòng. Cùng số liệu, mỗi dòng là một thời điểm
  const late = (taskId, name, day) => reviewCase(taskId, `RV không kịp ${name}`, { day, done: [67, 67, 20], reviewed: 54 });
  const patchUp = (t) => ({ ...t, debts: t.debts.map((d) => ({ ...d, done: 18 })) }); // duyệt bù được 18 / 46
  const redoAll = (t, n) => ({ ...t, redos: t.redos.map((r) => ({ ...r, done: Math.min(n, r.items.length) })) });
  const toReserve = (taskId, name, day) => advance(redoAll(patchUp(go(late(taskId, name, day), 3)), 99), sentenceOf);
  const lateCases = [
    late(24, "(1): ngày cuối Kiểm duyệt", 7),
    redoAll(patchUp(go(late(30, "(2): duyệt bù ở Ghi bù", 10), 3)), 2),
    toReserve(31, "(3): giao người khác", 15),
    { ...toReserve(32, "(4): có người duyệt thay", 17), covers: [{ id: "rv-33-demo", fromId: 33, toId: 34, total: 28, done: 12 }] },
  ];

  // Giai đoạn 2
  const reviewing = {
    ...go(recording({
      taskId: 2, taskName: "Ghi âm giáo dục đợt 2", batchName: "Giáo dục tháng 12", domain: "Education", startOffset: -10, reserve: 60,
      speakers: [[12, 100, 97, { audio: 4, text: 2, removed: 1 }], [14, 100, 100, { audio: 6 }], [16, 100, 88, { audio: 5, text: 1 }], [18, 100, 99, { audio: 9, text: 1 }]],
    }), 2),
    reviewRatio: 0.62,
    reportDone: 2,
  };

  // Giai đoạn 2: có câu báo lỗi nhưng chưa giao cho reviewer nào
  const unassigned = {
    ...go(recording({
      taskId: 10, taskName: "Ghi âm mua sắm cuối năm", batchName: "Hội thoại hàng ngày", domain: "DailyLife", startOffset: -8, reserve: 50,
      speakers: [[11, 80, 78, { audio: 2, text: 2 }], [13, 80, 76, { audio: 3, text: 1, removed: 1 }], [15, 80, 80, { audio: 4 }]],
    }), 2),
    reviewRatio: 0.2,
    reportReviewerIds: [],
  };

  // Giai đoạn 3: vừa duyệt xong, chưa giao lại câu nào
  const redoing = go(recording({
    taskId: 3, taskName: "Ghi âm đời sống văn phòng", batchName: "Hội thoại hàng ngày", domain: "DailyLife", startOffset: -16, reserve: 45,
    speakers: [
      [11, 80, 80, { audio: 1 }], [13, 80, 77, { audio: 4, text: 2, removed: 1 }], [15, 80, 80, { audio: 7 }],
      [17, 80, 68, { audio: 3, text: 1 }], [19, 80, 52, { audio: 6, removed: 1 }],
    ],
  }), 3);
  // Đang ở ngày thứ 3 của phần ghi lại: vài người đã ghi lại được một phần
  const redoneBy = { 11: 1, 13: 5, 15: 7, 17: 2, 19: 0 };
  redoing.redos = redoing.redos.map((r) => ({ ...r, done: Math.min(r.items.length, redoneBy[r.fromId] ?? 0) }));

  // Giai đoạn 4: đã ghi bù một phần, còn câu thiếu người
  const retake = go(recording({
    taskId: 4, taskName: "Ghi âm du lịch tháng 11", batchName: "Du lịch tháng 11", domain: "Travel", startOffset: -23, reserve: 30,
    speakers: [[12, 60, 60, { audio: 2 }], [14, 60, 57, { audio: 3, text: 1 }], [18, 60, 55, { audio: 4 }], [20, 60, 44, { audio: 5, removed: 1 }]],
  }), 3);
  const doneBy = { 12: 2, 14: 6, 18: 6, 20: 3 };
  const reserveNow = advance({ ...retake, redos: retake.redos.map((r) => ({ ...r, done: Math.min(r.items.length, doneBy[r.fromId]) })) }, sentenceOf);

  const fresh = recording({ taskId: 5, taskName: "Ghi âm giáo dục đợt 3", batchName: "Giáo dục tháng 12", domain: "Education", startOffset: 0, reserve: 140, target: 500, reviewers: [] });

  const closedBase = recording({
    taskId: 6, taskName: "Ghi âm công nghệ tháng 11", batchName: "Công nghệ tháng 11", domain: "Technology", startOffset: -36, reserve: 0,
    speakers: [[11, 100, 100], [13, 100, 100], [15, 100, 100]],
  });
  const closed = { ...closedBase, stage: 5, closed: true, completedAt: addDays(stageRange(closedBase.schedule, 3).to, 0) };

  return [
    ...lateCases,
    ...reviewCases,
    unassigned,
    redoing,
    reserveNow,
    fresh,
    recordingNow,
    reviewing,
    // Câu đóng góp: giai đoạn 1 Đóng góp (speaker viết), giai đoạn 2 Kiểm duyệt (1 hoặc nhiều reviewer chia nhau)
    contribution({
      taskId: 7, taskName: "Câu về đời sống văn phòng", domain: "DailyLife", startOffset: -4, stage: 1,
      progress: { targetQty: 100, submitted: 46, reviewed: 0, done: 0 },
      assignees: [{ userId: 12, fullName: "Lê Thảo Vy", targetQty: 50, done: 28 }, { userId: 16, fullName: "Đỗ Ngọc Anh", targetQty: 50, done: 18 }],
      reviewers: [{ userId: 31, fullName: "Đặng Hoài Nam", targetQty: 100, done: 0 }],
    }),
    contribution({
      taskId: 9, taskName: "Câu về du lịch cuối năm", domain: "Travel", startOffset: -9, stage: 2,
      progress: { targetQty: 120, submitted: 112, reviewed: 70, done: 63 },
      assignees: [{ userId: 14, fullName: "Phạm Quốc Huy", targetQty: 60, done: 60 }, { userId: 18, fullName: "Bùi Gia Bảo", targetQty: 60, done: 52 }],
      reviewers: [{ userId: 32, fullName: "Ngô Bảo Châu", targetQty: 60, done: 40 }, { userId: 33, fullName: "Lý Thu Trang", targetQty: 60, done: 30 }],
    }),
    {
      taskId: 8, taskType: "Video", taskName: "Duyệt video hội thoại tháng 12", batchName: null, domain: "DailyLife", closed: false,
      startDate: addDays(today, -3), deadline: addDays(today, 11), status: "InProgress", progress: { targetQty: 2, done: 1, submitted: 1 }, assignees: [],
      videos: [
        { sourceVideoId: 201, title: "Podcast kể chuyện đi làm", sentenceCount: 84, durationSec: 980, reviewerId: 32, reviewerName: "Ngô Bảo Châu", status: "Approved" },
        { sourceVideoId: 202, title: "Review quán cà phê cuối tuần", sentenceCount: 47, durationSec: 611, reviewerId: 33, reviewerName: "Lý Thu Trang", status: "InReview" },
      ],
      reviewers: [{ userId: 32, fullName: "Ngô Bảo Châu", targetQty: 1, done: 1 }, { userId: 33, fullName: "Lý Thu Trang", targetQty: 1, done: 0 }],
    },
    closed,
  ];
}
