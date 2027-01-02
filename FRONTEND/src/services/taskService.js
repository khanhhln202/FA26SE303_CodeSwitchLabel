import axios from 'axios';

const API_BASE_URL = import.meta.env.VITE_API_BASE_URL || '';

// Client riêng cho màn hình quản lý. Interceptor 401 trong utils/setting.js chỉ áp dụng cho httpClient.
// Khi đổi khóa lưu phiên, kiểm tra cả hai nhánh bên dưới vì token được ưu tiên hơn accessToken.
const apiClient = axios.create({
  baseURL: API_BASE_URL,
  headers: {
    'Content-Type': 'application/json',
  },
});

apiClient.interceptors.request.use((config) => {
  const token = localStorage.getItem('token') || localStorage.getItem('accessToken');
  if (token) {
    config.headers.Authorization = `Bearer ${token}`;
  }
  return config;
});

export const taskService = {
  // Overview
  getOverview: async () => {
    const res = await apiClient.get('/api/task-manager/overview');
    return res.data;
  },

  // Admin Recording Batches (WavesController)
  getAdminRecordingBatches: async (params) => {
    const res = await apiClient.get('/api/admin/recording-batches', { params });
    return res.data;
  },

  getAdminRecordingBatchById: async (id) => {
    const res = await apiClient.get(`/api/admin/recording-batches/${id}`);
    return res.data;
  },

  getAdminRecordingBatchScripts: async (id, params) => {
    const res = await apiClient.get(`/api/admin/recording-batches/${id}/scripts`, { params });
    return res.data;
  },

  fillAdminRecordingBatch: async (id, count) => {
    const res = await apiClient.post(`/api/admin/recording-batches/${id}/fill`, null, { params: { count } });
    return res.data;
  },

  mergeAdminRecordingBatches: async (data) => {
    const res = await apiClient.post('/api/admin/recording-batches/merge', data);
    return res.data;
  },

  // Waves
  getWaves: async (params) => {
    const res = await apiClient.get('/api/waves', { params });
    return res.data;
  },

  getWaveById: async (id) => {
    const res = await apiClient.get(`/api/waves/${id}`);
    return res.data;
  },

  getAvailableScriptsCount: async (domain) => {
    const res = await apiClient.get('/api/waves/available-scripts', { params: { domain } });
    return res.data;
  },

  createWaveRecordingTask: async (waveId, task, autoFill = true) => {
    const res = await apiClient.post(`/api/waves/${Number(waveId)}/recording-task`, task, {
      params: { autoFill }
    });
    return res.data;
  },

  createWave: async (data) => {
    const payload = {
      ...data,
      ...(data?.assignedToUserId !== undefined
        ? { assignedToUserId: data.assignedToUserId ? Number(data.assignedToUserId) : null }
        : {})
    };
    const res = await apiClient.post('/api/waves', payload);
    return res.data;
  },

  importWaveScripts: async (file, domain, waveName, batchName) => {
    const form = new FormData();
    form.append('file', file);
    form.append('waveName', waveName);
    form.append('domain', domain);
    form.append('batchName', batchName);
    const res = await apiClient.post('/api/waves/import', form, {
      headers: { 'Content-Type': 'multipart/form-data' }
    });
    return res.data;
  },

  deleteTaskFromWave: async (waveId, taskId) => {
    const res = await apiClient.delete(`/api/waves/${waveId}/tasks/${taskId}`);
    return res.data;
  },

  updateWave: async (id, data) => {
    const res = await apiClient.patch(`/api/waves/${id}`, data);
    return res.data;
  },

  assignWave: async (id, assignedToUserId) => {
    const res = await apiClient.post(`/api/waves/${id}/assign`, {
      assignedToUserId: assignedToUserId ? Number(assignedToUserId) : null
    });
    return res.data;
  },

  deleteWave: async (id) => {
    const res = await apiClient.delete(`/api/waves/${id}`);
    return res.data;
  },

  detachTaskFromWave: async (waveIdOrTaskId, maybeTaskId) => {
    const targetTaskId = maybeTaskId !== undefined ? Number(maybeTaskId) : Number(waveIdOrTaskId);
    const res = await apiClient.patch(`/api/tasks/${targetTaskId}/wave`, {
      waveId: null
    });
    return res.data;
  },

  // Free Batches
  getFreeBatches: async (params) => {
    const res = await apiClient.get('/api/free-batches', { params });
    return res.data;
  },

  getFreeBatchScripts: async (id, params) => {
    const res = await apiClient.get(`/api/free-batches/${Number(id)}/scripts`, { params });
    return res.data;
  },

  getContributionPool: async (params) => {
    const res = await apiClient.get('/api/free-batches/contribution-pool', { params });
    return res.data;
  },

  getDomainPools: async () => {
    const res = await apiClient.get('/api/free-batches/domain-pools');
    return res.data;
  },

  getDomainPoolScripts: async (domain, params) => {
    const res = await apiClient.get(`/api/free-batches/domain-pools/${encodeURIComponent(domain)}/scripts`, { params });
    return res.data;
  },

  // Tasks
  getTasks: async (params) => {
    const res = await apiClient.get('/api/tasks', { params });
    return res.data;
  },

  getTaskById: async (id) => {
    const res = await apiClient.get(`/api/tasks/${id}`);
    return res.data;
  },

  getWarehouseVideos: async (params) => {
    const res = await apiClient.get('/api/task-manager/source-videos', { params });
    return res.data;
  },

  getWarehouseVideo: async (id) => {
    const res = await apiClient.get(`/api/task-manager/source-videos/${id}`);
    return res.data;
  },

  getWarehouseWaveScripts: async (id, params) => {
    const res = await apiClient.get(`/api/task-manager/waves/${id}/scripts`, { params });
    return res.data;
  },

  getTaskPools: async () => {
    const res = await apiClient.get('/api/free-batches/task-pools');
    return res.data;
  },

  getTaskPoolScripts: async (id, params) => {
    const res = await apiClient.get(`/api/free-batches/task-pools/${id}/scripts`, { params });
    return res.data;
  },

  createRecordingReview: async (data) => {
    const res = await apiClient.post('/api/tasks/recording-review?includeItems=false', data);
    return res.data;
  },

  createTask: async (data) => {
    const res = await apiClient.post('/api/tasks', data);
    return res.data;
  },

  getMinimumRecordingReviewers: async () => {
    const res = await apiClient.get('/api/tasks/recording-review/minimum-reviewers');
    return res.data;
  },

  updateTask: async (id, data) => {
    const res = await apiClient.patch(`/api/tasks/${id}`, data);
    return res.data;
  },

  // Nạp items/câu vào Task cho Speaker
  addTaskItems: async (id, data) => {
    let payload;
    if (data?.autoFill) {
      payload = {
        autoFill: {
          count: Number(data.quantity || data.count || data.autoFill?.count || 100),
          ...(data.domain || data.autoFill?.domain ? { domain: data.domain || data.autoFill?.domain } : {})
        }
      };
    } else {
      payload = data;
    }
    const res = await apiClient.post(`/api/tasks/${id}/items`, payload);
    return res.data;
  },

  // Nạp text items cho Reviewer (ScriptQueueController)
  addTextItems: async (id, data) => {
    const payload = {
      userId: Number(data.userId || data.assignedToUserId || 0),
      count: Number(data.quantity || data.count || 100)
    };
    const res = await apiClient.post(`/api/tasks/${id}/text-items`, payload);
    return res.data;
  },

  assignTask: async (id, userIds) => {
    const idsArray = Array.isArray(userIds) ? userIds.map(Number) : [Number(userIds)];
    const payload = {
      userIds: idsArray
    };
    const res = await apiClient.post(`/api/tasks/${id}/assign`, payload);
    return res.data;
  },

  // API lưu danh sách phân công kèm Quota/TargetQty từng user
  setAssignments: async (id, data) => {
    const payload = Array.isArray(data)
      ? { assignments: data }
      : {
          assignments: data?.assignments || [],
          ...(data?.proposalIds && { proposalIds: data.proposalIds }),
          ...(data?.recordingTaskId !== undefined ? { recordingTaskId: Number(data.recordingTaskId) } : {}),
          ...(data?.reviewers !== undefined ? { reviewers: data.reviewers } : {}),
          // Reviewer của nhiệm vụ duyệt ghép cặp, lưu cùng giao dịch với speaker
          ...(data?.pairedReviewers?.length ? { pairedReviewers: data.pairedReviewers } : {}),
        };
    const res = await apiClient.put(`/api/tasks/${id}/assignments`, payload);
    return res.data;
  },

  unassignTask: async (id, userId) => {
    const res = await apiClient.delete(`/api/tasks/${id}/assign/${Number(userId)}`);
    return res.data;
  },

  cancelTask: async (id) => {
    const res = await apiClient.post(`/api/tasks/${id}/cancel`);
    return res.data;
  },

  deleteTask: async (id) => {
    const res = await apiClient.delete(`/api/tasks/${id}`);
    return res.data;
  },

  attachTaskToWave: async (taskId, waveId) => {
    const res = await apiClient.patch(`/api/tasks/${Number(taskId)}/wave`, {
      waveId: Number(waveId)
    });
    return res.data;
  },

  getAssignableUsers: async (taskType) => {
    const res = await apiClient.get('/api/tasks/assignable-users', { params: { taskType } });
    return res.data;
  },

  // Video Tasks
  getAssignableVideos: async () => {
    const res = await apiClient.get('/api/tasks/assignable-videos');
    return res.data;
  },

  createVideoReviewTask: async (data) => {
    const res = await apiClient.post('/api/tasks', data);
    return res.data;
  },

  getTaskVideos: async (id) => {
    const res = await apiClient.get(`/api/tasks/${id}/videos`);
    return res.data;
  },

  setTaskVideos: async (id, videos) => {
    const payload = Array.isArray(videos) ? { videos } : videos;
    const res = await apiClient.put(`/api/tasks/${id}/videos`, payload);
    return res.data;
  },

  getUsers: async (params) => {
    const res = await apiClient.get('/api/users', { params });
    return res.data;
  }
};
