// Loại nhiệm vụ của Reviewer, suy từ taskType của GET /api/reviewer/tasks và /api/reviewer/progress:
// 'report' (câu báo lỗi) | 'contribution' (câu đóng góp) | 'video' (hội thoại) | 'recording' (ghi âm)
export function reviewTaskType(task) {
  const type = String(task.taskType || '').toLowerCase();
  if (type === 'report' || type === 'proposal') return 'report';
  if (type === 'contribution' || task.contributionTaskId != null) return 'contribution';
  return type === 'video' ? 'video' : 'recording';
}

// Trang làm việc của từng loại nhiệm vụ. Câu báo lỗi duyệt chung trang với câu đóng góp
const REVIEW_PAGE = { report: 'contribution', contribution: 'contribution', video: 'source-video', recording: 'recording' };
export const reviewTaskPath = (task) => `/reviewer/${REVIEW_PAGE[reviewTaskType(task)]}?taskId=${task.taskId}`;
