import { useEffect, useState } from "react";
import { Loader2 } from "lucide-react";
import { toast } from "sonner";
import { taskService } from "../../../services/taskService";
import { apiMessage } from "../../../services/warehouseService";
import SplitTaskDialog from "../../TaskManagerTemplate/TaskManagerReceivedTasks/SplitTaskDialog";
import VideoSplitDialog from "../../TaskManagerTemplate/TaskManagerReceivedTasks/VideoSplitDialog";
import { normalizeTaskVideos } from "./taskVideos";

/**
 * Admin chia việc cho speaker và reviewer, dùng chung hộp chia việc với Task Manager.
 * Ghi âm / Câu đóng góp: PUT /api/tasks/{id}/assignments với pairedReviewers (speaker và reviewer lưu cùng 1 giao dịch).
 * Video hội thoại: PUT /api/tasks/{id}/videos.
 */

const AI_REVIEWER_EMAIL = "ai-reviewer@codeswitchlabel.local";
const toPerson = (u) => ({ userId: Number(u.userId), fullName: u.fullName });
const toQuota = (p) => ({ userId: Number(p.userId), targetQty: Number(p.targetQty) });

async function loadPools(task) {
  const isVideo = task.taskType === "Video";
  const [speakers, reviewers, minimumReviewers, videos] = await Promise.all([
    isVideo ? [] : taskService.getAssignableUsers(task.taskType),
    taskService.getAssignableUsers("Review"),
    task.taskType === "Recording" ? taskService.getMinimumRecordingReviewers() : null,
    isVideo ? taskService.getTaskVideos(task.taskId) : [],
  ]);
  const people = reviewers.filter((u) => u.email?.toLowerCase() !== AI_REVIEWER_EMAIL);
  const nextVideos = normalizeTaskVideos(videos);
  // Số video reviewer đang giữ ở nhiệm vụ khác: trừ các video của chính nhiệm vụ này
  const workload = Object.fromEntries(
    people.map((u) => {
      const here = nextVideos.filter((v) => v.reviewerId === Number(u.userId) && v.status !== "Approved").length;
      return [u.userId, Math.max(0, (u.activeVideoCount || 0) - here)];
    })
  );
  return {
    // Loại Câu đóng góp API trả cả reviewer, nhưng bên viết câu chỉ nhận speaker
    speakers: speakers.filter((u) => u.role === "Speaker").map(toPerson),
    reviewers: people.map(toPerson),
    minimumReviewers: Number(minimumReviewers) || 3,
    videos: nextVideos,
    workload,
  };
}

export default function SplitWorkDialog({ task, topics, onClose, onSaved }) {
  const [pools, setPools] = useState(null);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    let cancelled = false;
    loadPools(task)
      .then((data) => !cancelled && setPools(data))
      .catch((err) => {
        if (cancelled) return;
        toast.error(apiMessage(err, "Không tải được danh sách người nhận việc."));
        onClose();
      });
    return () => {
      cancelled = true;
    };
    // Chỉ tải 1 lần khi mở hộp; trang cha tự làm mới 30 giây/lần không được làm mất phần đang chia
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [task.taskId]);

  const save = async (taskId, changes) => {
    if (saving) return;
    setSaving(true);
    try {
      if (task.taskType === "Video") {
        await taskService.setTaskVideos(
          taskId,
          changes.videos.map((v) => {
            const reviewerId = v.reviewerId != null ? Number(v.reviewerId) : null;
            return { sourceVideoId: Number(v.sourceVideoId), transcriptReviewerUserId: reviewerId, labelsReviewerUserId: reviewerId };
          })
        );
      } else {
        await taskService.setAssignments(taskId, {
          assignments: changes.assignees.map(toQuota),
          pairedReviewers: changes.reviewers.map(toQuota),
        });
      }
      toast.success("Đã chia việc.");
      onSaved();
    } catch (err) {
      toast.error(apiMessage(err, "Chia việc thất bại."));
      setSaving(false);
    }
  };

  if (!pools) {
    return (
      <div role="status" className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/40" onClick={onClose}>
        <p className="px-5 py-4 rounded-2xl bg-white dark:bg-[#1C1D22] type-ui text-[#6E7078] dark:text-gray-300 inline-flex items-center gap-2">
          <Loader2 className="w-4 h-4 animate-spin" /> Đang tải danh sách người nhận việc...
        </p>
      </div>
    );
  }

  const close = () => !saving && onClose();
  return task.taskType === "Video" ? (
    <VideoSplitDialog task={{ ...task, videos: pools.videos }} reviewersPool={pools.reviewers} workload={pools.workload} onClose={close} onSave={save} />
  ) : (
    <SplitTaskDialog
      task={task}
      speakersPool={pools.speakers}
      reviewersPool={pools.reviewers}
      minimumReviewers={pools.minimumReviewers}
      topics={topics}
      onClose={close}
      onSave={save}
    />
  );
}
