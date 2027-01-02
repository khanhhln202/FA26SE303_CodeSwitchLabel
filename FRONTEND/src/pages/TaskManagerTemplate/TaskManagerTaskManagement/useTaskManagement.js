// Dữ liệu và thao tác API của trang Quản lý nhiệm vụ
import { useState } from "react";
import { useMutation, useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { getTopicsApi } from "../../../services/configApi";
import { COORDINATION_KEYS as KEYS, coordinationService as api } from "../../../services/coordinationService";
import { WAREHOUSE_KEYS, apiMessage } from "../../../services/warehouseService";
import { normalizeTaskVideos } from "../../AdminTemplate/AdminAssignTasks/taskVideos";
import { buildTask, countPairs, endOfDay, needsRecordings, rootTasks } from "./stageModel";

const POLL = 30_000; // backend tự chuyển giai đoạn mỗi 30 giây
const SLOW_POLL = 120_000;
const AI_REVIEWER = "ai-reviewer@codeswitchlabel.local"; // hệ thống tự dùng, không giao tay được

const toPerson = (u) => ({ userId: Number(u.userId), fullName: u.fullName, passRate: u.approvalRatePct ?? null, activeVideos: u.activeVideoCount || 0 });
async function loadPeople() {
  const [speakers, reviewers, minimumReviewers] = await Promise.all([
    api.getAssignableUsers("Recording"), // đã xếp người đạt cao lên trước
    api.getAssignableUsers("Review"),
    api.getMinimumReviewers(),
  ]);
  return {
    speakers: speakers.map(toPerson),
    reviewers: reviewers.filter((u) => u.email?.toLowerCase() !== AI_REVIEWER).map(toPerson),
    minimumReviewers: Number(minimumReviewers),
  };
}

export function useTaskData(openId) {
  const list = useQuery({ queryKey: KEYS.list, queryFn: api.getTasks, refetchInterval: POLL, staleTime: 0 });
  const people = useQuery({ queryKey: KEYS.people, queryFn: loadPeople });
  const topics = useQuery({ queryKey: WAREHOUSE_KEYS.topics, queryFn: getTopicsApi });

  const roots = rootTasks(list.data || []);
  // Nhiệm vụ đang chạy: đọc hết để biết "Cần xử lý". Nhiệm vụ đã xong: chỉ đọc khi mở ra xem
  const wanted = roots.filter((r) => r.status === "InProgress" || r.taskId === openId);
  const stagedRows = wanted.filter((r) => r.stage);
  const videoRows = wanted.filter((r) => r.taskType === "Video");
  const every = (id) => (id === openId ? POLL : SLOW_POLL);
  const coords = useQueries({
    queries: stagedRows.map((r) => ({ queryKey: KEYS.coordination(r.taskId), queryFn: () => api.getCoordination(r.taskId), refetchInterval: every(r.taskId) })),
  });
  const videos = useQueries({
    queries: videoRows.map((r) => ({ queryKey: KEYS.videos(r.taskId), queryFn: async () => normalizeTaskVideos(await api.getTaskVideos(r.taskId)), refetchInterval: every(r.taskId) })),
  });
  const details = new Map([...stagedRows.map((r, i) => [r.taskId, coords[i]]), ...videoRows.map((r, i) => [r.taskId, videos[i]])]);

  const tasks = roots.map((row) => {
    const detail = details.get(row.taskId);
    const isVideo = row.taskType === "Video";
    return {
      ...buildTask(row, isVideo ? null : detail?.data, isVideo ? detail?.data : undefined),
      detailPending: Boolean(detail?.isPending),
      detailError: detail?.isError && !detail.data ? apiMessage(detail.error, "Không tải được tiến độ của nhiệm vụ này.") : "",
      retryDetail: detail?.refetch,
    };
  });
  return { list, tasks, people, topics: topics.data || [] };
}

// Số câu từng speaker đã ghi trong giai đoạn Ghi âm; chỉ đọc danh sách bản ghi khi không suy ra được từ số tổng
export function useStage1Recordings(task) {
  const enabled = needsRecordings(task);
  const { data, isError } = useQuery({
    queryKey: KEYS.recordings(task.taskId),
    queryFn: async () => countPairs(await api.getRecordings(task.taskId)),
    enabled,
  });
  return { bySpeaker: data, failed: enabled && isError && !data };
}

// Chạy 1 thao tác ghi: khoá nút khi đang gửi, báo kết quả, luôn đọc lại dữ liệu (kể cả khi lỗi vì trạng thái có thể đã đổi)
export function useTaskAction() {
  const client = useQueryClient();
  const refresh = () => client.invalidateQueries({ queryKey: KEYS.all });
  const mutation = useMutation({ mutationFn: (work) => work() });
  const [running, setRunning] = useState(false);
  const run = async (work, success, fallback) => {
    if (running) return null;
    setRunning(true);
    try {
      const result = (await mutation.mutateAsync(work)) ?? true;
      toast.success(typeof success === "function" ? success(result) : success);
      await refresh();
      return result;
    } catch (err) {
      const conflict = err?.response?.status === 409;
      toast.error(err?.response ? apiMessage(err, fallback) : fallback, conflict ? { description: "Đã tải lại dữ liệu mới nhất." } : undefined);
      await refresh();
      return null;
    } finally {
      setRunning(false);
    }
  };
  return { run, busy: running };
}

/* ---------- Tạo nhiệm vụ: trả về mã nhiệm vụ gốc ---------- */
export async function createTask(form, managerId, topics) {
  const { type, name, target, spare, start } = form;
  const reviewName = `Duyệt · ${name}`;
  if (type === "Video") {
    const created = await api.createVideo({
      taskType: "Video", waveId: null, warehouseVideoOnly: true, managerId, description: name, videoIds: form.videoIds,
      targetQty: form.videoIds.length, domain: topics[0]?.code || "DailyLife", startDate: start, deadline: endOfDay(form.end),
    });
    return created.summary.taskId;
  }
  const deadline = endOfDay(form.lastDay);
  const common = { managerId, startDate: start, deadline };
  if (type === "Contribution") {
    const created = await api.createContribution({
      days: form.days,
      contribution: { ...common, taskType: "Contribution", waveId: null, createWaveFromTaskName: true, domain: form.topic, description: name, targetQty: target },
      review: { ...common, taskType: "Review", waveId: null, domain: form.topic, description: reviewName, targetQty: target },
    });
    return created.contribution.summary.taskId;
  }
  const { waveId, domain } = form.wave;
  // Có câu dự trữ thì phải tự chọn câu, không thì để backend lấy đủ chỉ tiêu từ kho
  const ids = spare ? await api.getAvailableScriptIds(waveId, target + spare) : [];
  const chosen = ids.length > target ? { scriptIds: ids.slice(0, target) } : {};
  const created = await api.createRecording({
    days: form.days,
    recording: { ...common, taskType: "Recording", waveId, warehouseWaveOnly: true, domain, description: name, targetQty: target, ...chosen },
    review: { ...common, taskType: "Review", waveId, domain, description: reviewName, targetQty: target * 2 }, // mỗi câu 2 bản ghi
    ...(ids.length > target ? { reserveScriptIds: ids.slice(target) } : {}),
  });
  return created.recording.summary.taskId;
}
