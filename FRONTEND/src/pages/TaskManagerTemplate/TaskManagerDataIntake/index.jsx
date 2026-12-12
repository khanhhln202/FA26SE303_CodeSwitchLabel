import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { toast } from "sonner";
import { getTopicsApi } from "../../../services/configApi";
import StatusChip from "../../AdminTemplate/AdminSourceVideos/StatusChip";
import RecordingPackageForm from "./RecordingPackageForm";
import { taskService } from "../../../services/taskService";

const dateInputValue = (value) => `${value.getFullYear()}-${String(value.getMonth() + 1).padStart(2, "0")}-${String(value.getDate()).padStart(2, "0")}`;
const today = () => dateInputValue(new Date());
const plusWeek = () => dateInputValue(new Date(Date.now() + 7 * 86400000));
const fieldClass = "w-full rounded-xl border border-[#E5E2D8] bg-white px-3 py-2.5 text-sm text-[#16171C] outline-none focus:border-[#5B7F61]";

export default function TaskManagerDataIntake() {
  const [topics, setTopics] = useState([]);
  const [reviewers, setReviewers] = useState([]);
  const [topic, setTopic] = useState("");
  const [file, setFile] = useState(null);
  const [waveName, setWaveName] = useState("");
  const [batchName, setBatchName] = useState("");
  const [videoIds, setVideoIds] = useState([]);
  const [reviewerByVideo, setReviewerByVideo] = useState({});
  const [videoPage, setVideoPage] = useState(1);
  const [detail, setDetail] = useState(null);
  const [readyOnly, setReadyOnly] = useState(false);
  const allAssigned = videoIds.length > 0 && videoIds.every((id) => reviewerByVideo[id]);
  const [taskName, setTaskName] = useState("Duyệt video nguồn");
  const [deadline, setDeadline] = useState(plusWeek());
  const [busy, setBusy] = useState("");
  const [lastImport, setLastImport] = useState(null);
  const fileInput = useRef(null);

  const videoQuery = useQuery({
    queryKey: ["manager-warehouse-videos", videoPage, readyOnly],
    queryFn: () => taskService.getWarehouseVideos({ page: videoPage, assignableOnly: readyOnly }),
  });
  const videos = videoQuery.data?.items ?? [];
  const refreshVideoOptions = () => videoQuery.refetch();

  useEffect(() => {
    let active = true;
    Promise.all([getTopicsApi(), taskService.getAssignableUsers("Video")])
      .then(([topicRows, reviewerRows]) => {
        if (!active) return;
        const activeTopics = (topicRows || []).filter((item) => item.isActive !== false);
        setTopics(activeTopics);
        setTopic(activeTopics[0]?.code || "");
        setReviewers(reviewerRows || []);
      })
      .catch((error) => {
        if (active) toast.error(error.message || "Không tải được dữ liệu điều phối.");
      });
    return () => { active = false; };
  }, []);

  const importTexts = async (event) => {
    event.preventDefault();
    if (!file || !topic || !waveName.trim()) return;
    setBusy("texts");
    try {
      const result = await taskService.importWaveScripts(file, topic, waveName.trim(), batchName.trim() || file.name);
      setLastImport(result);
      setFile(null);
      if (fileInput.current) fileInput.current.value = "";
      toast.success("Đã nhận file; hệ thống đang xử lý lô nhập.");
    } catch (error) {
      toast.error(error.response?.data?.title || error.message || "Không nhập được dữ liệu.");
    } finally {
      setBusy("");
    }
  };

  const toggle = (values, setValues, value) => {
    setValues(values.includes(value) ? values.filter((item) => item !== value) : [...values, value]);
  };

  const assignVideos = async (event) => {
    event.preventDefault();
    if (!allAssigned || !deadline) return;
    setBusy("assign");
    try {
      const result = await taskService.createVideoReviewTask({
        taskType: "Video",
        domain: topic || topics[0]?.code || "ItTechnology",
        description: taskName.trim() || "Duyệt video nguồn",
        targetQty: videoIds.length,
        videoAssignments: videoIds.map((sourceVideoId) => ({
          sourceVideoId,
          reviewerUserId: Number(reviewerByVideo[sourceVideoId]),
        })),
        startDate: today(),
        deadline: `${deadline}T23:59:59+07:00`,
      });
      toast.success(`Đã giao task video #${result.summary?.taskId ?? result.taskId} cho Reviewer.`);
      setVideoIds([]);
      setReviewerByVideo({});
      await refreshVideoOptions();
    } catch (error) {
      toast.error(error.response?.data?.title || error.message || "Không tạo được task video.");
      setVideoIds([]);
      setReviewerByVideo({});
      await refreshVideoOptions();
    } finally {
      setBusy("");
    }
  };

  return (
    <div className="mx-auto max-w-6xl space-y-6">
      <header>
        <p className="type-section text-[#16171C]">Kho dữ liệu và phân công</p>
        <p className="type-meta mt-1 text-[#6E7078]">Chọn gói câu để giao thu âm và duyệt bản thu, hoặc giao video hội thoại cho Reviewer.</p>
      </header>

      <section className="rounded-2xl border border-[#E5E2D8] bg-white p-5 sm:p-6">
        <h2 className="type-card-title text-[#16171C]">Nhập lô câu</h2>
        <form onSubmit={importTexts} className="mt-4 grid gap-4 md:grid-cols-2">
          <label className="text-sm text-[#4A4C53]">Tên kho
            <input className={`${fieldClass} mt-1`} required value={waveName} onChange={(e) => setWaveName(e.target.value)} placeholder="Ví dụ: Bộ dữ liệu hội thoại tháng 12" />
          </label>
          <label className="text-sm text-[#4A4C53]">Chủ đề
            <select className={`${fieldClass} mt-1`} required value={topic} onChange={(e) => setTopic(e.target.value)}>
              {topics.map((item) => <option key={item.code} value={item.code}>{item.name}</option>)}
            </select>
          </label>
          <label className="text-sm text-[#4A4C53]">Tên lô nhập
            <input className={`${fieldClass} mt-1`} value={batchName} onChange={(e) => setBatchName(e.target.value)} placeholder="Có thể để trống để dùng tên file" />
          </label>
          <label className="text-sm text-[#4A4C53]">File câu (.txt hoặc .json)
            <input ref={fileInput} className={`${fieldClass} mt-1`} required type="file" accept=".txt,.json" onChange={(e) => setFile(e.target.files?.[0] || null)} />
          </label>
          <div className="md:col-span-2 flex flex-wrap items-center gap-3">
            <button disabled={busy === "texts" || !topics.length} className="rounded-xl bg-[#2F855A] px-4 py-2.5 text-sm font-semibold text-white disabled:opacity-50">
              {busy === "texts" ? "Đang gửi…" : "Nhập file và tạo kho"}
            </button>
            {lastImport && <span className="text-sm text-[#4A4C53]">Kho #{lastImport.wave?.waveId}; job #{lastImport.importJob?.jobId}</span>}
          </div>
        </form>
      </section>

      <RecordingPackageForm today={today} plusWeek={plusWeek} fieldClass={fieldClass} />

      <section className="rounded-2xl border border-[#E5E2D8] bg-white p-5 sm:p-6">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="type-card-title text-[#16171C]">Kho video Admin và phân công Reviewer</h2>
            <p className="type-meta mt-1 text-[#6E7078]">Chọn tối đa 3 video sẵn sàng và chỉ định Reviewer cho từng video.</p>
          </div>
          <button type="button" onClick={refreshVideoOptions} className="rounded-xl border border-[#E5E2D8] px-3 py-2 text-sm">Làm mới danh sách</button>
        </div>
        <form onSubmit={assignVideos} className="mt-4 space-y-4">
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={readyOnly} onChange={(e) => { setReadyOnly(e.target.checked); setVideoPage(1); }} />
            Chỉ hiện video có thể giao
          </label>
          <div className="grid gap-3 sm:grid-cols-2">
            {videos.map((video) => (
              <div key={video.sourceVideoId} className="space-y-2 rounded-xl border border-[#E5E2D8] p-3 text-sm">
                <label className="flex items-center gap-2">
                  <input type="checkbox" checked={videoIds.includes(video.sourceVideoId)}
                    disabled={!videoIds.includes(video.sourceVideoId) && (!video.isAssignable || videoIds.length >= 3)}
                    onChange={() => toggle(videoIds, setVideoIds, video.sourceVideoId)} />
                  <strong>{video.title || `Video #${video.sourceVideoId}`}</strong>
                </label>
                <StatusChip status={video.status} />
                <button type="button" className="ml-2 underline" onClick={async () => {
                  try {
                    setDetail(await taskService.getWarehouseVideo(video.sourceVideoId));
                  } catch (error) {
                    toast.error(error.response?.data?.title || "Không tải được chi tiết video.");
                  }
                }}>{video.segmentCount} câu</button>
              </div>
            ))}
            {videoQuery.isError && <p role="alert" className="text-sm">Không tải được kho video.</p>}
            {videoQuery.isPending && <p className="text-sm">Đang tải video…</p>}
            {videoQuery.isSuccess && !videos.length && <p className="text-sm">Kho chưa có video phù hợp.</p>}
          </div>
          <div className="flex items-center gap-3 text-sm">
            <button type="button" disabled={videoPage === 1} onClick={() => setVideoPage(videoPage - 1)}>Trang trước</button>
            <span>Trang {videoPage}</span>
            <button type="button" disabled={!videoQuery.data?.hasNext} onClick={() => setVideoPage(videoPage + 1)}>Trang sau</button>
          </div>
          {detail && (
            <div className="rounded-xl border border-[#E5E2D8] p-3">
              <div className="flex justify-between gap-3">
                <strong>{detail.video.title || `Video #${detail.video.sourceVideoId}`} · {detail.video.segmentCount} câu</strong>
                <button type="button" onClick={() => setDetail(null)}>Đóng</button>
              </div>
              <ol className="mt-2 max-h-60 space-y-2 overflow-auto text-sm">
                {detail.segments.map((segment) => <li key={segment.position}>
                  <span className="tabular-nums text-[#6E7078]">{segment.startSec}–{segment.endSec} s</span> {segment.text}
                </li>)}
              </ol>
            </div>
          )}
          <div className="grid gap-4 md:grid-cols-3">
            <label className="text-sm text-[#4A4C53]">Tên task
              <input className={`${fieldClass} mt-1`} value={taskName} onChange={(e) => setTaskName(e.target.value)} />
            </label>
            <label className="text-sm text-[#4A4C53]">Hạn chót
              <input className={`${fieldClass} mt-1`} required type="date" min={today()} value={deadline} onChange={(e) => setDeadline(e.target.value)} />
            </label>
            {videoIds.map((id) => (
              <label key={id} className="text-sm text-[#4A4C53]">Reviewer cho video #{id}
                <select className={`${fieldClass} mt-1`} required value={reviewerByVideo[id] ?? ""}
                  onChange={(e) => setReviewerByVideo({ ...reviewerByVideo, [id]: e.target.value })}>
                  <option value="">Chọn Reviewer</option>
                  {reviewers.map((person) => <option key={person.userId} value={person.userId}>{person.fullName || person.email}</option>)}
                </select>
              </label>
            ))}
          </div>
          <button disabled={busy === "assign" || !allAssigned} className="rounded-xl bg-[#2F855A] px-4 py-2.5 text-sm font-semibold text-white disabled:opacity-50">
            {busy === "assign" ? "Đang giao…" : "Tạo task và giao Reviewer"}
          </button>
        </form>
      </section>
    </div>
  );
}
