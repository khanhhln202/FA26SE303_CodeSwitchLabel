import { useCallback, useEffect, useRef, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useSearchParams } from "react-router-dom";
import { toast } from "sonner";
import { ArrowRight, Check, Flag, MessageCircle, Mic, Pause, RotateCcw, Send, Square, Type, Volume2, VolumeX } from "lucide-react";
import CodeSwitchText from "../../../components/CodeSwitchText/CodeSwitchText";
import WaveformInline from "../../../components/AudioPlayer/WaveformInline";
import Loading from "../../../components/Loading/Loading";
import ErrorState from "../../../components/ErrorState/ErrorState";
import EmptyState from "../../../components/EmptyState/EmptyState";
import GuidePopover from "../../../components/Guide/GuidePopover";
import GuideTour from "../../../components/Guide/GuideTour";
import {
  SPEAKER_ACCENT as ACCENT,
  SURFACE_PAGE,
  TEXT_HEADING,
  TEXT_BODY,
  BORDER_LIGHT,
  DANGER,
  WARNING,
} from "../../../constants/theme";
import { getSpeakerProgressApi, getSpeakerPackageApi, setPronunciationFlagApi, submitScriptApi } from "../../../services/speakerApi";
import { getRecordingAudioUrlApi, uploadRecordingApi } from "../../../services/recordingApi";
import { getScriptErrorReasonsApi } from "../../../services/scriptApi";
import {
  GET_SPEAKER_PROGRESS_API,
  GET_SPEAKER_PACKAGE_API,
  GET_NEXT_SCRIPT_API,
  GET_RECORDING_AUDIO_URL_API,
  GET_SCRIPT_ERROR_REASONS_API,
  SUBMIT_SCRIPT_API,
  UPLOAD_RECORDING_API,
} from "../../../utils/queryKey";
import LiveWave from "./LiveWave";
import ReportDialog from "./ReportDialog";
import SentenceList from "./SentenceList";
import TaskHeader from "./TaskHeader";
import useRecorder from "./useRecorder";
import { STATUS, isPending, matchesFilter, nextPendingIndex, stripTags } from "./sentenceStatus";

/**
 * "Câu chờ ghi âm" kiểu phòng thu: danh sách câu của gói thu âm bên trái, đọc và ghi âm ngay bên phải.
 * API:
 * - Nhiệm vụ: GET /api/speaker/progress (activeTasks loại Recording), chọn theo ?taskId=
 * - Gói câu: GET /api/speaker/tasks/{taskId}/scripts (mỗi câu 2 bản cs / vi kèm recordingId nếu đã gửi)
 * - Gửi bản ghi: POST /api/recordings (mỗi bản một lần gọi); nghe lại bản đã gửi: GET /api/recordings/{id}/audio-url
 * - Báo lỗi: POST /api/speaker/scripts/submit (type = report), gửi được cả khi câu đã có bản ghi
 * - Cờ kiểm tra phát âm: PUT /api/speaker/tasks/{taskId}/scripts/{scriptId}/pronunciation-flag
 */

const PARTS = [
  { key: "cs", variant: "CodeSwitching", label: "VI-EN", title: "Câu Việt-Anh", name: "câu Việt-Anh" },
  { key: "vi", variant: "PureVietnamese", label: "VI", title: "Câu tiếng Việt", name: "câu tiếng Việt" },
];

// Trạng thái câu của API -> khoá trạng thái trên giao diện
const STATUS_OF = { Pending: "pending", Recorded: "recorded", Skipped: "skipped", Reported: "reported" };

// Bản đã gửi nhưng cần ghi lại: trượt kiểm tra tự động hoặc Reviewer từ chối
const TAKE_NOTE = {
  QcFailed: "Trượt kiểm tra tự động, hãy ghi lại",
  Rejected: "Bị từ chối, hãy ghi lại",
};

// Dài hơn mức này thì không vừa 1 dòng: câu chính và câu gán nhãn cùng xuống dòng
const LONG_SENTENCE = 60;
const CHAR_WIDTH = 0.54; // bề rộng trung bình 1 ký tự, tính theo cỡ chữ

// Câu dài: bó câu gán nhãn lại thành 2 dòng để không rộng hơn hẳn câu chính
const twoLineWidth = (length) => `min(100%, ${((length / 2) * CHAR_WIDTH + 4).toFixed(1)}em)`;

// Màu nhãn ngôn ngữ: [en] xanh dương, [vi] xanh lá
const TAG_COLORS = { "[en]": ACCENT, "[vi]": STATUS.recorded.color };

