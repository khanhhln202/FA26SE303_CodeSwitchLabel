import { useState, useRef, useEffect, useCallback } from 'react';
import TaskStepper from '../../../components/TaskStepper/TaskStepper';
import { Mic, RotateCcw, Play, Pause, Check, ArrowRight, ArrowLeft, HelpCircle, AlertCircle, Send } from 'lucide-react';
import { Navigate, useNavigate, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import useWaveSurfer from '../../../hooks/useWaveSurfer';
import { formatTime } from '../../../utils/audio';
import CodeSwitchText from '../../../components/CodeSwitchText/CodeSwitchText';
import WaveformInline from '../../../components/AudioPlayer/WaveformInline';
import {
  SPEAKER_ACCENT as ACCENT,
  AUDIO_PRIMARY,
  AUDIO_WAVE_IDLE, AUDIO_WAVE_PROGRESS, AUDIO_SHADOW,
  TEXT_HEADING, TEXT_BODY, TEXT_FAINT,
  BORDER_LIGHT, SURFACE_MUTED,
} from '../../../constants/theme';
import Loading from '../../../components/Loading/Loading';
import ErrorState from '../../../components/ErrorState/ErrorState';
import EmptyState from '../../../components/EmptyState/EmptyState';
import { getSpeakerPackageApi, getSpeakerRejectedRecordingsApi, setPronunciationFlagApi } from '../../../services/speakerApi';
import { uploadRecordingApi } from '../../../services/recordingApi';
import {
  GET_NEXT_SCRIPT_API,
  GET_SPEAKER_PACKAGE_API,
  GET_SPEAKER_REJECTED_RECORDINGS_API,
  GET_SPEAKER_RECORDING_HISTORY_API,
  GET_SPEAKER_STATS_API,
  GET_SPEAKER_PROGRESS_API,
  GET_SPEAKER_CURRENT_ROUND_API,
  UPLOAD_RECORDING_API,
} from '../../../utils/queryKey';

const HISTORY_LEN = 60;
const WAVEFORM_INTERVAL_MS = 80;
// Sóng phẳng tĩnh hiển thị khi chưa ghi âm - để card giữ đúng chiều cao như lúc đang ghi/đã ghi
const IDLE_WAVE = Array.from({ length: HISTORY_LEN }, (_, i) => 6 + 3 * Math.sin(i / 4));


/**
 * 1 card = 1 câu cần ghi âm, độc lập hoàn toàn với card kia.
 * Người dùng có thể ghi câu nào trước cũng được — không ép thứ tự.
 * 3 trạng thái nội bộ: idle (chưa ghi) -> recording (đang ghi, sóng realtime)
 * -> recorded (đã ghi, chuyển sang WaveSurfer để nghe lại + có thể ghi lại).
 */
function SentenceCard({ id, label, contentNode, recordingCardId, setRecordingCardId, onRecordedChange }) {
  const [status, setStatus] = useState('idle'); // idle | recording | recorded
  const [recordingTime, setRecordingTime] = useState(0);
  const [waveHistory, setWaveHistory] = useState(Array(HISTORY_LEN).fill(3));
  const [audioUrl, setAudioUrl] = useState(null);

  const streamRef = useRef(null);
  const audioContextRef = useRef(null);
  const waveIntervalRef = useRef(null);
  const timerRef = useRef(null);
  const mediaRecorderRef = useRef(null);
  const chunksRef = useRef([]);
  const waveContainerRef = useRef(null);
  const mounted = useRef(false);

  const canStart = recordingCardId === null; // chỉ 1 card được ghi cùng lúc

  const cleanupRecordingResources = () => {
    if (streamRef.current) streamRef.current.getTracks().forEach((t) => t.stop());
    if (audioContextRef.current) audioContextRef.current.close();
    if (waveIntervalRef.current) clearInterval(waveIntervalRef.current);
    if (timerRef.current) clearInterval(timerRef.current);
    streamRef.current = null;
    audioContextRef.current = null;
    waveIntervalRef.current = null;
    timerRef.current = null;
  };

  const startRecording = async () => {
    if (!canStart) return;
    setRecordingCardId(id);
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      if (!mounted.current) {
        stream.getTracks().forEach((track) => track.stop());
        return;
      }
      streamRef.current = stream;

      const AudioContextClass = window.AudioContext || window.webkitAudioContext;
      const audioContext = new AudioContextClass();
      audioContextRef.current = audioContext;
      if (audioContext.state === 'suspended') await audioContext.resume();
      if (!mounted.current) return;

      const analyser = audioContext.createAnalyser();
      analyser.fftSize = 1024;
      analyser.smoothingTimeConstant = 0.55;
      const source = audioContext.createMediaStreamSource(stream);
      source.connect(analyser);

      const mediaRecorder = new MediaRecorder(stream);
      chunksRef.current = [];
      mediaRecorder.ondataavailable = (e) => {
        if (e.data.size > 0) chunksRef.current.push(e.data);
      };
      mediaRecorder.start();
      mediaRecorderRef.current = mediaRecorder;

      setStatus('recording');
      setRecordingTime(0);
      setWaveHistory(Array(HISTORY_LEN).fill(3));

      timerRef.current = setInterval(() => setRecordingTime((p) => p + 1), 1000);

      // RMS trên time-domain data cho biên độ tự nhiên hơn (giống hình dạng giọng nói thật)
      // thay vì lấy trung bình cộng phổ tần số (cho ra sóng đều đều, ít biến thiên).
      const dataArray = new Uint8Array(analyser.fftSize);
      waveIntervalRef.current = setInterval(() => {
        analyser.getByteTimeDomainData(dataArray);
        let sumSquares = 0;
        for (let i = 0; i < dataArray.length; i++) {
          const normalized = (dataArray[i] - 128) / 128; // -1..1
          sumSquares += normalized * normalized;
        }
        const rms = Math.sqrt(sumSquares / dataArray.length); // 0..1
        // Scale phi tuyến (căn bậc) để phần nhỏ tiếng vẫn nhích lên chút,
        // còn âm tiết to thì nhô cao rõ rệt -> tạo hình dạng lớn nhỏ tự nhiên.
        const level = Math.max(4, Math.min(100, Math.pow(rms, 0.55) * 130));
        setWaveHistory((prev) => [...prev.slice(1), level]);
      }, WAVEFORM_INTERVAL_MS);
    } catch (err) {
      if (!mounted.current) return;
      cleanupRecordingResources();
      setRecordingCardId(null);
      alert('Không thể kết nối Microphone! Vui lòng cho phép trình duyệt truy cập Micro.');
      console.error(err);
    }
  };

  const stopAndFinish = () => {
    const recorder = mediaRecorderRef.current;
    if (recorder && recorder.state !== 'inactive') {
      recorder.onstop = () => {
        if (!mounted.current) return;
        // Giữ đúng định dạng trình duyệt ghi ra (Chrome: audio/webm, Safari: audio/mp4) - backend tự chuyển sang WAV
        const blob = new Blob(chunksRef.current, { type: recorder.mimeType || 'audio/webm' });
        const url = URL.createObjectURL(blob);
        cleanupRecordingResources();
        setRecordingCardId(null);
        setStatus('recorded');
        setAudioUrl(url);
        onRecordedChange(id, { blob });
      };
      recorder.stop();
    }
  };

  const reRecord = () => {
    setAudioUrl(null);
    setStatus('idle');
    onRecordedChange(id, null);
  };

  // WaveSurfer chỉ tạo khi đã có bản ghi (khung sóng lúc đó mới hiện); ghi lại -> src null -> tự huỷ
  const { playing: isPlaying, currentTime, duration, playPause } = useWaveSurfer(
    waveContainerRef,
    status === 'recorded' ? audioUrl : null,
    {
      cursorColor: AUDIO_PRIMARY,
      cursorWidth: 2,
      barWidth: 2,
      // Khớp chiều cao khung sóng: h-10 (40px) trên màn thấp, h-11 (44px) trên màn cao >= 900px
      height: window.matchMedia('(min-height: 900px)').matches ? 44 : 40,
      backend: 'WebAudio',
    },
  );

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      cleanupRecordingResources();
    };
  }, []);

  useEffect(() => {
    if (audioUrl) return () => URL.revokeObjectURL(audioUrl);
  }, [audioUrl]);

  return (
    <div
      className="rounded-2xl p-4 [@media(min-height:900px)]:p-5"
      style={{
        background: '#FFFFFF',
        border: status === 'recording' ? `1.5px solid ${AUDIO_PRIMARY}` : `1px solid ${BORDER_LIGHT}`,
        boxShadow: '0 1px 3px rgba(16,17,20,0.04)',
      }}
    >
      {/* Header trạng thái */}
      <div className="flex items-center gap-2 mb-1.5 [@media(min-height:900px)]:mb-2">
        <span
          className="w-1.5 h-1.5 rounded-full"
          style={{ background: status === 'idle' ? AUDIO_PRIMARY : status === 'recording' ? AUDIO_PRIMARY : '#1DB954' }}
        />
        <span className="text-caption font-label" style={{ color: status === 'recorded' ? '#1DB954' : AUDIO_PRIMARY }}>
          {label}
          {status === 'idle' && ' · chưa ghi'}
          {status === 'recording' && ' · đang ghi'}
          {status === 'recorded' && ` · đã ghi ${formatTime(duration)}`}
        </span>
      </div>

      {/* Nội dung câu */}
      <p className="text-headline font-label mb-2 [@media(min-height:900px)]:text-stat [@media(min-height:900px)]:mb-3 [@media(min-height:1000px)]:type-reading" style={{ color: TEXT_HEADING }}>
        {contentNode}
      </p>

      {/* Cả 3 trạng thái dùng chung 1 khung: waveform row -> time row -> button row.
          Giữ đúng cùng chiều cao ở mỗi hàng để card không đổi kích thước khi chuyển trạng thái -> tránh giật layout/scroll. */}
      <div className="space-y-2 [@media(min-height:900px)]:space-y-2.5">
        {/* Waveform row - chiều cao cố định cho cả 3 trạng thái (h-10, màn cao h-11) */}
        <div
          className="relative w-full h-10 [@media(min-height:900px)]:h-11 rounded-lg overflow-hidden flex items-center px-2"
          style={{ background: SURFACE_MUTED }}
        >
          {status === 'recorded' ? (
            <div ref={waveContainerRef} className="w-full" />
          ) : (
            <div className="w-full h-full flex items-center gap-[2px]">
              {(status === 'recording' ? waveHistory : IDLE_WAVE).map((level, i) => (
                <div
                  key={i}
                  className="flex-1 min-w-[2px] rounded-full transition-[height] duration-75"
                  style={{
                    height: `${level}%`,
                    background: status === 'recording' ? AUDIO_WAVE_PROGRESS : AUDIO_WAVE_IDLE,
                    // Đậm nhạt theo biên độ (tiếng to -> đậm, tiếng nhỏ -> nhạt) thay vì theo vị trí cột
                    opacity: status === 'recording' ? 0.3 + 0.7 * (level / 100) : 0.6,
                  }}
                />
              ))}
            </div>
          )}
        </div>

        {/* Time row - luôn cùng 1 hàng text nhỏ, chỉ đổi nội dung */}
        <div className="flex justify-between type-caption tabular-nums">
          {status === 'idle' && (
            <>
              <span style={{ color: TEXT_FAINT }}>0:00</span>
              <span style={{ color: TEXT_FAINT }}>--:--</span>
            </>
          )}
          {status === 'recording' && (
            <>
              <span style={{ color: AUDIO_PRIMARY }}>{formatTime(recordingTime)}</span>
              <span className="flex items-center gap-1.5" style={{ color: AUDIO_PRIMARY }}>
                <span className="w-1.5 h-1.5 rounded-full animate-pulse" style={{ background: AUDIO_PRIMARY }} /> Đang ghi
              </span>
            </>
          )}
          {status === 'recorded' && (
            <>
              <span style={{ color: TEXT_HEADING }}>{formatTime(currentTime)}</span>
              <span style={{ color: TEXT_BODY }}>-{formatTime(duration - currentTime)}</span>
            </>
          )}
        </div>

        {/* Button row - chiều cao cố định (h-10, màn cao h-11), chỉ đổi nội dung/hành vi */}
        <div className="flex items-center gap-2">
          {status === 'idle' && (
            <button
              onClick={startRecording}
              disabled={!canStart}
              className="flex-1 h-10 [@media(min-height:900px)]:h-11 rounded-lg flex items-center justify-center gap-2 text-ui font-label text-white transition-all disabled:opacity-40 disabled:cursor-not-allowed"
              style={{ background: AUDIO_PRIMARY, boxShadow: canStart ? `0 6px 16px ${AUDIO_SHADOW}` : 'none' }}
            >
              <Mic className="w-4 h-4" /> Ghi âm câu này
            </button>
          )}
          {status === 'recording' && (
            <button
              onClick={stopAndFinish}
              className="flex-1 h-10 [@media(min-height:900px)]:h-11 rounded-lg flex items-center justify-center gap-2 text-ui font-label text-white transition-all"
              style={{ background: AUDIO_PRIMARY, boxShadow: `0 6px 16px ${AUDIO_SHADOW}` }}
            >
              <span className="w-3 h-3 rounded-sm bg-white" /> Dừng ghi
            </button>
          )}
          {status === 'recorded' && (
            <>
              <button
                onClick={playPause}
                className="flex-1 h-10 [@media(min-height:900px)]:h-11 rounded-lg flex items-center justify-center gap-2 text-ui font-label text-white transition-all"
                style={{ background: AUDIO_PRIMARY }}
              >
                {isPlaying ? <Pause className="w-4 h-4" fill="currentColor" /> : <Play className="w-4 h-4 ml-0.5" fill="currentColor" />}
                {isPlaying ? 'Tạm dừng' : 'Nghe lại'}
              </button>
              <button
                onClick={reRecord}
                className="flex-1 h-10 [@media(min-height:900px)]:h-11 rounded-lg flex items-center justify-center gap-2 text-ui font-label transition-all hover:opacity-80"
                style={{ background: 'white', border: `1.5px solid ${AUDIO_PRIMARY}`, color: AUDIO_PRIMARY }}
              >
                <RotateCcw className="w-4 h-4" /> Ghi âm lại
              </button>
            </>
          )}
        </div>
      </div>
    </div>
  );
}

