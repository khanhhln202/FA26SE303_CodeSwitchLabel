// Khung câu xem / sửa, chép từ trang Duyệt đề xuất câu thật (ReviewContribution) để trang mẫu giống hệt.
import { useState } from 'react';
import { ArrowRight, Check, Pencil, Plus, X } from 'lucide-react';
import CodeSwitchText from '../../../../components/CodeSwitchText/CodeSwitchText';
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT, AUDIO_PRIMARY } from '../../../../constants/theme';
import { diffWords, fixChecks, plainOf, retagCs, retagVi } from './draft';

// Nhãn pill (VI-EN / VI) đứng đầu mỗi câu - đồng bộ với InlineLabel bên trang Kiểm duyệt ghi âm.
export function InlineLabel({ variant, className = 'h-4' }) {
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

/** Một câu = 1 khung như ô nhập: dòng "Câu" (câu thường) + dòng "Có thẻ". Bấm vào dòng nào thì dòng đó thành ô gõ,
 *  dòng có thẻ tô nền chỗ khác với câu trong kho. */
// readOnly: chỉ xem (câu đóng góp) - cùng khung nhưng không bút chì, không bấm để sửa
function SentenceFields({ variant, aria, plain, tagged, originalTagged, onPlainChange, onTaggedChange, readOnly = false }) {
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
              : isPlain ? (variant === 'cs' ? <CodeSwitchText transcript={tagged} accent={AUDIO_PRIMARY} /> : text)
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
 *  dòng gắn nhãn là ô sửa, câu thường phía trên tự cập nhật theo; nghĩa từ là các chip sửa được. */
export function DraftEditor({ original, draft, onChange, showOriginal, maxWords }) {
  const updatePair = (i, key, value) => onChange({ pairs: draft.pairs.map((p, idx) => (idx === i ? { ...p, [key]: value } : p)) });
  return (
    <>
      <div>
        <div className="flex items-center gap-2 mb-2">
          <p className="type-label text-[#16171C]">Nội dung</p>
          <span className="inline-flex items-center gap-1 h-5 px-2 rounded-full type-caption bg-[#EDF7F0] text-[#1F5C3F]">
            <Pencil className="w-3 h-3" /> Bấm vào câu để sửa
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
                  // Câu thường sửa -> gắn lại thẻ; dòng có thẻ sửa -> câu thường bỏ thẻ
                  onPlainChange={(value) => onChange({ [plainKey]: value, [variant]: variant === 'cs' ? retagCs(value, draft.pairs) : retagVi(value) })}
                  onTaggedChange={(value) => onChange({ [variant]: value, [plainKey]: plainOf(value) })}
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
export function SentenceView({ sentence }) {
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
