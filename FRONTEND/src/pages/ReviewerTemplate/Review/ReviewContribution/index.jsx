import { useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { keepPreviousData, useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query';
import { CheckCircle2, XCircle, X, AlertTriangle, ArrowRight, ArrowLeft, ClipboardCheck, Check, ChevronDown, Plus, FolderKanban, Inbox, Pencil, Trash2 } from 'lucide-react';
import { toast } from 'sonner';
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT, AUDIO_PRIMARY } from '../../../../constants/theme'; // ACCENT = xanh lá thương hiệu, AUDIO_PRIMARY = màu phần tiếng Anh
import Pagination from '../../../../components/Pagination/Pagination';
import CodeSwitchText from '../../../../components/CodeSwitchText/CodeSwitchText';
import Loading from '../../../../components/Loading/Loading';
import ErrorState from '../../../../components/ErrorState/ErrorState';
import { getReviewerProgressApi, getReviewerProposalsApi, resolveProposalApi, getReviewerContributionsApi } from '../../../../services/reviewerApi';
import { getScriptDetailApi, getScriptErrorReasonsApi, reviewScriptApi } from '../../../../services/scriptApi';
import { getTopicsApi } from '../../../../services/configApi';
import {
  GET_REVIEWER_PROGRESS_API,
  GET_REVIEWER_PROPOSALS_API,
  RESOLVE_PROPOSAL_API,
  GET_TOPICS_API,
  GET_REVIEWER_CONTRIBUTION_HISTORY_API,
  GET_REVIEWER_CONTRIBUTIONS_API,
  GET_SCRIPT_DETAIL_API,
  GET_SCRIPT_ERROR_REASONS_API,
  REVIEW_SCRIPT_API,
} from '../../../../utils/queryKey';
import { reviewTaskType } from '../../../../utils/reviewTask';

const PAGE_SIZE = 10;

// Nhãn loại đề xuất (kind của API)
const PROPOSAL_KIND = {
  Report: { label: 'Báo lỗi', bg: '#FFF4E5', text: '#8B5E0F' },
  Edit: { label: 'Đề xuất sửa', bg: '#EAF7EF', text: '#1F5C3F' },
};
const CONTRIBUTION_TAG = { label: 'Đóng góp', bg: '#E6F0FE', text: '#1E40AF' };

// Số dòng nghĩa từ tối đa khi API không cho biết số từ tiếng Anh
const MAX_EN_WORDS = 3;

// "2026-10-17T02:58:00Z" -> "17/10/2026 - 09:58" (giờ máy người dùng)
function formatDateTime(iso) {
  if (!iso) return '';
  const d = new Date(iso);
  const pad = (n) => String(n).padStart(2, '0');
  return `${pad(d.getDate())}/${pad(d.getMonth() + 1)}/${d.getFullYear()} - ${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

// Nhãn pill (VI-EN / VI) đứng đầu mỗi câu - đồng bộ với InlineLabel bên trang Kiểm duyệt ghi âm.
function InlineLabel({ variant, className = 'h-4' }) {
  return (
    <span
      className={`text-tag font-emphasis w-9 text-center shrink-0 rounded inline-flex items-center justify-center ${className}`}
      style={variant === 'cs'
        ? { background: `${AUDIO_PRIMARY}1A`, color: AUDIO_PRIMARY, letterSpacing: '0.02em' }
        : { background: '#F0EEE6', color: '#6E7078', letterSpacing: '0.02em' }}
    >
      {variant === 'cs' ? 'VI-EN' : 'VI'}
    </span>
  );
}

const toPairs = (alignment = []) => alignment.map(({ source, target }) => ({ source, target }));

// Bản sẽ lưu điền sẵn từ một câu của API ({ csContent, viContent, alignment })
// Ô "Câu" (csPlain / viPlain) và ô "Có thẻ" (cs / vi) sửa độc lập, không ô nào tự đổi theo ô kia
const draftOf = (sentence) => ({
  cs: sentence?.csContent ?? '',
  vi: sentence?.viContent ?? '',
  csPlain: sentence?.csPlain ?? plainOf(sentence?.csContent ?? ''),
  viPlain: sentence?.viPlain ?? plainOf(sentence?.viContent ?? ''),
  pairs: toPairs(sentence?.alignment),
});

// alignment gửi lên API
const alignmentOf = (pairs) =>
  pairs.map(({ source, target }) => ({
    source: source.trim(),
    source_lang: 'en',
    target: target.trim(),
    target_lang: 'vi',
    relation: 'semantic_equivalent',
  }));

// So nội dung ô "Câu" với ô "Có thẻ" (bỏ thẻ, không tính khoảng trắng quanh dấu câu)
const comparable = (text) => plainOf(text).normalize('NFC').replace(/\s*([^\p{L}\p{N}\p{M}\s])\s*/gu, '$1');
const sameText = (plain, tagged) => comparable(plain) === comparable(tagged);

// Kiểm tra bản sẽ lưu: đủ thẻ và các ô đã nhập - reviewer toàn quyền sửa nội dung.
// API chỉ nhận câu có thẻ -> hai ô phải khớp, nếu không phần sửa ở ô "Câu" sẽ mất mà không ai biết
function fixChecks(draft) {
  const cs = draft.cs.trim();
  const vi = draft.vi.trim();
  return [
    { ok: /^\[(vi|en)\]/.test(cs) && cs.includes('[vi]') && cs.includes('[en]'), label: 'Câu Việt-Anh bắt đầu bằng thẻ và có đủ [vi], [en]' },
    { ok: vi.startsWith('[vi]') && !vi.includes('[en]'), label: 'Câu tiếng Việt bắt đầu bằng [vi] và không có [en]' },
    { ok: sameText(draft.csPlain, cs), label: 'Câu Việt-Anh: ô “Câu” và ô “Có thẻ” cùng nội dung' },
    { ok: sameText(draft.viPlain, vi), label: 'Câu tiếng Việt: ô “Câu” và ô “Có thẻ” cùng nội dung' },
    { ok: draft.pairs.length > 0 && draft.pairs.every((p) => p.source.trim() && p.target.trim()), label: 'Mỗi dòng nghĩa từ có đủ từ tiếng Anh và nghĩa tiếng Việt' },
  ];
}

// Câu thường suy ra từ câu gắn nhãn: bỏ thẻ [vi]/[en] và gộp khoảng trắng
const plainOf = (tagged) => tagged.replace(/\[(vi|en)\]/g, ' ').replace(/\s+/g, ' ').trim();

// Gắn thẻ tạm cho câu Việt-Anh thường để tô màu từ tiếng Anh (từ có trong Nghĩa từ -> [en]). Chỉ để hiển thị, không lưu.
const wordKey = (w) => w.toLowerCase().replace(/^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$/gu, '');
function retagCs(plain, pairs) {
  const words = plain.trim().split(/\s+/).filter(Boolean);
  const sources = pairs.map((p) => p.source.trim().split(/\s+/).map(wordKey)).filter((ws) => ws[0]).sort((a, b) => b.length - a.length);
  const segments = []; // [{ lang, words }]
  const push = (lang, ws) => {
    const last = segments[segments.length - 1];
    if (last?.lang === lang) last.words.push(...ws);
    else segments.push({ lang, words: [...ws] });
  };
  for (let i = 0; i < words.length;) {
    const hit = sources.find((src) => src.every((w, k) => wordKey(words[i + k] ?? '') === w));
    if (hit) { push('en', words.slice(i, i + hit.length)); i += hit.length; }
    else { push('vi', [words[i]]); i += 1; }
  }
  return segments.map((seg) => `[${seg.lang}]${seg.words.join(' ')}`).join(' ');
}

// Đánh dấu từ khác bản gốc (so khớp theo từ bằng dãy con chung dài nhất) -> tô nền chỗ vừa thay đổi
function diffWords(before, after) {
  const a = before.split(/\s+/).filter(Boolean);
  const b = after.split(/\s+/).filter(Boolean);
  const dp = Array.from({ length: a.length + 1 }, () => new Array(b.length + 1).fill(0));
  for (let i = a.length - 1; i >= 0; i -= 1) {
    for (let j = b.length - 1; j >= 0; j -= 1) dp[i][j] = a[i] === b[j] ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
  }
  const out = [];
  for (let i = 0, j = 0; j < b.length;) {
    if (i < a.length && a[i] === b[j]) { out.push({ word: b[j], changed: false }); i += 1; j += 1; }
    else if (i < a.length && dp[i + 1][j] >= dp[i][j + 1]) i += 1;
    else { out.push({ word: b[j], changed: true }); j += 1; }
  }
  return out;
}

/** Một câu = 1 khung như ô nhập: dòng "Câu" (câu thường) + dòng "Có thẻ". Bấm vào dòng nào thì dòng đó thành ô gõ,
 *  dòng có thẻ tô nền chỗ khác với câu trong kho. coloredPlain: câu thường kèm thẻ để tô màu từ tiếng Anh. */
// readOnly: chỉ xem (câu đóng góp) - cùng khung nhưng không bút chì, không bấm để sửa
function SentenceFields({ variant, aria, plain, tagged, coloredPlain = tagged, originalTagged, onPlainChange, onTaggedChange, readOnly = false }) {
  const [editing, setEditing] = useState(null); // 'plain' | 'tagged' | null
  const caretToEnd = (e) => { const n = e.target.value.length; e.target.setSelectionRange(n, n); };

  const row = (kind) => {
    const isPlain = kind === 'plain';
    const active = editing === kind;
    const text = isPlain ? plain : tagged;
    const status = readOnly ? null : active
      ? <span className="type-caption text-[#1F5C3F] shrink-0 pt-1">Đang sửa</span>
      : <Pencil className="w-3.5 h-3.5 text-[#B7B4A9] group-hover/row:text-[#3FA66B] shrink-0 mt-1 transition-colors" />;
    const textClass = isPlain ? 'type-body text-[#16171C]' : 'font-mono text-[13px] leading-6 text-[#4A4C53]';
    return (
      <div className={`group/row flex items-start gap-2 px-3 py-2 ${isPlain ? 'bg-white' : 'bg-[#F9F8F4] border-t border-[#EEECE5]'}`}>
        <span className={`w-12 shrink-0 pt-1 type-caption ${active ? 'text-[#1F5C3F]' : 'text-[#9A9CA3]'}`}>{isPlain ? 'Câu' : 'Có thẻ'}</span>
        {active ? (
          <textarea
            autoFocus
            rows={1}
            value={text}
            onFocus={caretToEnd}
            onChange={(e) => (isPlain ? onPlainChange : onTaggedChange)(e.target.value)}
            onBlur={() => setEditing(null)}
            onKeyDown={(e) => { if (e.key === 'Escape') e.currentTarget.blur(); }}
            aria-label={`${aria} (${isPlain ? 'câu thường' : 'có thẻ'})`}
            className={`flex-1 min-w-0 field-sizing-content bg-transparent outline-none resize-none p-0 ${textClass}`}
          />
        ) : readOnly ? (
          <p className={`flex-1 min-w-0 break-words ${textClass}`}>
            {isPlain && variant === 'cs' && tagged ? <CodeSwitchText transcript={tagged} accent={AUDIO_PRIMARY} /> : text}
          </p>
        ) : (
          <button
            type="button"
            onClick={() => setEditing(kind)}
            aria-label={`Sửa ${aria.toLowerCase()} (${isPlain ? 'câu thường' : 'có thẻ'})`}
            className={`flex-1 min-w-0 text-left break-words cursor-text ${textClass}`}
          >
            {!text.trim() ? <span className="text-[#B7B4A9]">Bấm để nhập câu</span>
              : isPlain ? (variant === 'cs' ? <CodeSwitchText transcript={coloredPlain} accent={AUDIO_PRIMARY} /> : text)
                : originalTagged ? diffWords(originalTagged, tagged).map((t, i) => (
                  <span key={i}>{i > 0 && ' '}<span className={t.changed ? 'bg-[#FCEFC7] rounded-sm' : undefined}>{t.word}</span></span>
                )) : text}
          </button>
        )}
        {status}
      </div>
    );
  };

  return (
    <div className={`rounded-xl border overflow-hidden transition-all ${readOnly ? 'border-[#E5E2D8]' : editing ? 'border-[#3FA66B] ring-4 ring-[#3FA66B]/10' : 'border-[#D9D5CA] hover:border-[#BDB8AA]'}`}>
      {row('plain')}
      {row('tagged')}
    </div>
  );
}

/** Cùng bố cục với khung Đóng góp (Nội dung + Nghĩa từ) nhưng sửa được:
 *  mỗi dòng Câu / Có thẻ là một ô sửa riêng; nghĩa từ là các chip sửa được. */
function DraftEditor({ original, draft, onChange, showOriginal, maxWords }) {
  const updatePair = (i, key, value) => onChange({ pairs: draft.pairs.map((p, idx) => (idx === i ? { ...p, [key]: value } : p)) });
  return (
    <>
      <div>
        <div className="flex items-center gap-2 mb-2">
          <p className="type-label text-[#16171C]">Nội dung</p>
          <span className="inline-flex items-center gap-1 h-5 px-2 rounded-full type-caption bg-[#EDF7F0] text-[#1F5C3F]">
            <Pencil className="w-3 h-3" /> Bấm vào từng ô để sửa
          </span>
        </div>
        <div className="space-y-3">
          {[['cs', 'csContent', 'csPlain', 'Câu Việt-Anh sẽ lưu'], ['vi', 'viContent', 'viPlain', 'Câu tiếng Việt sẽ lưu']].map(([variant, key, plainKey, aria]) => (
            <div key={variant} className="flex items-start gap-2.5">
              <InlineLabel variant={variant} className="h-5 mt-2.5" />
              <div className="flex-1 min-w-0">
                <SentenceFields
                  variant={variant}
                  aria={aria}
                  plain={draft[plainKey]}
                  tagged={draft[variant]}
                  originalTagged={original?.[key]}
                  coloredPlain={sameText(draft[plainKey], draft[variant]) ? draft[variant] : retagCs(draft[plainKey], draft.pairs)}
                  onPlainChange={(value) => onChange({ [plainKey]: value })}
                  onTaggedChange={(value) => onChange({ [variant]: value })}
                />
                {/* Đề xuất sửa: còn hiện câu đang có trong kho để đối chiếu */}
                {showOriginal && original?.[key] && original[key] !== draft[variant].trim() && (
                  <p className="type-meta text-[#9A9CA3] mt-1 break-words"><span className="font-label">Trong kho:</span> {original[plainKey]}</p>
                )}
              </div>
            </div>
          ))}
        </div>
      </div>

      <div>
        <p className="type-label text-[#16171C] mb-2">
          Nghĩa từ <span className="font-regular text-[#9A9CA3]">· tối đa {maxWords} từ</span>
        </p>
        <div className="flex flex-wrap items-center gap-2">
          {draft.pairs.map((pair, i) => (
            <span
              key={i}
              className={`h-7 flex items-center gap-1.5 bg-[#F4F3EE] rounded-md pl-2 pr-1 border transition-colors focus-within:border-[#3FA66B] focus-within:bg-white ${pair.source.trim() && pair.target.trim() ? 'border-transparent' : 'border-[#E0564F]'}`}
            >
              <input
                type="text"
                value={pair.source}
                onChange={(e) => updatePair(i, 'source', e.target.value)}
                placeholder="từ tiếng Anh"
                aria-label={`Từ tiếng Anh ${i + 1}`}
                className="field-sizing-content min-w-[3ch] bg-transparent outline-none type-ui font-mono placeholder:text-[#B7B4A9]"
                style={{ color: AUDIO_PRIMARY }}
              />
              <ArrowRight className="w-3 h-3 text-[#B7B4A9] shrink-0" />
              <input
                type="text"
                value={pair.target}
                onChange={(e) => updatePair(i, 'target', e.target.value)}
                placeholder="nghĩa tiếng Việt"
                aria-label={`Nghĩa tiếng Việt ${i + 1}`}
                className="field-sizing-content min-w-[3ch] bg-transparent outline-none type-ui text-[#16171C] placeholder:text-[#B7B4A9]"
              />
              <button
                type="button"
                onClick={() => onChange({ pairs: draft.pairs.filter((_, idx) => idx !== i) })}
                aria-label={`Xoá nghĩa từ ${i + 1}`}
                className="w-5 h-5 rounded flex items-center justify-center text-[#9A9CA3] hover:bg-[#FDEAEA] hover:text-[#C63B3B] transition-colors cursor-pointer"
              >
                <X className="w-3 h-3" />
              </button>
            </span>
          ))}
          {draft.pairs.length < maxWords && (
            <button
              type="button"
              onClick={() => onChange({ pairs: [...draft.pairs, { source: '', target: '' }] })}
              className="h-7 px-2 rounded-md border border-dashed border-[#CFCBBF] flex items-center gap-1 type-label hover:bg-[#F7F5EF] cursor-pointer"
              style={{ color: ACCENT }}
            >
              <Plus className="w-3.5 h-3.5" /> Thêm từ
            </button>
          )}
        </div>
      </div>

      {/* Kiểm tra - luôn hiện đủ các mục: đạt tick xanh, chưa đạt dấu x đỏ */}
      <ul className="space-y-1">
        {fixChecks(draft).map((c) => (
          <li key={c.label} className={`flex items-center gap-1.5 type-label ${c.ok ? 'text-[#1F5C3F]' : 'text-[#C63B3B]'}`}>
            <span className={`w-3.5 h-3.5 rounded-full flex items-center justify-center shrink-0 ${c.ok ? 'bg-[#3FA66B]' : 'bg-[#E0564F]'}`}>
              {c.ok ? <Check className="w-2.5 h-2.5 text-white" strokeWidth={3.5} /> : <X className="w-2.5 h-2.5 text-white" strokeWidth={3.5} />}
            </span>
            {c.label}
          </li>
        ))}
      </ul>
    </>
  );
}