// Số bản ghi bị từ chối trang chủ lấy về - dùng chung cache với mục "Cần ghi lại"
const REJECTED_LIMIT = 5;

/**
 * Ghi lại 1 bản ghi bị từ chối (mở từ mục "Cần ghi lại" ở trang chủ: ?rerecord=<recordingId>).
 * Chỉ ghi đúng bản bị từ chối; loại câu theo mã bản ghi của backend: r_cs_... = Việt-Anh, r_vi_... = tiếng Việt.
 * Nộp bằng POST /api/recordings (backend tự đặt mã _t2 cho lần thu lại).
 */
function RerecordView({ recordingId }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [recording, setRecording] = useState(null); // { url, blob } hoặc null
  const [recordingCardId, setRecordingCardId] = useState(null);
  const onRecordedChange = useCallback((_id, rec) => setRecording(rec), []);

  // Call API lấy bản ghi bị từ chối (cùng key với trang chủ -> có sẵn trong cache)
  const { data: rejected, isLoading, isError, error, refetch } = useQuery({
    queryKey: [GET_SPEAKER_REJECTED_RECORDINGS_API],
    queryFn: () => getSpeakerRejectedRecordingsApi({ limit: REJECTED_LIMIT }),
  });
  const item = rejected?.find((r) => r.recordingId === recordingId);
  const variant = recordingId.startsWith('r_cs_') ? 'cs' : 'vi';

  // Mutation nộp bản ghi lại
  const { mutate: uploadRerecord, isPending: isUploading } = useMutation({
    mutationKey: [UPLOAD_RECORDING_API],
    mutationFn: () =>
      uploadRecordingApi({
        audio: recording.blob,
        scriptId: item.scriptId,
        variant: variant === 'cs' ? 'CodeSwitching' : 'PureVietnamese',
      }),
    onSuccess: (result) => {
      if (!result.qcPassed) {
        // Trượt kiểm tra tự động: hiện đúng câu hướng dẫn của backend, ở lại trang để ghi tiếp
        toast.error('Bản ghi chưa đạt kiểm tra tự động', {
          description: (result.qcIssues ?? []).map((issue) => issue.message).join(' '),
        });
        return;
      }
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_REJECTED_RECORDINGS_API] });
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_PACKAGE_API] });
      queryClient.invalidateQueries({ queryKey: [GET_NEXT_SCRIPT_API] });
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_RECORDING_HISTORY_API] });
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_STATS_API] });
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_PROGRESS_API] });
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_CURRENT_ROUND_API] });
      toast.success('Đã gửi bản ghi lại!', { description: 'Bản ghi đang chờ kiểm duyệt.' });
      navigate('/speaker', { replace: true });
    },
    onError: (err) => toast.error(err.message),
  });

  if (isLoading) return <Loading />;
  if (isError) return <ErrorState message={error.message} onRetry={refetch} />;

  return (
    <div className="space-y-3 [@media(min-height:900px)]:space-y-4 text-left [@media(min-height:900px)]:pb-6 max-w-3xl mx-auto font-sans">
      <button
        onClick={() => navigate('/speaker')}
        className="type-label flex items-center gap-1.5 hover:underline cursor-pointer"
        style={{ color: ACCENT }}
      >
        <ArrowLeft className="w-3.5 h-3.5" /> Về câu chờ ghi âm
      </button>

      {!item ? (
        <EmptyState title="Bản ghi này không còn cần ghi lại" description="Có thể bạn đã gửi bản ghi lại. Xem các câu còn lại ở mục Câu chờ ghi âm." />
      ) : (
        <>
          {/* Lý do bị từ chối */}
          <div className="rounded-2xl px-4 py-3 flex gap-2.5 border border-[#F3C9C9] bg-[#FDEAEA]">
            <AlertCircle className="w-4 h-4 mt-0.5 shrink-0 text-[#C63B3B]" />
            <div className="min-w-0">
              <p className="type-label text-[#C63B3B]">Bản ghi bị từ chối</p>
              <p className="text-meta mt-0.5" style={{ color: TEXT_BODY }}>{item.reason ?? 'Không có lý do cụ thể.'}</p>
            </div>
          </div>

          {/* Bản cũ để nghe lại */}
          {item.audioUrl && (
            <div className="rounded-2xl px-4 py-3 flex items-center gap-3 bg-white" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
              <span className="text-meta font-label shrink-0" style={{ color: TEXT_BODY }}>Bản cũ</span>
              <WaveformInline src={item.audioUrl} label="bản cũ" className="flex-1 min-w-0" />
            </div>
          )}

          {/* Chỉ 1 card: đúng câu bị từ chối */}
          <SentenceCard
            id={variant}
            label={variant === 'cs' ? 'Câu Việt-Anh' : 'Câu tiếng Việt'}
            contentNode={<CodeSwitchText transcript={item.transcript ?? ''} accent={ACCENT} />}
            recordingCardId={recordingCardId}
            setRecordingCardId={setRecordingCardId}
            onRecordedChange={onRecordedChange}
          />

          <button
            onClick={() => recording && uploadRerecord()}
            disabled={!recording || isUploading}
            className="w-full py-3 [@media(min-height:900px)]:py-4 rounded-2xl font-label text-body flex items-center justify-center gap-2 transition-all disabled:cursor-not-allowed"
            style={{
              background: recording ? ACCENT : SURFACE_MUTED,
              color: recording ? '#FFFFFF' : TEXT_FAINT,
              boxShadow: recording ? `0 10px 24px ${ACCENT}40` : 'none',
              opacity: isUploading ? 0.6 : 1,
            }}
          >
            {isUploading ? 'Đang gửi...' : (<><Send className="w-4 h-4" /> {recording ? 'Gửi bản ghi lại' : 'Ghi xong để gửi'}</>)}
          </button>
        </>
      )}
    </div>
  );
}

