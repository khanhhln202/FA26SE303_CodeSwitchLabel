// API điều phối nhiệm vụ theo giai đoạn (docs/task-coordination-api.md), dùng cho trang Quản lý nhiệm vụ.
import { httpClient } from "../utils/setting";
import { fetchAllPages } from "./warehouseService";

const get = async (url, params) => (await httpClient.get(url, { params })).data;
const post = async (url, body, params) => (await httpClient.post(url, body, { params })).data;
const put = async (url, body, params) => (await httpClient.put(url, body, { params })).data;

// Backend cho tối đa 200 câu mỗi lần đọc
const ITEM_PAGE = 200;
// Mã riêng cho từng thao tác để backend không ghi hai lần khi gửi lại
const requestId = () => `fe-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`;
const slim = { includeItems: false };

export const COORDINATION_KEYS = {
  all: ["manager-tasks"],
  list: ["manager-tasks", "list"],
  people: ["manager-tasks", "people"],
  coordination: (id) => ["manager-tasks", "coordination", id],
  videos: (id) => ["manager-tasks", "videos", id],
  recordings: (id) => ["manager-tasks", "recordings", id],
};

export const coordinationService = {
  // Gồm cả nhiệm vụ quá hạn: mặc định backend ẩn chúng với Task Manager
  getTasks: () => fetchAllPages((params) => get("/api/tasks", { ...params, includeOverdue: true })),
  getAssignableUsers: (taskType) => get("/api/tasks/assignable-users", { taskType }),
  getMinimumReviewers: () => get("/api/tasks/recording-review/minimum-reviewers"),

  // Tiến độ + toàn bộ câu của 1 nhiệm vụ gốc
  getCoordination: async (id) => {
    const url = `/api/tasks/${id}/coordination`;
    const first = await get(url, { page: 1, pageSize: ITEM_PAGE });
    const items = [...first.items];
    for (let page = 2; items.length < first.totalItems; page += 1) {
      const next = await get(url, { page, pageSize: ITEM_PAGE });
      if (!next.items.length) break;
      items.push(...next.items);
    }
    return { ...first, items };
  },

  assignReports: (id, users, proposalIds) => put(`/api/tasks/${id}/assignments`, {
    assignments: users.map((userId) => ({ userId })), proposalIds,
  }, slim),
  getReports: (id) => fetchAllPages((params) => get(`/api/tasks/${id}/reports`, { ...params, status: "pending" })),
  getRecordings: (taskId) => fetchAllPages((params) => get("/api/recordings", { ...params, taskId })),

  // Tối đa `count` câu còn sẵn sàng của 1 kho
  getAvailableScriptIds: async (waveId, count) => {
    const ids = [];
    for (let page = 1; ids.length < count; page += 1) {
      const data = await get(`/api/waves/${waveId}/scripts`, { page, pageSize: 100 });
      ids.push(...data.items.filter((s) => s.inventoryStatus === "Available" && s.status !== "PendingValidation").map((s) => s.scriptId));
      if (page >= (data.totalPages || 1)) break;
    }
    return ids.slice(0, count);
  },

  createRecording: (body) => post("/api/tasks/recording-review", body, slim),
  createContribution: (body) => post("/api/tasks/contribution-review", body, slim),
  createVideo: (body) => post("/api/tasks", body, slim),

  setAssignments: (id, body) => put(`/api/tasks/${id}/assignments`, body, slim),
  updateTask: async (id, body) => (await httpClient.patch(`/api/tasks/${id}`, body, { params: slim })).data,
  getTaskVideos: (id) => get(`/api/tasks/${id}/videos`),
  setTaskVideos: (id, videos) => put(`/api/tasks/${id}/videos`, { videos }),
  cancelTask: (id) => post(`/api/tasks/${id}/cancel`, null, slim),

  setRecordingSchedule: (id, body) => put(`/api/tasks/${id}/recording-schedule`, body),
  setContributionSchedule: (id, body) => put(`/api/tasks/${id}/contribution-schedule`, body),
  advance: (id, expectedStage, version) => post(`/api/tasks/${id}/advance`, { expectedStage, version, requestId: requestId() }),
  // kind: Reserve (ghi dự phòng) hoặc Supplement (đóng góp bổ sung)
  assignChild: (id, body) => post(`/api/tasks/${id}/children`, { ...body, requestId: requestId() }),
};
