import { httpClient } from "../utils/setting";

export const adminService = {
  queueExport: async (kind, recordingIds = []) =>
    (await httpClient.post("/api/admin/jobs", { kind, recordingIds })).data,
  exportJobs: async (kind) =>
    (await httpClient.get("/api/admin/jobs", { params: { kind } })).data,
  downloadJob: async (id) =>
    (await httpClient.get("/api/admin/jobs/" + id + "/download", { responseType: "blob" })).data,
  getLlmUsage: async (signal) => {
    const res = await httpClient.get("/api/llm/usage", { signal });
    return res.data;
  },
  // 1. Dashboard & Thống kê
  getDashboardStats: async () => {
    const res = await httpClient.get("/api/admin/dashboard");
    return res.data;
  },
  getRejectionStats: async () => {
    const res = await httpClient.get("/api/admin/statistics/rejection-reasons");
    return res.data;
  },

  // 2. Quản lý Users
  getUsers: async (params) => {
    const res = await httpClient.get("/api/users", { params });
    return res.data;
  },
  createUser: async (data) => {
    const res = await httpClient.post("/api/users", data);
    return res.data;
  },
  lockUser: async (id) => {
    const res = await httpClient.post(`/api/users/${id}/lock`);
    return res.data;
  },
  unlockUser: async (id) => {
    const res = await httpClient.post(`/api/users/${id}/unlock`);
    return res.data;
  },
  downloadUserConsentDocument: async (userId) => {
    const res = await httpClient.get(`/api/admin/users/${userId}/consent/document`, {
      responseType: "blob"
    });
    return res;
  },

  // 3. Cấu hình Hệ thống (System Config)
  getTextConfig: async (key) => {
    const res = await httpClient.get(`/api/config/${encodeURIComponent(key)}`);
    return res.data;
  },
  updateTextConfig: async (key, value) => {
    const res = await httpClient.put(`/api/admin/config/${encodeURIComponent(key)}`, {
      value: String(value)
    });
    return res.data;
  },

  // 4. Quản lý Chủ đề (Topics)
  getTopics: async () => {
    const res = await httpClient.get("/api/config/topics");
    return res.data;
  },
  createTopic: async (name) => {
    const res = await httpClient.post("/api/admin/domains", { name });
    return res.data;
  },
  updateTopic: async (code, name) => {
    const res = await httpClient.put(`/api/admin/domains/${encodeURIComponent(code)}`, { name });
    return res.data;
  },
  deleteTopic: async (code) => {
    const res = await httpClient.delete(`/api/admin/domains/${encodeURIComponent(code)}`);
    return res.data;
  },

  // 5. Quản lý Scripts (Văn bản)
  importWaveScripts: async (file, domain, waveName, batchName) => {
    const formData = new FormData();
    formData.append("file", file);
    formData.append("domain", domain);
    formData.append("waveName", waveName);
    formData.append("batchName", batchName);
    const res = await httpClient.post("/api/waves/import", formData, {
      headers: {
        "Content-Type": "multipart/form-data"
      }
    });
    return res.data;
  },
  importScripts: async (file, domain, batchName, waveId, bufferQty) => {
    const formData = new FormData();
    formData.append("file", file);
    if (domain) {
      formData.append("domain", domain);
    }
    if (batchName) {
      formData.append("batchName", batchName);
    }
    if (waveId !== undefined && waveId !== null) {
      formData.append("waveId", String(waveId));
    }
    if (bufferQty !== undefined && bufferQty !== null) {
      formData.append("bufferQty", String(bufferQty));
    }
    const res = await httpClient.post("/api/scripts/import/jobs", formData, {
      headers: {
        "Content-Type": "multipart/form-data"
      }
    });
    return res.data;
  },
  getScriptImportJobs: async () => {
    const res = await httpClient.get("/api/scripts/import/jobs");
    return res.data;
  },
  getScriptImportJob: async (jobId) => {
    const res = await httpClient.get(`/api/scripts/import/jobs/${jobId}`);
    return res.data;
  },
  getImportBatches: async (params) => {
    const res = await httpClient.get("/api/scripts/import/batches", { params });
    return res.data;
  },
  getImportBatchDetail: async (batchId) => {
    const res = await httpClient.get(`/api/scripts/import/batches/${batchId}`);
    return res.data;
  },
  getImportBatchScripts: async (batchId, params) => {
    const res = await httpClient.get(`/api/scripts/import/batches/${batchId}/scripts`, { params });
    return res.data;
  },
  mergeImportBatches: async (data) => {
    const res = await httpClient.post("/api/scripts/import/batches/merge", data);
    return res.data;
  },
  getTexts: async (params) => {
    const res = await httpClient.get("/api/scripts", { params });
    return res.data;
  },
  createText: async (data) => {
    const res = await httpClient.post("/api/scripts", data);
    return res.data;
  },
  updatePendingScript: async (id, data) => {
    const res = await httpClient.put(`/api/scripts/${id}`, data);
    return res.data;
  },
  reviewScript: async (id, data) => {
    const res = await httpClient.post(`/api/scripts/${id}/review`, data);
    return res.data;
  },
  deleteText: async (id) => {
    const res = await httpClient.delete(`/api/scripts/${id}`);
    return res.data;
  },

  // 6. Quản lý Recordings (Bản thu)
  getRecordings: async (params) => {
    const res = await httpClient.get("/api/recordings", { params });
    return res.data;
  },
  // Cặp bản ghi cho Admin: trạng thái cặp do BE chốt (GET /api/admin/recordings)
  recordingSummary: async () => (await httpClient.get("/api/admin/recordings/summary")).data,
  recordingFilters: async () => (await httpClient.get("/api/admin/recordings/filters")).data,
  getAdminRecordingPairs: async (params) => {
    const res = await httpClient.get("/api/admin/recordings", { params });
    return res.data;
  },
  getAudioUrl: async (id) => {
    const res = await httpClient.get(`/api/recordings/${id}/audio-url`);
    return res.data;
  },
  getRecordingReviews: async (id) => {
    const res = await httpClient.get(`/api/recordings/${id}/reviews`);
    return res.data;
  },

  // 7. Quản lý Datasets theo DatasetsController chuẩn BE
  getDatasets: async (params) => {
    const res = await httpClient.get("/api/datasets", { params });
    return res.data;
  },
  getDatasetDetail: async (id) => {
    const res = await httpClient.get(`/api/datasets/${id}`);
    return res.data;
  },
  createDataset: async (data) => {
    const res = await httpClient.post("/api/datasets", data);
    return res.data;
  },
  releaseDataset: async (id, data = { fileFormat: 1 }) => {
    const res = await httpClient.post(`/api/datasets/${id}/release`, data);
    return res.data;
  },
  archiveDataset: async (id) => {
    const res = await httpClient.post(`/api/datasets/${id}/archive`);
    return res.data;
  },
  deleteDataset: async (id) => {
    // Gọi DELETE /api/datasets/{id} để xóa dataset nháp
    const res = await httpClient.delete(`/api/datasets/${id}`);
    return res.data;
  },
  exportDatasetBySpeakers: async (data = {}) => {
    // Gọi POST /api/datasets/export để xuất dữ liệu ZIP theo Speaker/Wave
    const res = await httpClient.post("/api/datasets/export", data, {
      responseType: "blob"
    });
    return res.data;
  },
  exportDatasetZip: async (datasetId) => {
    let targetId = datasetId;

    if (!targetId) {
      const listRes = await httpClient.get("/api/datasets?pageSize=1");
      const items = listRes.data?.items || listRes.data || [];
      if (items.length > 0) {
        targetId = items[0].datasetId || items[0].id;
      }
    }

    if (!targetId) {
      throw new Error("Chưa có Dataset nào được khởi tạo hoặc phát hành trên hệ thống!");
    }

    // Đã bổ sung params includeAudio và includeRecordings để BE đóng gói cả thư mục âm thanh vào .ZIP
    const res = await httpClient.get(`/api/datasets/${targetId}/download`, {
      params: { 
        includeAudio: true,
        includeRecordings: true
      },
      responseType: "blob"
    });
    return res.data;
  },

  // 8. Quản lý Nguồn Video YouTube (Source Corpus)
  submitSourceVideo: async (youtubeUrl) => {
    const res = await httpClient.post("/api/source-videos", { youtubeUrl });
    return res.data;
  },
  getAdminSourceVideos: async (params) => {
    const res = await httpClient.get("/api/admin/source-videos", { params });
    return res.data;
  },
  getSourceVideo: async (id) => {
    const res = await httpClient.get("/api/source-videos/" + id);
    return res.data;
  },
  retrySourceVideo: async (id) => {
    const res = await httpClient.post(`/api/admin/source-videos/${id}/retry`);
    return res.data;
  },
  exportSourceCorpus: async () => {
    const res = await httpClient.get("/api/admin/source-corpus/export", {
      responseType: "blob",
      timeout: 300000
    });
    return res;
  },
  exportSourceVideo: async (id) => {
    const res = await httpClient.get(`/api/admin/source-videos/${id}/export`, {
      responseType: "blob",
      timeout: 300000
    });
    return res;
  }
};
