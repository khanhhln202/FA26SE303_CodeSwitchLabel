// Một nhiệm vụ đi qua nhiều giai đoạn, Speaker và Reviewer thay phiên nhau làm. Xong phần của mình chưa phải là xong nhiệm vụ:
//   doing   còn việc phải làm ở giai đoạn hiện tại
//   waiting đã xong (hoặc chưa tới) phần của mình, nhiệm vụ vẫn chạy và có thể gọi lại, ví dụ phải ghi bù
// Nhiệm vụ đã hoàn thành (closed) thì không hiện ở trang này
import { CONTRIB_STAGES, RECORD_STAGES } from "../TaskManagerTaskManagement/stageModel";

const VIDEO_STAGES = [{ key: 1, name: "Duyệt hội thoại" }];
export const stagesOf = (t) => ({ Contribution: CONTRIB_STAGES, Video: VIDEO_STAGES }[t.taskType] || RECORD_STAGES);

const REPORT = "Duyệt câu báo lỗi";
// Tên phần việc của từng vai trò theo giai đoạn. Không có tên = giai đoạn đó không tới lượt vai trò này
const WORK = {
  Speaker: { Recording: { 1: "Ghi âm", 3: "Ghi bù", 4: "Dự phòng" }, Contribution: { 1: "Đóng góp" }, Video: {} },
  Reviewer: { Recording: { 2: "Duyệt ghi âm", 3: "Duyệt lại ghi âm", 4: "Duyệt dự phòng" }, Contribution: { 2: "Duyệt đóng góp" }, Video: { 1: "Duyệt hội thoại" } },
};
export const WORKS = {
  Speaker: ["Ghi âm", "Ghi bù", "Dự phòng", "Đóng góp"],
  Reviewer: ["Duyệt ghi âm", "Duyệt lại ghi âm", "Duyệt dự phòng", REPORT, "Duyệt đóng góp", "Duyệt hội thoại"],
};
// Câu hiện ở cột Công việc hiện tại: [đang làm, đã làm xong, không có câu nào]
const SAY = {
  "Ghi âm": ["Đang ghi âm", "Đã ghi xong"],
  "Ghi bù": ["Đang ghi bù", "Đã ghi bù xong", "Không phải ghi bù"],
  "Dự phòng": ["Đang ghi dự phòng", "Đã ghi dự phòng xong", "Không nhận câu dự phòng"],
  "Đóng góp": ["Đang đóng góp", "Đã đóng góp xong"],
  "Duyệt ghi âm": ["Đang duyệt ghi âm", "Đã duyệt xong"],
  "Duyệt lại ghi âm": ["Đang duyệt lại", "Đã duyệt lại xong", "Chưa có câu cần duyệt lại"],
  "Duyệt dự phòng": ["Đang duyệt dự phòng", "Đã duyệt dự phòng xong", "Chưa có câu dự phòng cần duyệt"],
  [REPORT]: ["Đang duyệt câu báo lỗi", "Đã duyệt câu báo lỗi xong"],
  "Duyệt đóng góp": ["Đang duyệt đóng góp", "Đã duyệt xong"],
  "Duyệt hội thoại": ["Đang duyệt hội thoại", "Đã duyệt xong"],
};

function describe(role, t) {
  const works = WORK[role][t.taskType];
  const work = t.report ? REPORT : works[t.stage];
  if (work && t.done < t.target) return { ...t, state: "doing", work, text: SAY[work][0] };
  if (work) return { ...t, state: "waiting", text: (!t.target && SAY[work][2]) || SAY[work][1] };
  // Giai đoạn này là lượt của vai trò kia: nhắc lại việc gần nhất đã xong, chưa có thì là chưa tới lượt
  const last = works[t.stage - 1];
  return { ...t, state: "waiting", text: last ? SAY[last][1] : "Chưa tới lượt duyệt" };
}

export function summarize(role, person) {
  // Việc đang làm trước, trong mỗi nhóm hạn gần trước
  const tasks = person.tasks.filter((t) => !t.closed).map((t) => describe(role, t))
    .sort((a, b) => (a.state === "waiting") - (b.state === "waiting") || a.deadline.localeCompare(b.deadline));
  const count = (state) => tasks.filter((t) => t.state === state).length;
  return {
    ...person,
    tasks,
    doing: count("doing"),
    waiting: count("waiting"),
    rate: person.reviewedCount ? Math.round((person.approvedCount / person.reviewedCount) * 100) : null, // null = chưa có gì để tính
  };
}
export const isFree = (p) => !p.doing && !p.waiting;
export const isWaiting = (p) => !p.doing && p.waiting > 0;

// Rảnh, rồi người chỉ đang chờ, rồi người ít việc hơn. Bằng nhau thì theo tên (số 2 trước số 10)
export const byLoad = (a, b) => a.doing - b.doing || a.waiting - b.waiting || a.fullName.localeCompare(b.fullName, "vi", { numeric: true });