export default function RecordSpeech() {
  const [searchParams, setSearchParams] = useSearchParams();
  const taskId = searchParams.get('taskId');
  const scriptId = searchParams.get('scriptId');
  const rerecordId = searchParams.get('rerecord');
  const queryClient = useQueryClient();
  const packageKey = [GET_SPEAKER_PACKAGE_API, Number(taskId)];

  const { data: recordingPackage, isLoading, isError, error, refetch } = useQuery({
    queryKey: packageKey,
    queryFn: () => getSpeakerPackageApi(taskId),
    enabled: Boolean(taskId) && !rerecordId,
  });
  const { mutate: setPronunciationFlag, isPending: isFlagging } = useMutation({
    mutationFn: setPronunciationFlagApi,
    onSuccess: (_, { taskId: changedTaskId }) => queryClient.invalidateQueries({
      queryKey: [GET_SPEAKER_PACKAGE_API, Number(changedTaskId)],
    }),
    onError: (err) => toast.error(err.message),
  });

  if (rerecordId) return <RerecordView key={rerecordId} recordingId={rerecordId} />;
  if (!taskId) return <Navigate to="/speaker/review-text" replace />;
  if (isLoading) return <Loading />;
  if (isError) return <ErrorState message={error.message} onRetry={refetch} />;

  const items = recordingPackage?.items ?? [];
  const sentence = items.find((item) => item.scriptId === scriptId);
  const labels = { Pending: 'Chưa thu đủ', Recorded: 'Đã thu đủ', Skipped: 'Đã bỏ qua', Reported: 'Chờ xử lý báo lỗi nội dung' };

  return (
    <div className="space-y-4 text-left max-w-3xl mx-auto font-sans">
      <TaskStepper currentStep={2} />
      {items.length === 0 ? (
        <EmptyState title="Gói thu âm chưa có câu" />
      ) : (
        <label className="block text-ui font-label">
          Gói thu âm · {items.length} cặp câu
          <select
            className="mt-2 block w-full rounded-xl border bg-white p-3"
            value={sentence?.scriptId ?? ''}
            onChange={(event) => setSearchParams(event.target.value
              ? { taskId, scriptId: event.target.value }
              : { taskId })}
          >
            <option value="">Chọn cặp câu để thu hoặc thu lại</option>
            {items.map((item, index) => (
              <option key={item.scriptId} value={item.scriptId}>
                {index + 1}. {item.csPlain} · {labels[item.status]}{item.pronunciationFlagged ? ' · Cần kiểm tra phát âm' : ''}
              </option>
            ))}
          </select>
        </label>
      )}
      {sentence && (
        <>
          <button
            type="button"
            className="rounded-xl border bg-white px-4 py-2 text-ui font-label disabled:opacity-50"
            aria-pressed={sentence.pronunciationFlagged}
            disabled={isFlagging}
            onClick={() => setPronunciationFlag({ taskId, scriptId, flagged: !sentence.pronunciationFlagged })}
          >
            {sentence.pronunciationFlagged ? 'Gỡ cờ kiểm tra phát âm' : 'Gắn cờ kiểm tra phát âm'}
          </button>
          {sentence.status === 'Reported' ? (
            <p role="status">Câu đang chờ xử lý báo lỗi nội dung.</p>
          ) : (
            <PackageRecording key={`${taskId}/${scriptId}`} taskId={taskId} sentence={sentence} />
          )}
        </>
      )}
    </div>
  );
}

