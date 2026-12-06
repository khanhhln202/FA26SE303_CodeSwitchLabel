import { useCallback, useEffect, useRef, useState } from "react";
import { toast } from "sonner";
import { getTopicsApi } from "../../../services/configApi";
import { taskService } from "../../../services/taskService";

const dateInputValue = (value) => `${value.getFullYear()}-${String(value.getMonth() + 1).padStart(2, "0")}-${String(value.getDate()).padStart(2, "0")}`;
const today = () => dateInputValue(new Date());
const plusWeek = () => dateInputValue(new Date(Date.now() + 7 * 86400000));
const fieldClass = "w-full rounded-xl border border-[#E5E2D8] bg-white px-3 py-2.5 text-sm text-[#16171C] outline-none focus:border-[#5B7F61]";

export default function TaskManagerDataIntake() {
  const [topics, setTopics] = useState([]);
  const [videos, setVideos] = useState([]);
  const [reviewers, setReviewers] = useState([]);
  const [topic, setTopic] = useState("");
  const [file, setFile] = useState(null);
  const [waveName, setWaveName] = useState("");
  const [batchName, setBatchName] = useState("");
  const [youtubeUrl, setYoutubeUrl] = useState("");
  const [videoIds, setVideoIds] = useState([]);
  const [reviewerIds, setReviewerIds] = useState([]);
  const [taskName, setTaskName] = useState("Duyệt video nguồn");
  const [deadline, setDeadline] = useState(plusWeek());
  const [busy, setBusy] = useState("");
  const [lastImport, setLastImport] = useState(null);
  const fileInput = useRef(null);

  const refreshVideoOptions = useCallback(async () => {
    try {
      const available = await taskService.getAssignableVideos();
      setVideos(Array.isArray(available) ? available : []);
    } catch (error) {
      toast.error(error.message || "Không tải được video sẵn sàng.");
    }
  }, []);

  useEffect(() => {
    let active = true;
    Promise.all([getTopicsApi(), taskService.getAssignableUsers("Video"), taskService.getAssignableVideos()])
      .then(([topicRows, reviewerRows, videoRows]) => {
        if (!active) return;
        const activeTopics = (topicRows || []).filter((item) => item.isActive !== false);
        setTopics(activeTopics);
        setTopic(activeTopics[0]?.code || "");
        setReviewers(reviewerRows || []);
        setVideos(videoRows || []);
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

  const submitVideo = async (event) => {
    event.preventDefault();
    if (!youtubeUrl.trim()) return;
    setBusy("video");
    try {
      const created = await taskService.submitSourceVideo(youtubeUrl.trim());
      setYoutubeUrl("");
      toast.success(`Đã đưa video #${created.sourceVideoId} vào hàng xử lý.`);
      await refreshVideoOptions();
    } catch (error) {
      toast.error(error.response?.data?.title || error.message || "Không nhận được video.");
    } finally {
      setBusy("");
    }
  };

  const toggle = (values, setValues, value) => {
    setValues(values.includes(value) ? values.filter((item) => item !== value) : [...values, value]);
  };

  const assignVideos = async (event) => {
    event.preventDefault();
    if (!videoIds.length || videoIds.length > 3 || !reviewerIds.length || reviewerIds.length > videoIds.length || !deadline) return;
    setBusy("assign");
    try {
      const result = await taskService.createVideoReviewTask({
        taskType: "Video",
        domain: topic || topics[0]?.code || "ItTechnology",
        description: taskName.trim() || "Duyệt video nguồn",
        targetQty: videoIds.length,
        videoIds,
        assigneeUserIds: reviewerIds,
        startDate: today(),
        deadline: `${deadline}T23:59:59+07:00`,
      });
      toast.success(`Đã giao task video #${result.summary?.taskId ?? result.taskId} cho Reviewer.`);
      setVideoIds([]);
      setReviewerIds([]);
      await refreshVideoOptions();
    } catch (error) {
      toast.error(error.response?.data?.title || error.message || "Không tạo được task video.");
    } finally {
      setBusy("");
    }
  };

  return (
    <div className="mx-auto max-w-6xl space-y-6">
      <header>
        <p className="type-section text-[#16171C]">Nhập dữ liệu và giao duyệt</p>
        <p className="type-meta mt-1 text-[#6E7078]">Task Manager có thể nhập lô câu, gửi video YouTube và giao video đã xử lý cho Reviewer.</p>
      </header>

      <section className="rounded-2xl border border-[#E5E2D8] bg-white p-5 sm:p-6">
        <h2 className="type-card-title text-[#16171C]">Nhập lô câu</h2>
        <form onSubmit={importTexts} className="mt-4 grid gap-4 md:grid-cols-2">
          <label className="text-sm text-[#4A4C53]">Tên đợt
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
              {busy === "texts" ? "Đang gửi…" : "Nhập file và tạo đợt"}
            </button>
            {lastImport && <span className="text-sm text-[#4A4C53]">Đợt #{lastImport.wave?.waveId}; job #{lastImport.importJob?.jobId}</span>}
          </div>
        </form>
      </section>

      <section className="rounded-2xl border border-[#E5E2D8] bg-white p-5 sm:p-6">
        <h2 className="type-card-title text-[#16171C]">Gửi video nguồn</h2>
        <form onSubmit={submitVideo} className="mt-4 flex flex-col gap-3 sm:flex-row">
          <input className={fieldClass} required type="url" value={youtubeUrl} onChange={(e) => setYoutubeUrl(e.target.value)} placeholder="Dán liên kết YouTube" />
          <button disabled={busy === "video"} className="shrink-0 rounded-xl bg-[#2F855A] px-4 py-2.5 text-sm font-semibold text-white disabled:opacity-50">
            {busy === "video" ? "Đang gửi…" : "Đưa vào hàng xử lý"}
          </button>
        </form>
      </section>

      <section className="rounded-2xl border border-[#E5E2D8] bg-white p-5 sm:p-6">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="type-card-title text-[#16171C]">Giao video sẵn sàng cho Reviewer</h2>
            <p className="type-meta mt-1 text-[#6E7078]">Chỉ video đã xử lý mới xuất hiện trong danh sách. Mỗi task nhận tối đa 3 video và số Reviewer không vượt quá số video.</p>
          </div>
          <button type="button" onClick={refreshVideoOptions} className="rounded-xl border border-[#E5E2D8] px-3 py-2 text-sm">Làm mới danh sách</button>
        </div>
        <form onSubmit={assignVideos} className="mt-4 space-y-4">
          <div className="grid gap-3 sm:grid-cols-2">
            {videos.map((video) => (
              <label key={video.sourceVideoId} className="flex items-start gap-3 rounded-xl border border-[#E5E2D8] p-3 text-sm">
                <input type="checkbox" checked={videoIds.includes(video.sourceVideoId)} disabled={!videoIds.includes(video.sourceVideoId) && videoIds.length >= 3} onChange={() => toggle(videoIds, setVideoIds, video.sourceVideoId)} />
                <span className="min-w-0"><strong>Video #{video.sourceVideoId}</strong><span className="mt-1 block truncate text-[#6E7078]">{video.youtubeUrl || video.url}</span></span>
              </label>
            ))}
            {!videos.length && <p className="type-meta text-[#6E7078]">Chưa có video nào sẵn sàng. Gửi liên kết ở mục trên hoặc làm mới sau.</p>}
          </div>
          <div className="grid gap-4 md:grid-cols-3">
            <label className="text-sm text-[#4A4C53]">Tên task
              <input className={`${fieldClass} mt-1`} value={taskName} onChange={(e) => setTaskName(e.target.value)} />
            </label>
            <label className="text-sm text-[#4A4C53]">Hạn chót
              <input className={`${fieldClass} mt-1`} required type="date" min={today()} value={deadline} onChange={(e) => setDeadline(e.target.value)} />
            </label>
            <label className="text-sm text-[#4A4C53]">Reviewer
              <select className={`${fieldClass} mt-1 h-28`} multiple value={reviewerIds.map(String)} onChange={(e) => setReviewerIds([...e.target.selectedOptions].map((option) => Number(option.value)))}>
                {reviewers.map((person) => <option key={person.userId} value={person.userId} disabled={!reviewerIds.includes(person.userId) && reviewerIds.length >= videoIds.length}>{person.fullName || person.email}</option>)}
              </select>
              {reviewerIds.length > videoIds.length && <span className="mt-1 block text-xs text-[#9F2D2D]">Chọn tối đa {videoIds.length} Reviewer cho số video đã chọn.</span>}
            </label>
          </div>
          <button disabled={busy === "assign" || !videoIds.length || videoIds.length > 3 || !reviewerIds.length || reviewerIds.length > videoIds.length} className="rounded-xl bg-[#2F855A] px-4 py-2.5 text-sm font-semibold text-white disabled:opacity-50">
            {busy === "assign" ? "Đang giao…" : "Tạo task và giao Reviewer"}
          </button>
        </form>
      </section>
    </div>
  );
}
