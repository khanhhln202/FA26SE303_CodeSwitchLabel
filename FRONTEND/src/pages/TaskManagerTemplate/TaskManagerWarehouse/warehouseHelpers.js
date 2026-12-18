// Dùng chung cho danh sách kho câu và trang chi tiết đợt của Task Manager.

// Thứ tự trên thanh tồn kho: phần đã dùng bên trái, phần còn dùng được (sẵn sàng) ở cuối
export const STOCK_PARTS = [
  { key: "recorded", label: "Đã ghi xong", color: "#2E9E6B" },
  { key: "inTask", label: "Trong task", color: "#7FA7E6" },
  { key: "locked", label: "Bị khoá", color: "#E0A23B" },
  { key: "available", label: "Sẵn sàng", color: "#C9CCD3" },
];

export const fmt = (n) => Number(n || 0).toLocaleString("vi-VN");
export const totalOf = (counts) => STOCK_PARTS.reduce((sum, p) => sum + (counts[p.key] || 0), 0);
export const formatDate = (iso) => new Date(iso).toLocaleDateString("vi-VN", { day: "2-digit", month: "2-digit", year: "numeric" });
export const topicName = (code, topics = []) => topics.find((t) => t.code === code)?.name || code || "—";

// Đợt còn câu trong task hoặc câu bị khoá = đang ghi âm -> không gộp
export const isRecording = (row) => row.counts.inTask > 0 || row.counts.locked > 0;

// WaveListItemDto -> 1 dòng trong bảng
export const toWaveRow = (w, nameById = new Map()) => ({
  batchId: `wave-${w.waveId}`,
  kind: "wave",
  waveId: w.waveId,
  batchName: w.waveName,
  domain: w.domain,
  createdAt: w.createdAt,
  counts: { available: 0, inTask: 0, recorded: 0, locked: 0, ...(w.counts || {}) },
  mergedInto: w.mergedIntoWaveId ? nameById.get(w.mergedIntoWaveId) || `Đợt #${w.mergedIntoWaveId}` : null,
});

// DomainPoolDto -> 1 dòng trong bảng
export const toPoolRow = (p) => ({
  batchId: `free-${p.domain}`,
  kind: "free",
  batchName: `Kho tự do · ${p.domainName || p.domain}`,
  domain: p.domain,
  createdAt: null,
  counts: { available: p.availableCount || 0, inTask: 0, recorded: 0, locked: 0 },
  pending: p.pendingCount || 0,
});

// Trạng thái đợt suy ra từ số câu, không lưu riêng
export const waveStatus = (row) => {
  if (isRecording(row)) return { label: "Đang ghi âm", bg: "#15803D14", color: "#15803D" };
  if (row.mergedInto) return { label: "Đã gộp", bg: "#F0EEE6", color: "#6E7078" };
  if (totalOf(row.counts) === 0) return { label: "Chưa có câu", bg: "#F0EEE6", color: "#6E7078" };
  if (row.counts.available > 0) return { label: "Sẵn sàng", bg: "#E8F5EE", color: "#1F5C3F" };
  return { label: "Đã ghi âm xong", bg: "#F0EEE6", color: "#6E7078" };
};