// Giữ nguyên chuỗi API trả về, chỉ tô màu phần nhãn
const renderTagged = (content) =>
  content.split(/(\[(?:vi|en)\])/).map((piece, i) =>
    TAG_COLORS[piece] ? <span key={i} className="font-label" style={{ color: TAG_COLORS[piece] }}>{piece}</span> : piece,
  );

// Hướng dẫn trên trang: lưu ý trong bảng nổi "Cách ghi" + các bước tô sáng nút thật (lần đầu vào trang tự chạy)
const GUIDE_SEEN_KEY = "csl_speaker_record_tour_seen";
const GUIDE_TIPS = [
  { Icon: MessageCircle, text: "Đọc tự nhiên, đúng từng từ, phát âm chuẩn từ tiếng Anh." },
  { Icon: Pause, text: "Chừa 0,5 đến 1 giây ở đầu và cuối câu." },
  { Icon: Type, text: "Từ viết tắt: chọn một cách đọc và giữ nguyên cho mọi câu." },
  { Icon: VolumeX, text: "Ghi ở chỗ yên tĩnh, không vang. Tắt quạt và chuông điện thoại." },
  { Icon: Flag, text: "Câu có lỗi: đừng tự sửa khi đọc, bấm “Báo lỗi”.", color: DANGER },
];
const GUIDE_STEPS = [
  { target: "record-cs", title: "Ghi câu Việt-Anh", text: "Đọc thầm câu một lượt (nhãn [vi], [en] không đọc). Bấm “Sẵn sàng ghi”, rồi “Bắt đầu ghi”; đọc xong bấm “Dừng”." },
  { target: "record-vi", title: "Ghi câu tiếng Việt", text: "Làm tương tự. Ghi xong bấm phát để nghe lại; vấp, sai từ hoặc có tiếng ồn thì bấm “Ghi lại”." },
  { target: "submit", title: "Gửi cả cặp", text: "Ghi đủ hai câu thì nút này sáng lên. Bấm để gửi đi duyệt và sang câu tiếp theo." },
  { target: "help", title: "Xem lại lúc nào cũng được", text: "Bấm “Cách ghi” để xem lưu ý để được duyệt, hoặc mở lại hướng dẫn này." },
];

const OUTLINE_BTN = "shrink-0 whitespace-nowrap h-8 px-3.5 rounded-full inline-flex items-center gap-1.5 text-ui font-label transition-all hover:brightness-95 disabled:opacity-40";
// Micro, dừng và nút phát lại cùng một chỗ, cùng cỡ: tay không phải di chuột
const ROUND_BTN = "shrink-0 whitespace-nowrap h-9 -ml-1 pl-1 pr-3 rounded-full inline-flex items-center gap-2.5 text-ui font-label bg-white transition-all hover:brightness-95 disabled:opacity-40";
// Thanh nghe lại: cùng chiều cao và màu nền với nút "Sẵn sàng ghi"; sóng âm và thời gian đậm hơn để rõ trên nền xanh
const PLAYER_PILL = "flex-1 min-w-0 h-9 -ml-1 pl-1 pr-2 rounded-full flex items-center";
const PLAYER_TONE = "w-full [&>div]:brightness-[0.82] [&>div]:saturate-200 [&>span]:text-[#3563C9]! [&>span]:text-right";
const ROUND_ICON = "w-7 h-7 rounded-full inline-flex items-center justify-center text-white";

// Bản đã gửi lên server: lấy link nghe tạm (hết hạn sau 15 phút) rồi phát
function ServerTake({ recordingId, label }) {
  const { data } = useQuery({
    queryKey: [GET_RECORDING_AUDIO_URL_API, recordingId],
    queryFn: () => getRecordingAudioUrlApi(recordingId),
    staleTime: 10 * 60 * 1000,
  });
  return <WaveformInline src={data?.url} label={label} demoSeed={recordingId} large className={PLAYER_TONE} />;
}