/** Nội dung câu chỉ xem - đủ 4 câu của API (VI-EN thường + gắn nhãn, VI thường + gắn nhãn) + nghĩa từ. */
function SentenceView({ sentence }) {
  return (
    <>
      {sentence.semanticWarning && (
        <p className="type-ui rounded-md bg-amber-50 px-3 py-2 text-amber-900">
          {sentence.semanticWarning}
        </p>
      )}
      <div>
        <p className="type-label text-[#16171C] mb-2">Nội dung</p>
        {/* Cùng khung với phần Báo lỗi nhưng chỉ xem */}
        <div className="space-y-3">
          {[['cs', sentence.csPlain, sentence.csContent, 'Câu Việt-Anh'], ['vi', sentence.viPlain, sentence.viContent, 'Câu tiếng Việt']].map(([variant, plain, tagged, aria]) => (
            <div key={variant} className="flex items-start gap-2.5">
              <InlineLabel variant={variant} className="h-5 mt-2.5" />
              <div className="flex-1 min-w-0">
                <SentenceFields readOnly variant={variant} aria={aria} plain={plain ?? plainOf(tagged ?? '')} tagged={tagged ?? ''} />
              </div>
            </div>
          ))}
        </div>
      </div>
      {sentence.alignment?.length > 0 && (
        <div>
          <p className="type-label text-[#16171C] mb-2">Nghĩa từ</p>
          <div className="flex flex-wrap gap-2">
            {sentence.alignment.map((a, i) => (
              <span key={i} className="h-7 flex items-center gap-1.5 bg-[#F4F3EE] rounded-md px-2">
                <span className="type-ui font-mono" style={{ color: AUDIO_PRIMARY }}>{a.source}</span>
                <ArrowRight className="w-3 h-3 text-[#B7B4A9] shrink-0" />
                <span className="type-ui text-[#16171C]">{a.target}</span>
              </span>
            ))}
          </div>
        </div>
      )}
    </>
  );
}

