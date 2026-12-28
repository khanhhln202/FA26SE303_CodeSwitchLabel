// DỮ LIỆU MINH HOẠ cho trang "Nhân sự (mẫu)", không gọi API.
import { addDays, todayISO } from "../TaskManagerTaskManagement/stageModel";

// Mỗi nhiệm vụ đang ở một giai đoạn chung cho mọi người nhận nó. Số giai đoạn theo stageModel.js:
// Recording 1 Ghi âm, 2 Kiểm duyệt, 3 Ghi bù, 4 Dự phòng. Contribution 1 Đóng góp, 2 Kiểm duyệt. closed = cả nhiệm vụ đã xong.
// daysLeft: số ngày còn lại của giai đoạn hiện tại
const nv = (taskId, taskName, taskType, stage, daysLeft) => ({ taskId, taskName, taskType, stage, deadline: addDays(todayISO(), daysLeft), closed: false });
const xong = (taskId, taskName, taskType, stages) => ({ taskId, taskName, taskType, stage: stages + 1, deadline: "", closed: true });
const TASKS = Object.fromEntries([
  nv(11, "Ghi âm chủ đề giáo dục tháng 12", "Recording", 1, 3),
  nv(12, "Ghi âm công nghệ 001", "Recording", 3, 2),
  nv(13, "Ghi âm hàng ngày", "Recording", 2, 1),
  nv(14, "Đóng góp tháng 12 lần 1", "Contribution", 1, 9),
  nv(15, "Ghi âm về gia đình", "Recording", 3, 4),
  nv(16, "Ghi âm về giao thông", "Recording", 1, 6),
  nv(17, "Ghi âm về sức khoẻ", "Recording", 2, 5),
  nv(18, "Ghi âm về du lịch", "Recording", 4, 7),
  nv(19, "Ghi âm về thể thao", "Recording", 1, 10),
  nv(20, "Đóng góp tháng 11", "Contribution", 2, 3),
  xong(21, "Ghi âm về ẩm thực", "Recording", 4),
  xong(22, "Ghi âm đợt mẫu", "Recording", 4),
  nv(31, "Hội thoại đời thường", "Video", 1, 5),
].map((t) => [t.taskId, t]));

// Phần của một người trong nhiệm vụ: số đã làm / được giao ở lượt gần nhất của họ (0/0 = chưa tới lượt hoặc không có câu nào).
// report = Reviewer đang duyệt câu báo lỗi, việc này diễn ra ngay trong lúc Speaker còn ghi âm
const part = ([taskId, done, target, report = false]) => ({ ...TASKS[taskId], done, target, report });
// reviewedCount / approvedCount: tên trường theo GET /api/tasks/assignable-users.
// Speaker: số bản ghi đã được duyệt xong / số bản đạt. Reviewer: số lượt đã duyệt / số lượt chọn "Duyệt"
// (API này chỉ tính tỉ lệ cho Speaker, phần của Reviewer cần nguồn khác khi làm trang thật).
const person = (userId, fullName, [reviewedCount, approvedCount], ...parts) => ({ userId, fullName, reviewedCount, approvedCount, tasks: parts.map(part) });

export const PEOPLE = {
  Speaker: [
    // Người nhận nhiều nhiệm vụ, để xem giao diện khi danh sách dài
    person(1, "Người đọc số 1", [240, 221], [11, 18, 50], [15, 1, 4], [12, 2, 6], [16, 10, 30], [19, 0, 25], [14, 5, 20], [18, 0, 5], [13, 40, 40], [17, 20, 20], [21, 30, 30], [22, 5, 5]),
    person(2, "Người đọc số 2", [180, 171], [13, 40, 40]),
    person(3, "Người đọc số 3", [64, 41], [16, 4, 50], [14, 5, 20]),
    person(4, "Người đọc số 4", [0, 0], [18, 0, 8]),
    person(5, "Người đọc số 5", [120, 108], [13, 40, 40], [21, 20, 20]),
    person(6, "Người đọc số 6", [95, 83], [21, 25, 25]),
    person(7, "Người đọc số 7", [0, 0]),
    person(8, "Người đọc số 8", [60, 56], [11, 22, 50]),
    person(9, "Người đọc số 9", [73, 64], [12, 6, 6], [16, 12, 30]),
    person(10, "Người đọc số 10", [86, 72], [15, 0, 0]),
    person(11, "Người đọc số 11", [99, 80], [17, 20, 20], [19, 3, 25], [14, 20, 20]),
    person(12, "Người đọc số 12", [112, 105], [14, 8, 20]),
    person(13, "Người đọc số 13", [125, 113], [11, 50, 50]),
    person(14, "Người đọc số 14", [138, 121], [12, 1, 3], [13, 40, 40]),
    person(15, "Người đọc số 15", [151, 146], [19, 9, 25], [16, 30, 30]),
    person(16, "Người đọc số 16", [164, 154], [20, 10, 10], [18, 2, 4]),
  ],
  Reviewer: [
    person(101, "Người kiểm duyệt số 1", [310, 257], [13, 12, 60], [20, 0, 20]),
    person(102, "Người kiểm duyệt số 2", [142, 131], [17, 5, 40], [12, 1, 6], [11, 0, 6, true]),
    person(103, "Người kiểm duyệt số 3", [205, 160], [13, 45, 50], [31, 1, 3]),
    person(104, "Người kiểm duyệt số 4", [0, 0]),
    person(105, "Người kiểm duyệt số 5", [60, 56], [16, 0, 0]),
    person(106, "Người kiểm duyệt số 6", [73, 64], [15, 2, 4], [14, 0, 0]),
    person(107, "Người kiểm duyệt số 7", [86, 72], [18, 1, 5]),
    person(108, "Người kiểm duyệt số 8", [99, 80], [12, 4, 4]),
    person(109, "Người kiểm duyệt số 9", [112, 105], [17, 40, 40], [13, 3, 50]),
    person(110, "Người kiểm duyệt số 10", [125, 113], [20, 20, 20]),
    person(111, "Người kiểm duyệt số 11", [138, 121], [31, 0, 4], [19, 0, 0]),
    person(112, "Người kiểm duyệt số 12", [151, 146], [18, 5, 5], [15, 0, 3], [13, 60, 60]),
  ],
};