export default function ReviewText() {
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();
  const [selectedId, setSelectedId] = useState(null); // scriptId câu đang mở; null = câu chưa ghi đầu tiên
  const [filter, setFilter] = useState("all");
  const [drafts, setDrafts] = useState({}); // bản ghi chưa gửi: { [scriptId]: { cs?: { url, blob }, vi?: { url, blob } } }
  const [readyPart, setReadyPart] = useState(null); // đã bấm "Sẵn sàng ghi", chờ bấm "Bắt đầu ghi" ("cs" | "vi")
  const [showReport, setShowReport] = useState(false);
  // Hướng dẫn từng bước: lần đầu vào trang tự chạy (khi đã có câu để ghi), sau đó mở lại từ bảng "Cách ghi"
  const [showTour, setShowTour] = useState(() => !localStorage.getItem(GUIDE_SEEN_KEY));
  const closeTour = useCallback(() => {
    localStorage.setItem(GUIDE_SEEN_KEY, "1");
    setShowTour(false);
  }, []);
  const recorder = useRecorder();

  // Nhiệm vụ ghi âm đang giao
  const {
    data: progress,
    isLoading: isLoadingProgress,
    isError: isProgressError,
    error: progressError,
    refetch: refetchProgress,
  } = useQuery({ queryKey: [GET_SPEAKER_PROGRESS_API], queryFn: getSpeakerProgressApi });
  const activeTasks = (progress?.activeTasks ?? []).filter((t) => t.taskType === "Recording");
  const selectedTask = activeTasks.find((t) => String(t.taskId) === searchParams.get("taskId")) ?? activeTasks[0];
  const taskId = selectedTask?.taskId;

  // Gói câu cố định của nhiệm vụ
  const {
    data: recordingPackage,
    isLoading: isLoadingPackage,
    isError: isPackageError,
    error: packageError,
    refetch: refetchPackage,
  } = useQuery({
    queryKey: [GET_SPEAKER_PACKAGE_API, Number(taskId)],
    queryFn: () => getSpeakerPackageApi(taskId),
    enabled: Boolean(taskId),
  });

  // Lý do báo lỗi: chỉ tải khi mở popup, ít thay đổi nên giữ cả phiên
  const { data: reasons = [], isLoading: isLoadingReasons } = useQuery({
    queryKey: [GET_SCRIPT_ERROR_REASONS_API],
    queryFn: getScriptErrorReasonsApi,
    enabled: showReport,
    staleTime: Infinity,
  });

  const refreshPackage = () => {
    queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_PACKAGE_API] });
    queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_PROGRESS_API] });
    queryClient.invalidateQueries({ queryKey: [GET_NEXT_SCRIPT_API] });
  };

  // Gửi từng bản mới ghi của 1 câu. Bản gửi xong bị xoá khỏi bản nháp ngay -> lỗi giữa chừng thì lần sau chỉ gửi phần còn lại
  const { mutate: uploadTakes, isPending: isUploading } = useMutation({
    mutationKey: [UPLOAD_RECORDING_API],
    mutationFn: async ({ scriptId, takes }) => {
      const results = [];
      for (const part of PARTS) {
        const take = takes[part.key];
        if (!take) continue;
        const result = await uploadRecordingApi({ audio: take.blob, scriptId, variant: part.variant, taskId });
        results.push(result);
        URL.revokeObjectURL(take.url);
        setDrafts((prev) => ({ ...prev, [scriptId]: { ...prev[scriptId], [part.key]: undefined } }));
      }
      return results;
    },
    onSettled: refreshPackage,
    onError: (error) => toast.error(error.message),
  });

  const { mutate: sendReport, isPending: isReporting } = useMutation({
    mutationKey: [SUBMIT_SCRIPT_API],
    mutationFn: submitScriptApi,
    onSuccess: refreshPackage,
    onError: (error) => toast.error(error.message),
  });

  // Cờ đổi ngay trên màn hình (không chờ tải lại gói câu), lỗi thì trả lại như cũ
  const packageKey = [GET_SPEAKER_PACKAGE_API, Number(taskId)];
  const { mutate: setPronunciationFlag, isPending: isFlagging } = useMutation({
    mutationFn: setPronunciationFlagApi,
    onMutate: async ({ scriptId, flagged }) => {
      await queryClient.cancelQueries({ queryKey: packageKey });
      const previous = queryClient.getQueryData(packageKey);
      queryClient.setQueryData(packageKey, (data) =>
        data && { ...data, items: data.items.map((it) => (it.scriptId === scriptId ? { ...it, pronunciationFlagged: flagged } : it)) },
      );
      return { previous };
    },
    onSuccess: (_, { flagged }) =>
      toast.success(flagged ? "Đã đánh dấu câu cần xem lại phát âm." : "Đã bỏ đánh dấu phát âm.", {
        description: flagged ? "Câu có biểu tượng loa trong danh sách để bạn dễ tìm lại." : undefined,
      }),
    onError: (error, _, context) => {
      if (context?.previous) queryClient.setQueryData(packageKey, context.previous);
      toast.error(error.message);
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: packageKey }),
  });

  // Rời trang: trả lại bộ nhớ của các bản nháp
  const draftsRef = useRef(drafts);
  useEffect(() => {
    draftsRef.current = drafts;
  }, [drafts]);
  useEffect(
    () => () =>
      Object.values(draftsRef.current).forEach((takes) =>
        Object.values(takes ?? {}).forEach((take) => take && URL.revokeObjectURL(take.url)),
      ),
    [],
  );

  // Mở câu xong bỏ chọn nút vừa bấm -> phím Space / Enter dùng được ngay
  const openSentence = (scriptId) => {
    setSelectedId(scriptId);
    setReadyPart(null);
    document.activeElement?.blur();
  };

  const closeReport = useCallback(() => setShowReport(false), []);

  const scripts = (recordingPackage?.items ?? []).map((item) => ({ ...item, status: STATUS_OF[item.status] ?? "pending" }));
  const foundIndex = scripts.findIndex((s) => s.scriptId === selectedId);
  const index = foundIndex !== -1 ? foundIndex : Math.max(0, scripts.findIndex(isPending));
  const sentence = scripts[index];

  const isRecording = recorder.part !== null;
  const takes = (sentence && drafts[sentence.scriptId]) ?? {};
  const serverTake = (part) => sentence?.variants.find((v) => v.variant === part.variant && v.recordingId);
  const canRecord = Boolean(sentence) && sentence.status !== "reported";
  // Bản đã gửi mà trượt kiểm tra hoặc bị từ chối thì vẫn tính là còn thiếu, phải ghi lại
  const goodServerTake = (part) => {
    const take = serverTake(part);
    return Boolean(take) && !TAKE_NOTE[take.status];
  };
  const missing = PARTS.filter((part) => !takes[part.key] && !goodServerTake(part)); // rỗng = đủ 2 bản
  const hasNewTake = PARTS.some((part) => takes[part.key]);
  const canSubmit = canRecord && hasNewTake && !isRecording && !isUploading && missing.length === 0;
  const nextPending = sentence ? nextPendingIndex(scripts, index) : -1;
  const items = scripts.map((s, i) => ({ ...s, i })).filter((s) => matchesFilter(s, filter));

  const setTake = (key, take) => {
    const scriptId = sentence.scriptId;
    if (takes[key]) URL.revokeObjectURL(takes[key].url);
    setDrafts((prev) => ({ ...prev, [scriptId]: { ...prev[scriptId], [key]: take } }));
  };

  // Ghi lại: bỏ bản nháp cũ (bản đã gửi vẫn giữ tới khi gửi bản mới) rồi chờ bấm "Bắt đầu ghi"
  const redoPart = (key) => {
    if (takes[key]) setTake(key, undefined);
    setReadyPart(key);
  };

  // Hai bước: "Sẵn sàng ghi" (chưa mở micro) -> "Bắt đầu ghi". "Hủy" luôn đưa về trạng thái trước đó
  const startPart = async (key) => {
    const ok = await recorder.start(key);
    if (!ok) toast.error("Không mở được micro.", { description: "Cho phép trình duyệt dùng micro rồi thử lại." });
  };

  const stopPart = async ({ keep }) => {
    const key = recorder.part;
    const take = await recorder.stop();
    setReadyPart(null);
    if (!take) return;
    if (keep) setTake(key, take);
    else URL.revokeObjectURL(take.url);
  };

  const submit = () => {
    const number = index + 1;
    const scriptId = sentence.scriptId;
    const next = scripts.find((s, i) => i !== index && isPending(s) && i > index) ?? scripts.find((s, i) => i !== index && isPending(s));
    uploadTakes(
      { scriptId, takes },
      {
        onSuccess: (results) => {
          const failed = results.filter((r) => !r.qcPassed);
          if (failed.length > 0) {
            // Bản đã lưu nhưng trượt kiểm tra tự động: ở lại câu này để ghi lại
            toast.error(`Câu ${number}: bản ghi chưa đạt kiểm tra tự động`, {
              description: failed.flatMap((r) => (r.qcIssues ?? []).map((issue) => issue.message)).join(" "),
            });
            return;
          }
          toast.success(`Đã gửi câu ${number}.`, { description: "Bản ghi đang chờ kiểm duyệt." });
          if (next) openSentence(next.scriptId);
        },
      },
    );
  };

  const submitReport = ({ reason, comment }) => {
    const number = index + 1;
    sendReport(
      { type: "report", scriptId: sentence.scriptId, taskId, errorReasonCode: reason, comment },
      {
        onSuccess: () => {
          closeReport();
          toast.success(`Đã báo lỗi câu ${number}.`, { description: "Reviewer sẽ kiểm tra câu này." });
          if (nextPending !== -1 && nextPending !== index) openSentence(scripts[nextPending].scriptId);
        },
      },
    );
  };

  const goToNextPending = () => {
    if (filter !== "all") setFilter("pending");
    openSentence(scripts[nextPending].scriptId);
  };

  const handleTaskChange = (e) => {
    setSearchParams({ taskId: e.target.value });
    setSelectedId(null);
    setReadyPart(null);
    setFilter("all");
    e.target.blur();
  };

  // Nút lớn chỉ để gửi; câu đã xong thì để đi tới câu chưa ghi
  let primary = null;
  if (canRecord && (isPending(sentence) || hasNewTake || isRecording)) {
    let label = nextPending === index || nextPending === -1 ? "Gửi bản ghi" : "Gửi và sang câu tiếp";
    if (isUploading) label = "Đang gửi bản ghi";
    else if (isRecording) label = "Đang ghi âm";
    else if (missing.length === 2) label = "Ghi đủ 2 câu để gửi";
    else if (missing.length === 1) label = `Còn ${missing[0].name} chưa ghi`;
    else if (!hasNewTake) label = "Ghi lại một câu để gửi";
    primary = { run: submit, enabled: canSubmit, label, Icon: isRecording ? Mic : Send, color: STATUS.recorded.solid };
  } else if (nextPending !== -1 && nextPending !== index) {
    primary = { run: goToNextPending, enabled: true, label: `Tới câu ${nextPending + 1} chưa ghi`, Icon: ArrowRight, color: ACCENT };
  }

  // Phím tắt khi không chọn nút nào: Space = sẵn sàng / bắt đầu / dừng, Enter = nút lớn; ↑ ↓ = đổi câu
  useEffect(() => {
    if (!sentence) return undefined;
    const onKeyDown = (e) => {
      if (showReport || e.target.closest?.("input, select, textarea")) return;
      if (e.target === document.body && (e.code === "Space" || e.key === "Enter")) {
        e.preventDefault();
        if (e.repeat) return;
        if (e.key === "Enter") {
          if (primary?.enabled) primary.run();
        } else if (isRecording) stopPart({ keep: true });
        else if (canRecord && readyPart) startPart(readyPart);
        else if (canRecord && missing.length > 0) setReadyPart(missing[0].key);
      }
      if ((e.key === "ArrowDown" || e.key === "ArrowUp") && !isRecording) {
        e.preventDefault();
        const pos = items.findIndex((s) => s.i === index);
        const target = items[pos === -1 ? 0 : pos + (e.key === "ArrowDown" ? 1 : -1)];
        if (target) openSentence(target.scriptId);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  });

  // Bấm nút bằng chuột xong thì nhả nút ra, không thì Space / Enter bấm lại nút đó (detail = 0 là bấm bằng phím, giữ nguyên)
  const releaseButton = (e) => {
    if (e.detail > 0 && e.target.closest("button")) document.activeElement?.blur();
  };

  if (isLoadingProgress) return <Loading />;
  if (isProgressError) return <ErrorState message={progressError.message} onRetry={refetchProgress} />;
  const header = (
    <TaskHeader
      tasks={activeTasks.map((t) => ({ taskId: t.taskId, description: t.description || t.taskTitle || `Nhiệm vụ #${t.taskId}` }))}
      taskId={taskId}
      title={selectedTask ? selectedTask.description || selectedTask.taskTitle : null}
      deadline={recordingPackage?.deadline ?? selectedTask?.deadline}
      recorded={scripts.filter((s) => s.status === "recorded").length}
      total={scripts.length}
      onChange={handleTaskChange}
    />
  );

  let studio;
  if (!selectedTask) {
    // Chưa được giao nhiệm vụ: vẫn giữ khung phòng thu, chỉ báo trống và chỉ chỗ đọc hướng dẫn trong lúc chờ
    studio = (
      <div className="flex-1 flex flex-col items-center justify-center px-6">
        <EmptyState
          icon={Mic}
          title="Chưa có nhiệm vụ ghi âm"
          description="Khi được giao nhiệm vụ, các câu cần ghi âm sẽ hiện ở đây. Trong lúc chờ, bạn có thể xem cách ghi âm để được duyệt."
          className="py-0!"
        />
        <Link
          to="/speaker/guide"
          className="mt-4 h-9 px-4 rounded-full inline-flex items-center gap-1.5 text-ui font-label transition-all hover:brightness-95"
          style={{ color: ACCENT, background: `${ACCENT}1A` }}
        >
          Xem hướng dẫn ghi âm <ArrowRight className="w-4 h-4" />
        </Link>
      </div>
    );
  } else if (isLoadingPackage) {
    studio = <Loading />;
  } else if (isPackageError) {
    studio = <ErrorState message={packageError.message} onRetry={refetchPackage} />;
  } else if (!sentence) {
    studio = <EmptyState title="Gói thu âm chưa có câu" description="Câu sẽ hiện ở đây khi nhiệm vụ có câu để ghi." />;
  } else {
    const status = STATUS[sentence.status];
    const textLength = Math.max(stripTags(sentence.csContent).length, sentence.viPlain.length);
    const flagged = sentence.pronunciationFlagged;
    studio = (
      <>
        <div className="shrink-0 h-12 pl-5 pr-4 flex items-center gap-2.5">
          <span className="shrink-0 whitespace-nowrap text-ui font-label tabular-nums" style={{ color: TEXT_HEADING }}>Câu {index + 1}</span>
          <span className="shrink-0 whitespace-nowrap px-2 py-0.5 rounded-full inline-flex items-center gap-1 text-caption font-label" style={{ color: status.color, background: status.bg }}>
            {status.Icon && <status.Icon className="w-3 h-3" strokeWidth={3} />}
            {status.label}
          </span>
          <span className="ml-auto" />
          <GuidePopover
            label="Cách ghi"
            title="Để được duyệt"
            items={GUIDE_TIPS}
            accent={ACCENT}
            onTour={() => setShowTour(true)}
            guideTo="/speaker/guide"
            tourId="help"
            buttonClassName={OUTLINE_BTN}
            buttonStyle={(open) => (open ? { color: ACCENT, background: `${ACCENT}14`, border: `1px solid ${ACCENT}66` } : { color: TEXT_BODY, background: "#FFFFFF", border: `1px solid ${BORDER_LIGHT}` })}
          />
          {/* Cờ riêng của Speaker: tự đánh dấu câu muốn nghe lại phần phát âm tiếng Anh */}
          <button
            type="button"
            onClick={() => setPronunciationFlag({ taskId, scriptId: sentence.scriptId, flagged: !flagged })}
            disabled={isFlagging || isRecording}
            aria-pressed={flagged}
            title={flagged ? "Bỏ đánh dấu xem lại phát âm" : "Đánh dấu để xem lại phát âm câu này (chỉ bạn thấy)"}
            className={OUTLINE_BTN}
            style={flagged ? { color: "#8A6100", background: "#FFF8E6", border: `1px solid ${WARNING}66` } : { color: TEXT_BODY, background: "#FFFFFF", border: `1px solid ${BORDER_LIGHT}` }}
          >
            <Volume2 className="w-4 h-4" /> {flagged ? "Đã đánh dấu phát âm" : "Đánh dấu phát âm"}
          </button>
          {/* Báo lỗi gửi được cả khi câu đã có bản ghi (chỉ đề xuất sửa nội dung mới bị chặn) */}
          {canRecord && (
            <button
              type="button"
              onClick={() => setShowReport(true)}
              disabled={isRecording || isUploading}
              className={ROUND_BTN}
              style={{ color: STATUS.reported.color, border: `1px solid ${BORDER_LIGHT}` }}
            >
              <span className={ROUND_ICON} style={{ background: DANGER }}><Flag className="w-3.5 h-3.5" /></span>
              Báo lỗi
            </button>
          )}
        </div>

        {/* 2 thẻ chia đều chiều cao: câu ở giữa, âm thanh gắn liền đáy thẻ */}
        <div className="flex-1 min-h-0 overflow-y-auto px-4 flex flex-col gap-3">
          {PARTS.map((part) => {
            const live = recorder.part === part.key;
            const dimmed = isRecording && !live;
            const draft = takes[part.key];
            const sent = serverTake(part);
            const note = !draft && sent ? TAKE_NOTE[sent.status] : null;
            const ready = canRecord && !live && readyPart === part.key;
            const done = !live && !ready && Boolean(draft || sent);
            const tone = live ? DANGER : ready ? ACCENT : null; // chỉ nổi viền khi đã bấm "Sẵn sàng ghi" hoặc đang ghi
            const tagged = part.key === "cs" ? sentence.csContent : sentence.viContent;
            return (
              <div
                key={part.key}
                data-tour={`record-${part.key}`}
                className="flex-1 min-h-fit rounded-2xl flex flex-col transition-all"
                style={{ border: `1.5px solid ${tone ?? BORDER_LIGHT}`, boxShadow: tone ? `0 0 0 4px ${tone}14` : "none" }}
              >
                <div className="shrink-0 px-4 pt-3 flex items-center gap-2 text-meta font-label" style={{ color: tone ?? TEXT_BODY }}>
                  <span
                    className="w-5 h-5 rounded-full inline-flex items-center justify-center text-caption tabular-nums"
                    style={done && !note ? { background: STATUS.recorded.solid, color: "#FFFFFF" } : { border: `1.5px solid ${tone ?? "#C7C4B8"}` }}
                  >
                    {done && !note && <Check className="w-3 h-3" strokeWidth={3.5} />}
                  </span>
                  {part.title}
                  {draft && <span className="text-caption" style={{ color: ACCENT }}>· Chưa gửi</span>}
                  {note && <span className="text-caption" style={{ color: DANGER }}>· {note}</span>}
                </div>

                <div className={`flex-1 px-3 py-3 flex flex-col items-center justify-center gap-2 text-center transition-opacity ${dimmed ? "opacity-45" : ""}`}>
                  <p className="font-label text-[24px] leading-[34px]" style={{ color: TEXT_HEADING, textWrap: "balance" }}>
                    {part.key === "cs" ? <CodeSwitchText transcript={sentence.csContent} accent={ACCENT} /> : sentence.viPlain}
                  </p>
                  {/* Nhãn [vi]/[en] bắt buộc luôn hiện, nguyên chuỗi API trả về */}
                  <p
                    className="px-3 py-1 rounded-xl text-[16px] leading-6"
                    style={{ background: SURFACE_PAGE, color: TEXT_HEADING, textWrap: "balance", maxWidth: textLength > LONG_SENTENCE ? twoLineWidth(tagged.length) : undefined }}
                  >
                    {renderTagged(tagged)}
                  </p>
                </div>

                <div className="shrink-0 h-12 pl-4 pr-2 rounded-b-2xl flex items-center gap-2" style={{ background: tone ? `${tone}0F` : "transparent" }}>
                  {live ? (
                    <>
                      <button key="stop" type="button" onClick={() => stopPart({ keep: true })} className={ROUND_BTN} style={{ color: STATUS.reported.color }}>
                        <span className={ROUND_ICON} style={{ background: DANGER }}><Square className="w-3 h-3" fill="currentColor" /></span>
                        Dừng
                      </button>
                      <div className="flex-1 min-w-0 pr-2"><LiveWave analyser={recorder.analyser} /></div>
                      <button key="cancel" type="button" onClick={() => stopPart({ keep: false })} aria-label={`Hủy bản đang ghi ${part.name}`} className={OUTLINE_BTN} style={{ color: TEXT_BODY, background: "#FFFFFF", border: `1px solid ${BORDER_LIGHT}` }}>
                        Hủy
                      </button>
                    </>
                  ) : ready ? (
                    <>
                      {/* detail > 1 là bấm đúp "Sẵn sàng ghi": không ghi ngay */}
                      <button
                        key="start"
                        type="button"
                        onClick={(e) => e.detail <= 1 && startPart(part.key)}
                        aria-label={`Bắt đầu ghi ${part.name}`}
                        className={ROUND_BTN}
                        style={{ background: ACCENT, color: "#FFFFFF" }}
                      >
                        <span className={ROUND_ICON} style={{ background: "#FFFFFF", color: ACCENT }}><Mic className="w-3.5 h-3.5" /></span>
                        Bắt đầu ghi
                      </button>
                      <button key="unready" type="button" onClick={() => setReadyPart(null)} aria-label={`Hủy ghi ${part.name}`} className={`ml-auto ${OUTLINE_BTN}`} style={{ color: TEXT_BODY, background: "#FFFFFF", border: `1px solid ${BORDER_LIGHT}` }}>
                        Hủy
                      </button>
                    </>
                  ) : done ? (
                    <>
                      <div className={PLAYER_PILL} style={{ background: `${ACCENT}1A` }}>
                        {draft ? (
                          <WaveformInline src={draft.url} label={part.label} large className={PLAYER_TONE} />
                        ) : (
                          <ServerTake recordingId={sent.recordingId} label={part.label} />
                        )}
                      </div>
                      {canRecord && (
                        <button key="redo" type="button" onClick={() => redoPart(part.key)} disabled={isRecording || isUploading} aria-label={`Ghi lại ${part.name}`} className={OUTLINE_BTN} style={{ color: ACCENT, background: "#FFFFFF", border: `1px solid ${ACCENT}66` }}>
                          <RotateCcw className="w-4 h-4" /> Ghi lại
                        </button>
                      )}
                    </>
                  ) : canRecord ? (
                    <button type="button" onClick={() => setReadyPart(part.key)} disabled={isRecording || isUploading} aria-label={`Sẵn sàng ghi ${part.name}`} className={ROUND_BTN} style={{ color: ACCENT, background: `${ACCENT}1A` }}>
                      <span className={ROUND_ICON} style={{ background: ACCENT }}><Mic className="w-3.5 h-3.5" /></span>
                      Sẵn sàng ghi
                    </button>
                  ) : (
                    <p className="text-meta" style={{ color: TEXT_BODY }}>Chưa ghi</p>
                  )}
                </div>
              </div>
            );
          })}
        </div>

        {/* NÚT LỚN: chỉ để gửi, chưa đủ 2 bản thì nhạt màu và nói còn thiếu gì */}
        <div data-tour="submit" className="shrink-0 px-4 pt-3 pb-4 flex flex-col items-center gap-2">
          {primary ? (
            <button
              type="button"
              onClick={primary.run}
              disabled={!primary.enabled}
              className="w-full h-13 rounded-2xl text-body font-label inline-flex items-center justify-center gap-2 outline-none focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-[#3563C9] enabled:hover:opacity-90 enabled:active:scale-[0.99] disabled:cursor-not-allowed transition-all"
              style={primary.enabled ? { background: primary.color, color: "#FFFFFF", boxShadow: `0 8px 20px ${primary.color}40` } : { background: STATUS.recorded.bg, color: STATUS.recorded.color }}
            >
              <primary.Icon className="w-4 h-4" /> {primary.label}
            </button>
          ) : (
            <p className="w-full h-13 rounded-2xl text-body font-label inline-flex items-center justify-center gap-2" style={{ background: STATUS.recorded.bg, color: STATUS.recorded.color }}>
              <Check className="w-4 h-4" strokeWidth={3} /> Không còn câu nào cần ghi
            </p>
          )}
          {sentence.status === "reported" && (
            <p className="text-caption" style={{ color: TEXT_BODY }}>Câu này đang chờ Reviewer kiểm tra, bạn chưa cần ghi.</p>
          )}
        </div>
      </>
    );
  }

  return (
    // Màn lớn: 2 cột cao đúng phần còn lại của màn hình, chỉ danh sách câu cuộn
    <div className="text-left max-w-6xl mx-auto font-sans flex flex-col gap-3 lg:h-full">
      <div className="flex-1 min-h-0 flex flex-col lg:flex-row gap-3" onClick={releaseButton}>
        <SentenceList
          className="order-2 lg:order-1 h-[480px] lg:h-auto lg:w-[340px] shrink-0"
          header={header}
          scripts={scripts}
          items={items}
          index={index}
          drafts={drafts}
          filter={filter}
          onFilter={setFilter}
          onSelect={(i) => openSentence(scripts[i].scriptId)}
          disabled={isRecording || isUploading}
        />

        {/* PHÒNG THU */}
        <section
          aria-label={sentence ? `Câu ${index + 1}` : "Phòng thu"}
          className="order-1 lg:order-2 flex-1 min-w-0 min-h-0 bg-white rounded-2xl flex flex-col overflow-hidden"
          style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: "0 6px 20px rgba(16,17,20,0.05)" }}
        >
          {studio}
        </section>

      </div>

      {/* Chỉ chạy khi đã có câu để ghi, để tô sáng đúng nút thật */}
      {showTour && sentence && canRecord && <GuideTour steps={GUIDE_STEPS} accent={ACCENT} onClose={closeTour} />}

      {showReport && sentence && (
        <ReportDialog
          number={index + 1}
          reasons={reasons}
          loading={isLoadingReasons}
          submitting={isReporting}
          onClose={closeReport}
          onSubmit={submitReport}
        />
      )}
    </div>
  );
}
