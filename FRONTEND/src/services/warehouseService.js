// API cho 3 trang của Task Manager: Kho câu, Video hội thoại, Điều phối nhiệm vụ.
import { httpClient } from "../utils/setting";

// Backend giới hạn mỗi trang tối đa 100 dòng
const MAX_PAGE_SIZE = 100;
const PARALLEL = 4;

// Lấy đủ mọi trang của 1 danh sách (PagedResult: items, total, totalPages)
export async function fetchAllPages(fetchPage) {
  const first = await fetchPage({ page: 1, pageSize: MAX_PAGE_SIZE });
  const items = [...(first?.items || [])];
  const totalPages = Number(first?.totalPages) || 1;
  for (let start = 2; start <= totalPages; start += PARALLEL) {
    const pages = [];
    for (let p = start; p < start + PARALLEL && p <= totalPages; p += 1) pages.push(p);
    const results = await Promise.all(pages.map((page) => fetchPage({ page, pageSize: MAX_PAGE_SIZE })));
    results.forEach((r) => items.push(...(r?.items || [])));
  }
  return items;
}

const get = async (url, params) => (await httpClient.get(url, { params })).data;
const post = async (url, body, config) => (await httpClient.post(url, body, config)).data;

export const warehouseService = {
  // Kho câu
  getAllWaves: () => fetchAllPages((params) => get("/api/waves", params)),
  getDomainPools: () => get("/api/free-batches/domain-pools"),
  getWaveScripts: (waveId, params) => get(`/api/waves/${waveId}/scripts`, params),
  getAllWaveScripts: (waveId) => fetchAllPages((params) => get(`/api/waves/${waveId}/scripts`, params)),
  // { waveName, domain, count }
  createWaveFromDomainPool: (body) => post("/api/waves/from-domain-pool", body),
  // { waveName, domain, waveIds, includeDomainPool }
  mergeWaves: (body) => post("/api/waves/merge", { batchIds: [], ...body }),
  // Trả { wave, importJob }; câu được nhập nền, theo dõi bằng getImportJob
  importWave: ({ file, waveName, domain }) => {
    const form = new FormData();
    form.append("file", file);
    form.append("waveName", waveName);
    form.append("domain", domain);
    form.append("batchName", waveName);
    return post("/api/waves/import", form, { headers: { "Content-Type": "multipart/form-data" } });
  },
  // 20 lần nhập gần nhất của người đang đăng nhập
  getImportJobs: () => get("/api/scripts/import/jobs"),
  // Trả { job, result }; result.skipped là từng câu bị bỏ qua kèm lý do
  getImportJob: (jobId) => get(`/api/scripts/import/jobs/${jobId}`),

  // Bản ghi của 1 câu
  getScriptRecordings: async (scriptId) => (await get("/api/recordings", { scriptId, page: 1, pageSize: 20 }))?.items || [],
  getAudioUrl: (recordingId) => get(`/api/recordings/${recordingId}/audio-url`),

  // Video hội thoại
  getAllVideos: () => fetchAllPages((params) => get("/api/task-manager/source-videos", params)),
  getAssignableVideos: () => fetchAllPages((params) => get("/api/task-manager/source-videos", { ...params, assignableOnly: true })),
  getVideo: (id) => get(`/api/task-manager/source-videos/${id}`),
  // Chỉ người gửi video mới xem được link âm thanh
  getVideoAudioUrl: async (id) => (await get(`/api/source-videos/${id}`))?.audioUrl || null,
  submitVideo: (youtubeUrl) => post("/api/source-videos", { youtubeUrl }),

  // Nhiệm vụ
  getAllTasks: () => fetchAllPages((params) => get("/api/tasks", params)),
  createTask: (body) => post("/api/tasks?includeItems=false", body),
};

// Khoá cache của TanStack Query
export const WAREHOUSE_KEYS = {
  all: ["manager-warehouse"],
  waves: ["manager-warehouse", "waves"],
  pools: ["manager-warehouse", "domain-pools"],
  topics: ["manager-warehouse", "topics"],
  scripts: (waveId) => ["manager-warehouse", "scripts", String(waveId)],
  videos: ["manager-videos"],
};

export const apiMessage = (err, fallback) => {
  const data = err?.response?.data;
  const fieldError = data?.errors && Object.values(data.errors).flat()[0];
  return fieldError || data?.detail || data?.title || fallback;
};
