import { useState, useMemo } from 'react';
import { Send, Check, Trash2, ChevronDown } from 'lucide-react';
import { toast } from 'sonner';
import { useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { contributeScriptApi, getSpeakerProgressApi } from '../../../services/speakerApi';
import { getTopicsApi } from '../../../services/configApi';
import { evaluateSentence, SENTENCE_MAX_WORDS } from '../../../utils/sentenceValidation';
import Loading from '../../../components/Loading/Loading';
import ErrorState from '../../../components/ErrorState/ErrorState';
import { CONTRIBUTE_SCRIPT_API, GET_SPEAKER_CONTRIBUTION_HISTORY_API, GET_SPEAKER_PROGRESS_API, GET_SPEAKER_STATS_API, GET_TOPICS_API } from '../../../utils/queryKey';
import {
  SPEAKER_ACCENT_ACTIVE_ICON as ACCENT, // xanh lá thương hiệu
  SUCCESS, WARNING,
  CHIP_SUCCESS_TEXT,
  CHIP_DANGER_BG, CHIP_DANGER_BORDER, CHIP_DANGER_TEXT,
  TEXT_HEADING, TEXT_BODY, TEXT_FAINT,
  BORDER_LIGHT, SURFACE_PAGE, SURFACE_MUTED,
} from '../../../constants/theme';

// Màn hình cao >= 900px dùng biến thể [@media(min-height:900px)] để giãn ô nhập/khoảng cách; màn thấp (laptop 768px) giữ bản gọn vừa 1 màn hình
// Chủ đề lấy từ GET /api/config/topics. Gửi cặp câu thường (csRaw / viRaw) - backend tự gắn nhãn [vi]/[en]

/** 1 tiêu chí - 3 trạng thái: chưa gõ (○ xám), đạt (✓ xanh), đã gõ nhưng chưa đạt (! đỏ). */
function RuleItem({ ok, touched, label }) {
  const bad = touched && !ok;
  return (
    <span
      className="flex items-center gap-1 text-caption font-label whitespace-nowrap"
      style={{ color: ok ? CHIP_SUCCESS_TEXT : bad ? CHIP_DANGER_TEXT : TEXT_FAINT }}
    >
      <span
        className="w-3.5 h-3.5 rounded-full flex items-center justify-center shrink-0 text-caption font-label"
        style={{
          background: ok ? SUCCESS : '#FFFFFF',
          border: ok ? 'none' : `1.5px solid ${bad ? CHIP_DANGER_TEXT : '#C7C4B8'}`,
        }}
      >
        {ok ? <Check className="w-2 h-2 text-white" strokeWidth={4} /> : bad ? '!' : null}
      </span>
      {label}
    </span>
  );
}

/** Radio có viền quanh từng ô - single-select nên dùng ô tròn thay vì ô tick vuông. */
function RadioOption({ selected, label, onClick, disabled = false }) {
  return (
    <button
      type="button"
      role="radio"
      onClick={onClick}
      disabled={disabled}
      aria-checked={selected}
      className={`w-full flex items-center gap-2.5 px-3 py-1.5 rounded-lg text-left transition-all ${disabled ? 'cursor-not-allowed' : ''}`}
      style={{
        background: selected ? `${ACCENT}0D` : '#FFFFFF',
        border: `1.5px solid ${selected ? ACCENT : BORDER_LIGHT}`,
      }}
    >
      <span
        className="w-4 h-4 rounded-full flex items-center justify-center shrink-0 transition-all"
        style={{ border: `1.5px solid ${selected ? ACCENT : '#C7C4B8'}` }}
      >
        {selected && <span className="w-2 h-2 rounded-full" style={{ background: ACCENT }} />}
      </span>
      <span className={`type-ui ${selected ? 'font-label' : ''}`} style={{ color: selected ? TEXT_HEADING : TEXT_BODY }}>
        {label}
      </span>
    </button>
  );
}

/** Nhóm radio xếp dọc, sinh theo mảng options. */
function RadioGroup({ label, options, value, onChange, renderLabel = (o) => o, disabled = false }) {
  return (
    <div role="radiogroup" aria-label={label} className="min-w-0">
      <p className="type-label mb-1.5" style={{ color: TEXT_HEADING }}>{label}</p>
      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-1.5">
        {options.map((o) => (
          <RadioOption key={o} selected={value === o} label={renderLabel(o)} onClick={() => onChange(o)} disabled={disabled} />
        ))}
      </div>
    </div>
  );
}

const FREE = 'free'; // giá trị ô chọn "Đóng góp tự do" (không gửi kèm taskId)

const formatDate = (iso) => (iso ? new Date(iso).toLocaleDateString('vi-VN') : '—');

// Ô chọn nhiệm vụ đóng góp + lựa chọn "Đóng góp tự do"
function TaskSelect({ tasks, value, onChange }) {
  return (
    <div className="relative min-w-0 sm:w-[38%] sm:pr-4 sm:border-r" style={{ borderColor: BORDER_LIGHT }}>
      {tasks.length > 0 ? (
        <>
          <select
            value={value}
            onChange={(e) => onChange(e.target.value)}
            aria-label="Chọn nhiệm vụ đóng góp"
            className="w-full appearance-none bg-transparent text-ui font-label pr-6 outline-none cursor-pointer truncate"
            style={{ color: TEXT_HEADING }}
          >
            {tasks.map((t) => (
              <option key={t.taskId} value={String(t.taskId)}>
                {t.taskTitle || t.description || `Nhiệm vụ #${t.taskId}`}
              </option>
            ))}
            <option value={FREE}>Đóng góp tự do</option>
          </select>
          <ChevronDown className="w-4 h-4 absolute right-6 top-1/2 -translate-y-1/2 pointer-events-none" style={{ color: TEXT_BODY }} />
          <p className="text-caption font-label mt-1.5" style={{ color: TEXT_FAINT }}>Nhấn để đổi nhiệm vụ</p>
        </>
      ) : (
        <>
          <p className="text-ui font-label" style={{ color: TEXT_HEADING }}>Đóng góp tự do</p>
          <p className="text-caption font-label mt-1.5" style={{ color: TEXT_FAINT }}>Bạn chưa có nhiệm vụ đóng góp nào</p>
        </>
      )}
    </div>
  );
}

// Thẻ tiến độ: nhiệm vụ (đã duyệt / chỉ tiêu, phần chờ duyệt tô nhạt) hoặc đóng góp tự do (không có chỉ tiêu)
function ContributionTaskBar({ tasks, value, onChange, selectedTask }) {
  const shell = (children) => (
    <div
      className="relative z-10 rounded-2xl shadow-[0_1px_3px_rgba(16,17,20,0.04)] p-4 flex flex-col sm:flex-row sm:items-center gap-4"
      style={{ background: '#FFFFFF', border: `1px solid ${BORDER_LIGHT}` }}
    >
      <TaskSelect tasks={tasks} value={value} onChange={onChange} />
      {children}
    </div>
  );

  // Đóng góp tự do: không có chỉ tiêu nên không có thanh tiến độ; chỉ 1 dòng để thẻ giữ nguyên chiều cao
  if (!selectedTask) {
    return shell(
      <p className="flex-1 min-w-0 text-caption font-label" style={{ color: TEXT_BODY }}>
        Câu gửi ở chế độ tự do không tính vào nhiệm vụ nào.
      </p>
    );
  }

  // Nhiệm vụ: myProgress.done = câu đã duyệt đạt, submitted = đã gửi (gồm câu đang chờ duyệt)
  const targetQty = selectedTask.myProgress?.targetQty ?? 0;
  const done = selectedTask.myProgress?.done ?? 0;
  const submitted = Math.max(done, selectedTask.myProgress?.submitted ?? done);
  const waiting = submitted - done;
  const pct = (n) => (targetQty ? Math.min(100, Math.round((n / targetQty) * 100)) : 0);
  const percent = pct(submitted);
  const barColor = percent >= 50 ? SUCCESS : WARNING;

  return shell(
    <>
      <div className="flex-1 min-w-0">
        <div className="flex justify-between gap-2 text-caption font-label mb-1.5">
          <span style={{ color: TEXT_BODY }}>
            Tiến độ{waiting > 0 && <span style={{ color: TEXT_FAINT }}> · {waiting} câu chờ duyệt</span>}
          </span>
          <span className="tabular-nums" style={{ color: TEXT_HEADING }}>{submitted}/{targetQty} · {percent}%</span>
        </div>
        <div className="h-2 rounded-full overflow-hidden" style={{ background: SURFACE_MUTED }}>
          <div className="h-full transition-all duration-500" style={{ width: `${percent}%`, background: barColor }} />
        </div>
      </div>

      <div className="sm:text-right shrink-0 sm:pl-4 sm:border-l" style={{ borderColor: BORDER_LIGHT }}>
        <p className="text-caption font-label" style={{ color: TEXT_BODY }}>Hạn chót</p>
        <p className="text-ui font-label tabular-nums" style={{ color: TEXT_HEADING }}>{formatDate(selectedTask.deadline)}</p>
      </div>
    </>
  );
}

export default function ContributeText() {
  const queryClient = useQueryClient();

  // Nhiệm vụ đóng góp còn hạn: GET /api/speaker/progress (lọc taskType "Contribution")
  const { data: progress, isLoading: isLoadingProgress } = useQuery({
    queryKey: [GET_SPEAKER_PROGRESS_API],
    queryFn: getSpeakerProgressApi,
  });
  const contributionTasks = (progress?.activeTasks ?? []).filter((t) => t.taskType === 'Contribution');

  // Chưa chọn thì mặc định nhiệm vụ đầu tiên (hoặc nhiệm vụ mở từ trang Nhiệm vụ qua ?taskId=); không có nhiệm vụ -> đóng góp tự do
  const [searchParams] = useSearchParams();
  const [selectedTaskId, setSelectedTaskId] = useState(() => searchParams.get('taskId'));
  const selectedTask = selectedTaskId === FREE
    ? null
    : contributionTasks.find((t) => String(t.taskId) === String(selectedTaskId)) ?? contributionTasks[0] ?? null;
  const selectValue = selectedTask ? String(selectedTask.taskId) : FREE;

  // Call API lấy danh sách chủ đề (cố định, ít khi đổi nên giữ cache suốt phiên)
  const {
    data: topics = [],
    isLoading: isLoadingTopics,
    isError: isTopicsError,
    error: topicsError,
    refetch: refetchTopics,
  } = useQuery({
    queryKey: [GET_TOPICS_API],
    queryFn: getTopicsApi,
    staleTime: Infinity,
  });
  const topicName = (code) => topics.find((t) => t.code === code)?.name ?? code;
  // Task đóng góp khóa chủ đề theo task; chế độ tự do giữ lựa chọn riêng.
  const [selectedTopic, setSelectedTopic] = useState(null);
  const category = selectedTask?.domain ?? selectedTopic ?? topics[0]?.code;
  const [csTranscript, setCsTranscript] = useState('');
  const [viEquivalent, setViEquivalent] = useState('');
  const cs = useMemo(() => evaluateSentence(csTranscript), [csTranscript]);
  const vi = useMemo(() => evaluateSentence(viEquivalent), [viEquivalent]);

  const sentenceRules = [...cs.rules, ...vi.rules];
  const totalRules = sentenceRules.length;
  const passedCount = sentenceRules.filter((r) => r.ok).length;
  // Chưa tải được chủ đề thì chưa gửi được (không có domain để gửi)
  const allValid = passedCount === totalRules && Boolean(category);
  const hasContent = csTranscript || viEquivalent;

  const resetForm = () => {
    setCsTranscript('');
    setViEquivalent('');
  };

  // Mutation gửi câu đóng góp
  const { mutate: contributeScript, isPending: isSubmitting } = useMutation({
    mutationKey: [CONTRIBUTE_SCRIPT_API],
    mutationFn: contributeScriptApi,
    onSuccess: () => {
      // Lịch sử đóng góp có thêm câu mới -> tải lại khi mở trang lịch sử
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_CONTRIBUTION_HISTORY_API] });
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_STATS_API] });
      queryClient.invalidateQueries({ queryKey: [GET_SPEAKER_PROGRESS_API] });
      toast.success('Đã gửi đóng góp!', { description: 'Câu của bạn đang chờ duyệt.' });
      resetForm();
    },
    // Câu trùng, sai nhãn [vi]/[en]... -> backend trả câu báo lỗi tiếng Việt
    onError: (error) => toast.error(error.message),
  });

  const handleSubmit = () => {
    if (!allValid || isSubmitting) return;
    // Cặp câu thô: backend tự gắn nhãn và bỏ qua alignment
    contributeScript({
      csRaw: csTranscript.trim(),
      viRaw: viEquivalent.trim(),
      domain: category,
      relation: 'DirectTranslation',
      // Có chọn nhiệm vụ thì câu được tính vào nhiệm vụ đó; tự do thì không gửi taskId
      ...(selectedTask ? { taskId: selectedTask.taskId } : {}),
    });
  };

  const fieldStyle = { color: TEXT_HEADING, background: SURFACE_PAGE, border: `1px solid ${BORDER_LIGHT}` };
  const focusField = (e) => { e.target.style.borderColor = ACCENT; e.target.style.background = '#FFFFFF'; };
  const blurField = (e) => { e.target.style.borderColor = BORDER_LIGHT; e.target.style.background = SURFACE_PAGE; };

  // Ô câu: nhãn + bộ đếm từ phía trên, textarea, 3 tiêu chí ngay bên dưới
  const sentenceField = (id, label, value, setValue, placeholder, result) => (
    <div>
      <div className="flex items-baseline justify-between mb-1.5 [@media(min-height:900px)]:mb-2">
        <label htmlFor={id} className="type-label" style={{ color: TEXT_HEADING }}>{label}</label>
        <span
          className="type-caption tabular-nums"
          style={{ color: result.rules[0].ok ? CHIP_SUCCESS_TEXT : result.words > SENTENCE_MAX_WORDS ? WARNING : TEXT_FAINT }}
        >
          {result.words}/{SENTENCE_MAX_WORDS} từ
        </span>
      </div>
      <textarea
        id={id}
        rows={2}
        value={value}
        onChange={(e) => setValue(e.target.value)}
        placeholder={placeholder}
        className="block w-full h-11 [@media(min-height:900px)]:h-[72px] px-3 py-2 text-body leading-relaxed font-regular rounded-xl outline-none resize-none transition-all placeholder:font-regular"
        style={fieldStyle}
        onFocus={focusField}
        onBlur={blurField}
      />
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 mt-1.5 [@media(min-height:900px)]:mt-2">
        {result.rules.map((r) => (
          <RuleItem key={r.label} ok={r.ok} touched={!result.empty} label={r.label} />
        ))}
      </div>
    </div>
  );

  return (
    <div className="max-w-4xl mx-auto -mt-2 text-left font-sans space-y-3">

      <div>
        <p className="type-ui" style={{ color: TEXT_BODY }}>
          Viết một câu tiếng Việt có xen từ tiếng Anh và câu tiếng Việt tương đương. Không cần gắn thẻ, hệ thống tự gắn.
        </p>
      </div>

      {!isLoadingProgress && (
        <ContributionTaskBar
          tasks={contributionTasks}
          value={selectValue}
          onChange={setSelectedTaskId}
          selectedTask={selectedTask}
        />
      )}

      {/* Form dọc: Chủ đề → 2 câu */}
      <div className="rounded-2xl overflow-hidden" style={{ background: '#FFFFFF', border: `1px solid ${BORDER_LIGHT}`, boxShadow: '0 1px 3px rgba(16,17,20,0.04)' }}>

        {/* Chủ đề */}
        <div className="px-4 sm:px-5 py-2 [@media(min-height:900px)]:py-3.5 border-b" style={{ borderColor: BORDER_LIGHT }}>
          {isLoadingTopics ? (
            <Loading text="Đang tải chủ đề..." className="py-4" />
          ) : isTopicsError ? (
            <ErrorState message={topicsError.message} onRetry={refetchTopics} className="py-4" />
          ) : (
            <RadioGroup
              label="Chủ đề của câu"
              options={selectedTask ? [selectedTask.domain] : topics.map((t) => t.code)}
              value={category}
              onChange={setSelectedTopic}
              renderLabel={topicName}
              disabled={Boolean(selectedTask)}
            />
          )}
        </div>

        <div className="px-4 sm:px-5 py-2 space-y-2 [@media(min-height:900px)]:py-3.5 [@media(min-height:900px)]:space-y-3">
          {sentenceField('contribution-cs', 'Câu Việt-Anh', csTranscript, setCsTranscript,
            'Ví dụ: Bạn gửi file này qua email giúp mình nhé.', cs)}
          {sentenceField('contribution-vi', 'Câu tiếng Việt tương đương', viEquivalent, setViEquivalent,
            'Ví dụ: Bạn gửi tệp này qua thư điện tử giúp mình nhé.', vi)}
        </div>

        <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 px-4 sm:px-5 py-2 [@media(min-height:900px)]:py-3 border-t" style={{ background: SURFACE_PAGE, borderColor: BORDER_LIGHT }}>
          <span className="type-label" aria-live="polite" style={{ color: allValid ? CHIP_SUCCESS_TEXT : TEXT_BODY }}>
            Đã đạt {passedCount}/{totalRules} tiêu chuẩn
          </span>
          <div className="flex items-center gap-2.5 shrink-0">
            {hasContent && (
              <button
                onClick={resetForm}
                className="px-3.5 py-2.5 rounded-xl text-ui font-label flex items-center gap-1.5 transition-all"
                style={{ background: '#FFFFFF', border: `1px solid ${BORDER_LIGHT}`, color: TEXT_HEADING }}
                onMouseEnter={(e) => { e.currentTarget.style.borderColor = CHIP_DANGER_BORDER; e.currentTarget.style.background = CHIP_DANGER_BG; e.currentTarget.style.color = CHIP_DANGER_TEXT; }}
                onMouseLeave={(e) => { e.currentTarget.style.borderColor = BORDER_LIGHT; e.currentTarget.style.background = '#FFFFFF'; e.currentTarget.style.color = TEXT_HEADING; }}
              >
                <Trash2 className="w-4 h-4" /> Xoá hết
              </button>
            )}
            <button
              onClick={handleSubmit}
              disabled={!allValid || isSubmitting}
              className="flex-1 sm:flex-none px-4 py-2.5 text-white font-label text-ui rounded-xl flex items-center justify-center gap-2 transition-all"
              style={{
                background: allValid ? ACCENT : '#DCD9CE',
                cursor: allValid ? 'pointer' : 'not-allowed',
                boxShadow: allValid ? `0 10px 24px ${ACCENT}40` : 'none',
              }}
            >
              <Send className="w-4 h-4" />
              {isSubmitting ? 'Đang gửi...' : allValid ? 'Gửi đóng góp để duyệt' : 'Hoàn thành các tiêu chuẩn để gửi'}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}