function PackageRecording({ taskId, sentence }) {
  const navigate = useNavigate();
  const [recordings, setRecordings] = useState({ cs: null, vi: null });
  const [recordingCardId, setRecordingCardId] = useState(null);

  const onRecordedChange = useCallback((id, recording) => {
    setRecordings((prev) => ({ ...prev, [id]: recording }));
  }, []);

  const canContinue = Boolean((recordings.cs || recordings.vi) && !recordingCardId);
  const hasTake = (variant) => sentence.variants.some((take) => take.variant === variant && take.recordingId);

  return (
    <div className="space-y-3 [@media(min-height:900px)]:space-y-4 text-left [@media(min-height:900px)]:pb-6 max-w-3xl mx-auto font-sans">
      {/* 2 card độc lập */}
      <SentenceCard
        id="cs"
        label={hasTake('CodeSwitching') ? 'Câu Việt-Anh · Thu lại' : 'Câu Việt-Anh'}
        contentNode={<CodeSwitchText transcript={sentence.csContent} accent={ACCENT} />}
        recordingCardId={recordingCardId}
        setRecordingCardId={setRecordingCardId}
        onRecordedChange={onRecordedChange}
      />
      <SentenceCard
        id="vi"
        label={hasTake('PureVietnamese') ? 'Câu tiếng Việt · Thu lại' : 'Câu tiếng Việt'}
        contentNode={sentence.viPlain}
        recordingCardId={recordingCardId}
        setRecordingCardId={setRecordingCardId}
        onRecordedChange={onRecordedChange}
      />

      {/* Lưu ý */}
      <div
        className="rounded-2xl px-4 py-3 [@media(min-height:900px)]:p-4 flex flex-wrap items-center gap-x-5 gap-y-2"
        style={{ background: '#FFFFFF', border: `1px solid ${BORDER_LIGHT}`, boxShadow: '0 1px 3px rgba(16,17,20,0.04)' }}
      >
        <span className="text-meta font-label flex items-center gap-1.5 shrink-0" style={{ color: TEXT_HEADING }}>
          <HelpCircle className="w-3.5 h-3.5" style={{ color: ACCENT }} /> Lưu ý
        </span>
        <span className="text-meta" style={{ color: TEXT_BODY }}>Đọc tự nhiên như hội thoại</span>
        <span className="w-1 h-1 rounded-full" style={{ background: BORDER_LIGHT }} />
        <span className="text-meta" style={{ color: TEXT_BODY }}>Cách mic 15-20cm</span>
        <span className="w-1 h-1 rounded-full" style={{ background: BORDER_LIGHT }} />
        <span className="text-meta" style={{ color: TEXT_BODY }}>Không gian yên tĩnh</span>
      </div>

      {/* Nút Tiếp tục — sticky đáy khung cuộn, có nền mờ dần để không dính sát mép màn hình
          và luôn dễ bấm mà không cần cuộn hết trang. */}
      <div
        className="sticky bottom-0 left-0 right-0 [@media(min-height:900px)]:pt-6 [@media(min-height:900px)]:pb-5 -mx-4 px-4 sm:-mx-6 sm:px-6 lg:-mx-8 lg:px-8"
        style={{ background: 'linear-gradient(to top, #F7F5EF 55%, rgba(247,245,239,0))' }}
      >
        <button
          onClick={() =>
            canContinue &&
            navigate(`/speaker/submit-task?taskId=${taskId}`, {
              state: {
                scriptId: sentence.scriptId,
                csContent: sentence.csContent,
                viPlain: sentence.viPlain,
                recordings,
              },
            })
          }
          disabled={!canContinue}
          className="w-full py-3 [@media(min-height:900px)]:py-4 rounded-2xl font-label text-body flex items-center justify-center gap-2 transition-all disabled:cursor-not-allowed"
          style={{
            background: canContinue ? ACCENT : SURFACE_MUTED,
            color: canContinue ? '#FFFFFF' : TEXT_FAINT,
            boxShadow: canContinue ? `0 10px 24px ${ACCENT}40` : 'none',
          }}
        >
          <Check className="w-4 h-4" /> Tiếp tục <ArrowRight className="w-4 h-4" />
        </button>
        {!canContinue && (
          <p className="text-caption text-center mt-1.5 [@media(min-height:900px)]:mt-2" style={{ color: TEXT_FAINT }}>
            Ghi ít nhất một biến thể để tiếp tục
          </p>
        )}
      </div>
    </div>
  );
}