function ActionButtons({ onReject, onApprove, approveLabel = 'Duyệt', blockedText, disabled, extra }) {
  return (
    <div className="shrink-0 flex items-center gap-1.5">
      {blockedText && <span className="type-meta text-[#C63B3B] mr-1">{blockedText}</span>}
      <button onClick={onReject} disabled={disabled} className="h-7 px-2.5 rounded-lg type-label flex items-center gap-1 bg-white border border-[#E5E2D8] text-[#C63B3B] hover:bg-[#FDEAEA] hover:border-[#F3C9C9] transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed">
        <XCircle className="w-3.5 h-3.5" /> Từ chối
      </button>
      {extra}
      <button
        onClick={onApprove}
        disabled={disabled || Boolean(blockedText)}
        className="h-7 px-2.5 rounded-lg type-label flex items-center gap-1 bg-[#2F855A] border border-[#2F855A] text-white hover:bg-[#276749] hover:border-[#276749] transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
      >
        <CheckCircle2 className="w-3.5 h-3.5" /> {approveLabel}
      </button>
    </div>
  );
}

function EmptyDone({ text }) {
  return (
    <div className="flex-1 flex flex-col items-center justify-center gap-2 text-center p-6">
      <CheckCircle2 className="w-9 h-9 text-[#3FA66B]" />
      <p className="font-label text-[#16171C] text-body">{text}</p>
      <p className="text-[#9A9CA3] text-meta">Các câu đã thao tác sẽ được ghi nhận tại mục Lịch sử kiểm duyệt.</p>
    </div>
  );
}

export default function ReviewContribution() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();

  // Call API lấy nhiệm vụ duyệt đang giao. Mặc định "Duyệt tự do" (không ?taskId=): không tiến độ, không tính vào nhiệm vụ nào;
  // chọn một nhiệm vụ thì hiện tiến độ và kết quả báo lỗi được tính vào chỉ tiêu nhiệm vụ đó
  const { data: progress, isLoading: isLoadingProgress } = useQuery({ queryKey: [GET_REVIEWER_PROGRESS_API], queryFn: getReviewerProgressApi });
  // Nhiệm vụ đóng góp và nhiệm vụ câu báo lỗi (ghi âm / hội thoại có trang riêng)
  const activeTasks = progress?.activeTasks ?? [];
  const contributionTasks = activeTasks.filter((t) => reviewTaskType(t) === 'contribution');
  const reportTasks = activeTasks.filter((t) => reviewTaskType(t) === 'report');
  const urlTaskId = searchParams.get('taskId');
  const selectedTask = [...contributionTasks, ...reportTasks].find((t) => String(t.taskId) === urlTaskId) ?? null;
  const isReportTask = reportTasks.includes(selectedTask);
  // Có ?taskId= thì đợi biết đó là nhiệm vụ gì rồi mới tải danh sách
  const scopeReady = !urlTaskId || !isLoadingProgress;
  // Nhiệm vụ đóng góp chỉ có câu đóng góp, nhiệm vụ câu báo lỗi chỉ có đề xuất, duyệt tự do có cả hai
  const showProposals = scopeReady && (!selectedTask || isReportTask);
  const showContributions = scopeReady && !isReportTask;
  const reviewTaskId = isReportTask ? selectedTask.taskId : undefined;
  // Task duyệt ghép cặp (vd. #320) trả contributionTaskId = task đóng góp gốc (#319);
  // API /api/reviewer/contributions chỉ nhận mã task đóng góp gốc, gửi mã task duyệt sẽ bị 403
  const taskId = isReportTask ? undefined : selectedTask?.contributionTaskId ?? selectedTask?.taskId; // undefined = duyệt tự do
  const FREE_MODE = 'free';

  // 1 danh sách chung: đề xuất (Báo lỗi / Đề xuất sửa) xếp trước, câu đóng góp xếp sau
  const [page, setPage] = useState(1);
  const [selectedKey, setSelectedKey] = useState(null); // 'p-<proposalId>' | 's-<scriptId>'
  const [drafts, setDrafts] = useState({}); // bản sẽ lưu của từng đề xuất, giữ lại khi chuyển qua lại

  // ---------- Popup từ chối ----------
  const [rejectTarget, setRejectTarget] = useState(null); // { type: 'proposal' | 'script', item }
  const [rejectReasonCode, setRejectReasonCode] = useState('');
  const [rejectComment, setRejectComment] = useState('');

  // Call API lấy danh sách chủ đề (hiện tên chủ đề từ mã domain)
  const { data: topics = [] } = useQuery({ queryKey: [GET_TOPICS_API], queryFn: getTopicsApi, staleTime: Infinity });
  const topicName = (code) => topics.find((t) => t.code === code)?.name ?? code;

  // Call API lấy tổng số của 2 hàng chờ -> ghép 2 API thành 1 danh sách phân trang.
  const proposalCountQuery = useQuery({
    queryKey: [GET_REVIEWER_PROPOSALS_API, reviewTaskId ?? 'free', 'count'],
    queryFn: () => getReviewerProposalsApi({ reviewTaskId, page: 1, pageSize: 1 }),
    enabled: showProposals,
  });
  const contributionCountQuery = useQuery({
    queryKey: [GET_REVIEWER_CONTRIBUTIONS_API, taskId ?? 'free', 'count'],
    queryFn: () => getReviewerContributionsApi({ taskId, page: 1, pageSize: 1 }),
    enabled: showContributions,
  });
  const countsReady = scopeReady && Boolean((!showProposals || proposalCountQuery.data) && (!showContributions || contributionCountQuery.data));
  const proposalTotal = showProposals ? proposalCountQuery.data?.total ?? 0 : 0;
  const contributionTotal = showContributions ? contributionCountQuery.data?.total ?? 0 : 0;
  const totalPages = Math.max(1, Math.ceil((proposalTotal + contributionTotal) / PAGE_SIZE));

  // Vị trí trang hiện tại trong danh sách chung
  const start = (page - 1) * PAGE_SIZE;
  const proposalsOnPage = Math.min(PAGE_SIZE, Math.max(0, proposalTotal - start));
  const contributionOffset = Math.max(0, start - proposalTotal);
  const contributionsNeeded = PAGE_SIZE - proposalsOnPage;

  // Call API lấy trang đề xuất (cùng cỡ trang nên trang N của danh sách chung = trang N của đề xuất)
  const proposalQuery = useQuery({
    queryKey: [GET_REVIEWER_PROPOSALS_API, reviewTaskId ?? 'free', page],
    queryFn: () => getReviewerProposalsApi({ reviewTaskId, page, pageSize: PAGE_SIZE }),
    enabled: countsReady && proposalsOnPage > 0,
    placeholderData: keepPreviousData,
  });

  // Call API lấy câu đóng góp lấp phần còn lại của trang (có thể vắt qua 2 trang của API)
  const contributionPages = countsReady && contributionsNeeded > 0 && contributionOffset < contributionTotal
    ? [...new Set([
      Math.floor(contributionOffset / PAGE_SIZE) + 1,
      Math.floor((contributionOffset + contributionsNeeded - 1) / PAGE_SIZE) + 1,
    ])]
    : [];
  const contributionQueries = useQueries({
    queries: contributionPages.map((n) => ({
      queryKey: [GET_REVIEWER_CONTRIBUTIONS_API, taskId ?? 'free', n],
      queryFn: () => getReviewerContributionsApi({ taskId, page: n, pageSize: PAGE_SIZE }),
      placeholderData: keepPreviousData,
    })),
  });

  const proposals = proposalsOnPage > 0 ? (proposalQuery.data?.items ?? []).slice(0, proposalsOnPage) : [];
  const skipInFirstPage = contributionPages.length ? contributionOffset - (contributionPages[0] - 1) * PAGE_SIZE : 0;
  const scripts = contributionQueries
    .flatMap((q) => q.data?.items ?? [])
    .slice(skipInFirstPage, skipInFirstPage + contributionsNeeded);

  const items = [
    ...proposals.map((p) => ({ key: `p-${p.proposalId}`, type: 'proposal', data: p })),
    ...scripts.map((s) => ({ key: `s-${s.scriptId}`, type: 'script', data: s })),
  ];
  const current = items.find((it) => it.key === selectedKey) ?? items[0] ?? null;
  const selected = current?.type === 'proposal' ? current.data : null;
  const script = current?.type === 'script' ? current.data : null;

  const listQueries = [proposalCountQuery, contributionCountQuery, proposalQuery, ...contributionQueries];
  const isLoadingList = !scopeReady || listQueries.some((q) => q.isLoading);
  const listError = listQueries.find((q) => q.isError)?.error;
  const refetchList = () => {
    queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROPOSALS_API] });
    queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_CONTRIBUTIONS_API] });
  };

  // Call API lấy chi tiết câu đóng góp đang chọn - danh sách không kèm nghĩa từ (alignment)
  const { data: scriptDetail } = useQuery({
    queryKey: [GET_SCRIPT_DETAIL_API, script?.scriptId],
    queryFn: () => getScriptDetailApi(script.scriptId),
    enabled: Boolean(script?.scriptId),
  });

  // Call API lấy lý do lỗi câu - chỉ khi từ chối câu đóng góp
  const { data: errorReasons = [] } = useQuery({
    queryKey: [GET_SCRIPT_ERROR_REASONS_API],
    queryFn: getScriptErrorReasonsApi,
    enabled: rejectTarget?.type === 'script',
    staleTime: Infinity,
  });

  const draft = selected ? drafts[selected.proposalId] ?? draftOf(selected.proposed ?? selected.original) : null;
  const failedChecks = draft ? fixChecks(draft).filter((c) => !c.ok) : [];
  const updateDraft = (patch) => setDrafts((prev) => ({ ...prev, [selected.proposalId]: { ...draft, ...patch } }));

  const closeReject = () => {
    setRejectTarget(null);
    setRejectReasonCode('');
    setRejectComment('');
  };

  // Mục vừa xử lý rời hàng chờ -> chọn mục kế tiếp trong danh sách chung
  const selectNextAfter = (key) => {
    const idx = items.findIndex((it) => it.key === key);
    setSelectedKey((items[idx + 1] ?? items[idx - 1])?.key ?? null);
  };

  // Mutation chốt đề xuất (duyệt / từ chối)
  const { mutate: resolveProposal, isPending: isResolving } = useMutation({
    mutationKey: [RESOLVE_PROPOSAL_API],
    mutationFn: resolveProposalApi,
    onSuccess: (_, variables) => {
      selectNextAfter(`p-${variables.proposalId}`);
      toast.success({ Accepted: 'Đã duyệt và cập nhật câu.', Rejected: 'Đã từ chối đề xuất.', Deleted: 'Đã xoá câu khỏi kho.' }[variables.decision]);
      closeReject();
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROPOSALS_API] });
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_CONTRIBUTION_HISTORY_API] });
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROGRESS_API] });
    },
    // 409 đã có người chốt, 422 bản chốt sai luật, chưa được phân chủ đề... -> hiện đúng câu backend trả
    onError: (error) => {
      toast.error(error.message);
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROPOSALS_API] });
    },
  });

  // Mutation duyệt nội dung câu đóng góp (Chấp nhận / Từ chối)
  const { mutate: reviewScript, isPending: isReviewing } = useMutation({
    mutationKey: [REVIEW_SCRIPT_API],
    mutationFn: reviewScriptApi,
    onSuccess: (_, variables) => {
      selectNextAfter(`s-${variables.scriptId}`);
      closeReject();
      toast.success(variables.action === 'Accepted' ? 'Đã duyệt câu đóng góp.' : 'Đã từ chối câu.');
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_CONTRIBUTIONS_API] });
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_CONTRIBUTION_HISTORY_API] });
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_PROGRESS_API] });
    },
    // 403 câu thuộc lô người khác, 409 đã có người duyệt... -> hiện đúng câu backend trả, tải lại danh sách
    onError: (error) => {
      toast.error(error.message);
      queryClient.invalidateQueries({ queryKey: [GET_REVIEWER_CONTRIBUTIONS_API] });
    },
  });

  const handleApproveProposal = () => {
    if (!selected || failedChecks.length) return;
    resolveProposal({
      proposalId: selected.proposalId,
      decision: 'Accepted',
      // Câu báo lỗi phải chốt kèm đúng nhiệm vụ chứa nó, kể cả khi mở từ Duyệt tự do
      reviewTaskId: selected.reviewTaskId ?? undefined,
      appliedCsContent: draft.cs.trim(),
      appliedViContent: draft.vi.trim(),
      appliedAlignment: alignmentOf(draft.pairs),
    });
  };

  const handleApproveScript = () => {
    if (!script) return;
    reviewScript({ scriptId: script.scriptId, action: 'Accepted' });
  };

  const handleRejectSubmit = (e) => {
    e.preventDefault();
    if (!rejectTarget) return;
    if (rejectTarget.type === 'delete') {
      // Xoá câu: câu chuyển deactivated, rời mọi hàng đợi; lý do không bắt buộc
      resolveProposal({ proposalId: rejectTarget.item.proposalId, decision: 'Deleted', comment: rejectComment.trim() || null, reviewTaskId: rejectTarget.item.reviewTaskId ?? undefined });
    } else if (rejectTarget.type === 'proposal') {
      // Từ chối đề xuất: bắt buộc ghi lý do, câu giữ nguyên
      resolveProposal({ proposalId: rejectTarget.item.proposalId, decision: 'Rejected', comment: rejectComment.trim(), reviewTaskId: rejectTarget.item.reviewTaskId ?? undefined });
    } else {
      // Từ chối câu đóng góp: bắt buộc mã lỗi từ GET /api/script-error-reasons
      reviewScript({ scriptId: rejectTarget.item.scriptId, action: 'Rejected', errorReasonCode: rejectReasonCode, comment: rejectComment.trim() || null });
    }
  };

  const rejectSentence = rejectTarget?.type === 'delete' ? rejectTarget.item.original
    : rejectTarget?.type === 'proposal' ? rejectTarget.item.proposed ?? rejectTarget.item.original : rejectTarget?.item;
  const isDelete = rejectTarget?.type === 'delete';

  return (
    <div className="h-full min-h-0 flex flex-col gap-2.5 text-left font-sans">

      {/* ================= THANH ĐẦU TRANG ================= */}
      <div className="shrink-0 bg-white rounded-2xl border border-[#E5E2D8] px-3.5 py-2.5 flex flex-wrap items-center gap-x-4 gap-y-2">
        <div className="flex items-center gap-2 min-w-0 flex-1">
          <div className="w-6 h-6 rounded-lg flex items-center justify-center shrink-0" style={{ background: `${ACCENT}1A` }}>
            <ClipboardCheck className="w-3.5 h-3.5" style={{ color: ACCENT }} />
          </div>
          {selectedTask
            ? <FolderKanban className="w-3.5 h-3.5 text-[#9A9CA3] shrink-0" />
            : <Inbox className="w-3.5 h-3.5 text-[#9A9CA3] shrink-0" />}
          {/* Ô chọn rộng cố định, tên dài thì cắt "..." -> đổi nhiệm vụ không làm thanh giãn ngang */}
          <div className="relative w-[260px] max-w-[60vw] shrink-0">
          <select
            value={selectedTask?.taskId ?? FREE_MODE}
            onChange={(e) => { setSearchParams(e.target.value === FREE_MODE ? {} : { taskId: e.target.value }); setPage(1); setSelectedKey(null); }}
            aria-label="Chọn chế độ duyệt"
            title={selectedTask?.description || 'Duyệt tự do'}
            className="w-full appearance-none truncate type-label border border-[#E5E2D8] rounded-lg pl-2 pr-7 py-1 bg-white text-[#16171C] outline-none focus:border-[#16A34A] cursor-pointer"
          >
            <option value={FREE_MODE}>Duyệt tự do</option>
            {[['Nhiệm vụ đóng góp', contributionTasks], ['Nhiệm vụ câu báo lỗi', reportTasks]].map(([label, group]) => group.length > 0 && (
              <optgroup key={label} label={label}>
                {group.map((t) => <option key={t.taskId} value={t.taskId}>{t.description || `Nhiệm vụ #${t.taskId}`}</option>)}
              </optgroup>
            ))}
          </select>
          <ChevronDown className="w-3.5 h-3.5 absolute right-2 top-1/2 -translate-y-1/2 pointer-events-none text-[#6E7078]" />
          </div>
          <p className="type-meta text-[#9A9CA3] truncate min-w-0 hidden sm:block">
            {selectedTask ? `${isReportTask ? 'Câu báo lỗi' : 'Câu đóng góp'} của nhiệm vụ · tính vào tiến độ` : 'Câu đóng góp và báo lỗi · không tính vào nhiệm vụ nào'}
          </p>
        </div>
        <button onClick={() => navigate('/reviewer/task')} className="ml-auto type-label flex items-center gap-1.5 hover:underline shrink-0 whitespace-nowrap cursor-pointer" style={{ color: ACCENT }}>
          <ArrowLeft className="w-3.5 h-3.5" /> Về danh sách nhiệm vụ
        </button>
      </div>

      {isLoadingList ? <Loading /> : listError ? <ErrorState message={listError.message} onRetry={refetchList} /> : (
        <div className="flex-1 min-h-0 grid gap-2.5 lg:grid-cols-[minmax(280px,0.34fr)_minmax(0,0.66fr)]">
          <aside className="min-h-[300px] bg-white rounded-2xl border border-[#E5E2D8] flex flex-col overflow-hidden" aria-label="Hàng chờ duyệt câu">
            {/* Tiến độ nhiệm vụ đang chọn - cùng kiểu trang Duyệt ghi âm */}
            {selectedTask && (
              <div className="shrink-0 px-3.5 pt-3 pb-3 border-b border-[#F0EEE6]">
                <div className="flex items-baseline justify-between">
                  <p className="type-label text-[#6E7078]">Tiến độ</p>
                  <p className="type-meta text-[#9A9CA3]">
                    <span className="font-emphasis text-[#16171C]">{selectedTask.done}</span>/{selectedTask.targetQty} đã xử lý
                    {selectedTask.isOverdue && <span className="ml-1.5 text-[#C63B3B]">· Trễ hạn</span>}
                  </p>
                </div>
                <div className="mt-2 h-1.5 bg-[#F0EEE6] rounded-full overflow-hidden">
                  <div className="h-full rounded-full transition-all duration-300" style={{ width: `${Math.min(100, selectedTask.percent ?? 0)}%`, background: ACCENT }} />
                </div>
              </div>
            )}
            {/* Luôn chia đúng PAGE_SIZE ô cao bằng nhau lấp đầy cột -> 10 câu vừa 1 màn hình; màn quá thấp (ô < 44px) mới cuộn */}
            <ul className="flex-1 min-h-0 grid grid-cols-[minmax(0,1fr)] gap-0.5 p-1.5 [@media(max-height:820px)]:gap-0 [@media(max-height:820px)]:p-1 overflow-auto" style={{ gridTemplateRows: `repeat(${PAGE_SIZE}, minmax(44px, 1fr))` }} aria-label="Danh sách câu chờ duyệt">
              {[...items, ...Array(Math.max(0, PAGE_SIZE - items.length)).fill(null)].map((it, i) => {
                if (!it) {
                  return (
                    <li key={`empty-${i}`} aria-hidden={items.length > 0 || i > 0} className="flex items-center justify-center type-meta text-[#9A9CA3]">
                      {items.length === 0 && i === 0 && 'Không có câu nào đang chờ duyệt.'}
                    </li>
                  );
                }
                const isProposal = it.type === 'proposal';
                const tag = isProposal ? PROPOSAL_KIND[it.data.kind] ?? PROPOSAL_KIND.Report : CONTRIBUTION_TAG;
                const name = isProposal ? it.data.proposerName : it.data.contributor?.fullName ?? '—';
                // Đề xuất: bản sửa (Edit) nếu có, không thì câu gốc (Report). Đóng góp: chính câu đó
                const sentence = isProposal ? it.data.proposed ?? it.data.original : it.data;
                const active = current?.key === it.key;
                // Câu đóng góp đã chia cho lô người khác (canReview: false) thì làm mờ
                const dimmed = !isProposal && !it.data.canReview && !active;
                return (
                  <li key={it.key} className="min-h-0 min-w-0">
                    <button
                      type="button"
                      onClick={() => setSelectedKey(it.key)}
                      className={`w-full h-full min-w-0 text-left px-2.5 rounded-lg border transition-colors cursor-pointer flex flex-col justify-center overflow-hidden ${active ? 'bg-[#EDF7F0] border-[#BFE3CB]' : 'border-transparent hover:bg-[#F7F5EF]'} ${dimmed ? 'opacity-55' : ''}`}
                    >
                      <span className="flex items-center gap-2 w-full min-w-0">
                        <span className="text-meta font-label leading-4 [@media(max-height:820px)]:leading-[14px] text-[#16171C] truncate flex-1 min-w-0">{name}</span>
                        <span className="w-[76px] h-4 rounded type-caption inline-flex items-center justify-center shrink-0" style={{ background: tag.bg, color: tag.text }}>{tag.label}</span>
                      </span>
                      {[['cs', sentence?.csPlain], ['vi', sentence?.viPlain]].map(([variant, text]) => (
                        <span key={variant} className="flex items-center gap-2 w-full min-w-0">
                          <InlineLabel variant={variant} className="h-4 [@media(max-height:820px)]:h-3.5" />
                          <span className="text-meta leading-4 [@media(max-height:820px)]:text-caption [@media(max-height:820px)]:leading-[14px] text-[#6E7078] truncate min-w-0">{text}</span>
                        </span>
                      ))}
                    </button>
                  </li>
                );
              })}
            </ul>
            <div className="shrink-0 border-t border-[#F0EEE6] px-2 flex justify-center">
              <Pagination currentPage={page} totalPages={totalPages} onPageChange={(value) => { setPage(value); setSelectedKey(null); }} accent={ACCENT} variant="soft" showPageSize={false} compact />
            </div>
          </aside>

          <section className="min-h-[420px] flex flex-col bg-white rounded-2xl border border-[#E5E2D8] overflow-hidden" aria-label="Chi tiết câu chờ duyệt">
            {selected && <>
              <div className="shrink-0 px-4 py-3 border-b border-[#E5E2D8] flex items-center justify-between gap-3">
                <div className="min-w-0">
                  <p className="type-card-title text-[#16171C]">{(PROPOSAL_KIND[selected.kind] ?? PROPOSAL_KIND.Report).label}</p>
                  <p className="type-meta text-[#6E7078]">
                    {selected.proposerName} · {topicName(selected.domain)} · <span className="tabular-nums">{formatDateTime(selected.createdAt)}</span>
                  </p>
                </div>
                <ActionButtons
                  onReject={() => setRejectTarget({ type: 'proposal', item: selected })}
                  onApprove={handleApproveProposal}
                  // Câu hỏng không sửa được -> xoá (soft-delete), mở popup xác nhận vì không hoàn tác được
                  extra={(
                    <button
                      type="button"
                      onClick={() => setRejectTarget({ type: 'delete', item: selected })}
                      disabled={isResolving}
                      className="h-7 px-2.5 rounded-lg type-label flex items-center gap-1 bg-white border border-[#E5E2D8] text-[#6E7078] hover:bg-[#FDEAEA] hover:border-[#F3C9C9] hover:text-[#C63B3B] transition-colors cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
                    >
                      <Trash2 className="w-3.5 h-3.5" /> Xoá câu
                    </button>
                  )}
                  blockedText={failedChecks.length ? `Còn ${failedChecks.length} mục chưa đạt` : null}
                  disabled={isResolving}
                />
              </div>
              <div className="flex-1 min-h-0 overflow-y-auto px-4 py-3 space-y-4">
                {(selected.errorReasonDescription || selected.comment) && (
                  <div className="rounded-xl border border-[#F5DFC0] bg-[#FFF8EE] px-3 py-2 type-meta text-[#8B5E0F]">
                    {selected.errorReasonDescription && <p><span className="font-label">Lý do:</span> {selected.errorReasonDescription}</p>}
                    {selected.comment && <p className="mt-0.5"><span className="font-label">Ghi chú:</span> {selected.comment}</p>}
                  </div>
                )}
                <DraftEditor
                  original={selected.original}
                  draft={draft}
                  onChange={updateDraft}
                  showOriginal={Boolean(selected.proposed)}
                  maxWords={Math.max(MAX_EN_WORDS, selected.original?.alignment?.length ?? 0)}
                />
              </div>
            </>}
            {script && <>
              <div className="shrink-0 px-4 py-3 border-b border-[#E5E2D8] flex items-center justify-between gap-3">
                <div className="min-w-0">
                  <p className="type-card-title text-[#16171C]">Đóng góp</p>
                  <p className="type-meta text-[#6E7078]">
                    {script.contributor?.fullName ?? '—'} · {topicName(script.domain)} · <span className="tabular-nums">{formatDateTime(script.createdAt)}</span>
                  </p>
                </div>
                {script.canReview ? (
                  <ActionButtons
                    onReject={() => setRejectTarget({ type: 'script', item: script })}
                    onApprove={handleApproveScript}
                    disabled={isReviewing}
                  />
                ) : (
                  <span className="type-label shrink-0 text-[#6E7078]">Câu đã chia cho lô của người khác</span>
                )}
              </div>
              <div className="flex-1 min-h-0 overflow-y-auto px-4 py-3 space-y-4">
                <SentenceView sentence={scriptDetail?.scriptId === script.scriptId ? { ...script, ...scriptDetail } : script} />
              </div>
            </>}
            {!current && <EmptyDone text="Tuyệt vời! Không còn câu nào đang chờ duyệt." />}
          </section>
        </div>
      )}

      {/* MODAL TỪ CHỐI */}
      {rejectTarget && (
        <div className="fixed inset-0 z-50 flex items-center justify-center p-4 lg:pl-64" style={{ background: 'rgba(22,23,28,0.55)', backdropFilter: 'blur(2px)', WebkitBackdropFilter: 'blur(2px)' }}>
          <div className="bg-white rounded-[24px] w-full max-w-md overflow-hidden shadow-[0_20px_50px_rgba(16,17,20,0.25)] max-h-[90vh] flex flex-col">
            <div className="h-1.5 w-full bg-[#C63B3B] shrink-0" />
            <div className="p-6 overflow-y-auto">
              <div className="flex justify-between items-center mb-5">
                <div className="flex items-center gap-2.5">
                  <div className="w-9 h-9 rounded-full flex items-center justify-center bg-[#FDEAEA] flex-shrink-0">
                    <AlertTriangle className="w-[18px] h-[18px] text-[#C63B3B]" />
                  </div>
                  <span className="type-section text-[#16171C]">
                    {isDelete ? 'Xoá câu khỏi kho' : rejectTarget.type === 'proposal' ? `Từ chối đề xuất · ${rejectTarget.item.proposerName}` : 'Từ chối câu đóng góp'}
                  </span>
                </div>
                <button onClick={closeReject} aria-label="Đóng" className="w-8 h-8 rounded-full flex items-center justify-center hover:bg-[#F0EEE6] transition-colors flex-shrink-0">
                  <X className="w-[18px] h-[18px] text-[#6E7078]" />
                </button>
              </div>

              {isDelete && (
                <p className="type-meta text-[#8B3A3A] bg-[#FDEAEA] border border-[#F3C9C9] rounded-xl px-3 py-2 mb-3">
                  Câu sẽ bị gỡ khỏi kho và mọi hàng đợi (kể cả hàng đợi ghi âm). Đề xuất và lịch sử vẫn được giữ lại.
                  Thao tác này <span className="font-label">không hoàn tác được</span>.
                </p>
              )}
              <div className="bg-[#F7F5EF] border border-[#E5E2D8] rounded-xl p-3 mb-2.5 flex items-center gap-2.5">
                <InlineLabel variant="cs" />
                <p className="type-body text-[#16171C] break-words min-w-0">{rejectSentence?.csContent}</p>
              </div>
              <div className="bg-[#F7F5EF] border border-[#E5E2D8] rounded-xl p-3 mb-4 flex items-center gap-2.5">
                <InlineLabel variant="vi" />
                <p className="type-body text-[#16171C] break-words min-w-0">{rejectSentence?.viContent}</p>
              </div>

              <form onSubmit={handleRejectSubmit} className="space-y-4">
                {/* Câu đóng góp: bắt buộc chọn lý do từ API; đề xuất: chỉ cần ghi lý do */}
                {rejectTarget.type === 'script' && (
                  <div>
                    <label className="block text-meta font-label text-[#16171C] mb-1.5">Lý do lỗi câu</label>
                    <select
                      required
                      value={rejectReasonCode}
                      onChange={(e) => setRejectReasonCode(e.target.value)}
                      className="w-full text-meta border border-[#E5E2D8] rounded-xl p-2.5 bg-white text-[#16171C] font-label outline-none focus:border-[#C63B3B] focus:ring-4 focus:ring-[#C63B3B]/10 transition-all"
                    >
                      <option value="" disabled>Chọn lý do...</option>
                      {errorReasons.map((r) => <option key={r.reasonCode} value={r.reasonCode}>{r.description}</option>)}
                    </select>
                  </div>
                )}
                <div>
                  <label className="block text-meta font-label text-[#16171C] mb-1.5">
                    {isDelete ? 'Lý do xoá' : 'Mô tả lý do từ chối'} {rejectTarget.type !== 'proposal' && <span className="font-regular text-[#9A9CA3]">· tuỳ chọn</span>}
                  </label>
                  <textarea
                    required={rejectTarget.type === 'proposal'}
                    rows={3}
                    value={rejectComment}
                    onChange={(e) => setRejectComment(e.target.value)}
                    placeholder={isDelete ? 'Ví dụ: Câu sai nghĩa, không sửa được để dùng...' : "Ví dụ: Từ 'check-in' chưa gắn nhãn [en]..."}
                    className="w-full type-ui border border-[#E5E2D8] rounded-xl p-3 outline-none resize-none focus:border-[#C63B3B] focus:ring-4 focus:ring-[#C63B3B]/10 transition-all"
                  />
                </div>
                <div className="flex gap-2.5 pt-1">
                  <button type="button" onClick={closeReject} className="flex-1 py-2.5 border border-[#E5E2D8] text-[#55565B] rounded-xl type-button hover:bg-[#F7F5EF] transition-colors">
                    Hủy bỏ
                  </button>
                  <button
                    type="submit"
                    disabled={isResolving || isReviewing || (rejectTarget.type === 'proposal' ? !rejectComment.trim() : rejectTarget.type === 'script' && !rejectReasonCode)}
                    className="flex-1 py-2.5 bg-[#C63B3B] text-white rounded-xl type-button hover:opacity-90 transition-opacity disabled:opacity-40 disabled:cursor-not-allowed"
                  >
                    {isResolving || isReviewing ? 'Đang gửi...' : isDelete ? 'Xác nhận xoá câu' : 'Xác nhận từ chối'}
                  </button>
                </div>
              </form>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
