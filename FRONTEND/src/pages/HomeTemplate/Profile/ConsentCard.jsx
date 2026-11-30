import { useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { Check, Download, FileText, X } from 'lucide-react';
import { toast } from 'sonner';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { SPEAKER_ACCENT_ACTIVE_ICON as ACCENT } from '../../../constants/theme';
import SignaturePad from '../../../components/Auth/SignaturePad';
import ConsentPaper from '../../../components/Consent/ConsentPaper';
import { createConsentPdf } from '../../../utils/consentPdf';
import {
  getActiveConsentApi,
  getConsentByVersionApi,
  getMyConsentApi,
  getMyConsentDocumentApi,
  recordConsentApi,
  uploadConsentDocumentApi,
} from '../../../services/consentApi';
import {
  GET_ACTIVE_CONSENT_API,
  GET_CONSENT_VERSION_API,
  GET_MY_CONSENT_API,
  GET_MY_CONSENT_DOCUMENT_API,
  RECORD_CONSENT_API,
} from '../../../utils/queryKey';

/**
 * Thẻ "Bản cam kết" ở trang Hồ sơ Speaker.
 * - GET /api/me/consent: bản mình đã đồng ý (204 = chưa ký, vd. tài khoản tạo bằng Google)
 * - GET /api/consent: bản đang hiệu lực -> so mã để biết có bản mới cần ký lại
 * - GET /api/consent/{version}: đọc lại đúng bản đã ký
 * - POST /api/me/consent: ký (bắt buộc ảnh chữ ký)
 * - POST /api/auth/consent: gửi kèm tờ giấy đồng ý đã điền + chữ ký dạng PDF (FE tự dựng)
 * - GET /api/me/consent/document: xem / tải lại nguyên bản PDF đã ký
 * Popup ký hiện như tờ "Giấy đồng ý", thông tin tình nguyện viên lấy từ hồ sơ (info).
 * Chỉ hiển thị, không chặn ghi âm.
 */

const CARD = 'bg-white p-6 rounded-[24px] border border-[#E5E2D8] shadow-[0_1px_3px_rgba(16,17,20,0.04)]';
const BTN_GHOST =
  'inline-flex items-center gap-1.5 px-4 py-2 rounded-xl border border-[#E5E2D8] type-button text-[#2B2C31] hover:bg-[#F7F5EF] transition-colors cursor-pointer';
const BTN_PRIMARY =
  'inline-flex items-center gap-1.5 px-4 py-2 rounded-xl text-white type-button hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-60 disabled:cursor-not-allowed';

const STATUS = {
  signed: { label: 'Đã ký', bg: '#EAF7EF', text: '#1F5C3F' },
  outdated: { label: 'Có bản mới', bg: '#FFF1DE', text: '#A85E12' },
  unsigned: { label: 'Chưa ký', bg: '#FDEAEA', text: '#C63B3B' },
};

const formatDate = (value) => (value ? new Date(value).toLocaleDateString('vi-VN') : '');
const formatDateTime = (value) =>
  value
    ? new Date(value).toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit', year: 'numeric' })
    : '';

function Modal({ title, subtitle, onClose, children, footer, wide = false }) {
  useEffect(() => {
    const onKey = (e) => e.key === 'Escape' && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  return createPortal(
    <div className="fixed inset-0 z-[60] flex items-center justify-center p-4" role="dialog" aria-modal="true" aria-label={title}>
      <div className="absolute inset-0 bg-[#16171C]/40" onClick={onClose} />
      <div className={`relative w-full ${wide ? 'max-w-3xl' : 'max-w-lg'} max-h-[90vh] flex flex-col rounded-[24px] bg-white shadow-2xl text-left`}>
        <div className="flex items-start justify-between gap-4 px-6 pt-5 pb-4 border-b border-[#E5E2D8]">
          <div className="min-w-0">
            <h3 className="type-card-title text-[#2B2C31]">{title}</h3>
            {subtitle && <p className="type-meta text-[#9A9CA3] mt-0.5">{subtitle}</p>}
          </div>
          <button type="button" onClick={onClose} aria-label="Đóng" className="p-1.5 -m-1 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] hover:text-[#2B2C31] cursor-pointer">
            <X className="w-5 h-5" />
          </button>
        </div>
        <div className="px-6 py-4 overflow-y-auto">{children}</div>
        {footer && <div className="px-6 pb-5 pt-1 flex justify-end gap-2">{footer}</div>}
      </div>
    </div>,
    document.body,
  );
}

// body giữ nguyên xuống dòng của backend

// Xem lại bản đã ký: ưu tiên nguyên bản PDF đã nộp (GET /api/me/consent/document) - có chữ ký thật.
// Chưa có bản PDF (404/422, vd. ký trước khi có tính năng nộp giấy) -> dựng lại tờ giấy từ nội dung phiên bản;
// API không trả ảnh chữ ký nên chỗ ký ghi "Đã ký điện tử lúc ...", thông tin tình nguyện viên lấy hồ sơ hiện tại.
function ViewSignedModal({ consent, info, onClose }) {
  const { data: pdfBlob, isLoading: loadingPdf, isError: pdfError, refetch: refetchPdf } = useQuery({
    queryKey: [GET_MY_CONSENT_DOCUMENT_API, consent.version, consent.acceptedAt],
    queryFn: getMyConsentDocumentApi,
    staleTime: Infinity,
  });
  const hasPdf = Boolean(pdfBlob);

  const { data: doc, isLoading: loadingDoc, isError: docError, refetch: refetchDoc } = useQuery({
    queryKey: [GET_CONSENT_VERSION_API, consent.version],
    queryFn: () => getConsentByVersionApi(consent.version),
    staleTime: Infinity,
    enabled: !loadingPdf && !hasPdf && !pdfError,
  });

  // Link tạm cho file PDF, thu hồi khi đóng popup
  const pdfUrl = useMemo(
    () => (pdfBlob ? URL.createObjectURL(new Blob([pdfBlob], { type: 'application/pdf' })) : null),
    [pdfBlob],
  );
  useEffect(() => () => pdfUrl && URL.revokeObjectURL(pdfUrl), [pdfUrl]);

  const fileName = consent.documentName || `giay-dong-y-${consent.version}.pdf`;

  return (
    <Modal
      wide={hasPdf}
      title={hasPdf ? 'Giấy đồng ý đã ký' : doc?.title || 'Bản cam kết'}
      subtitle={`Bạn đã ký bản ${consent.version} lúc ${formatDateTime(consent.acceptedAt)}`}
      onClose={onClose}
      footer={
        <>
          {pdfUrl && (
            <a href={pdfUrl} download={fileName} className={BTN_GHOST}>
              <Download className="w-4 h-4" /> Tải PDF
            </a>
          )}
          <button type="button" onClick={onClose} className={BTN_GHOST}>Đóng</button>
        </>
      }
    >
      {loadingPdf && <p className="type-ui text-[#9A9CA3]">Đang tải bản đã ký...</p>}
      {pdfError && (
        <p className="type-ui text-[#4A4C53]">
          Không tải được bản PDF đã ký.{' '}
          <button type="button" onClick={() => refetchPdf()} className="font-label underline cursor-pointer">Thử lại</button>
        </p>
      )}

      {/* #navpanes=0: ẩn cột ảnh thu nhỏ bên trái của trình xem PDF; view=FitH: vừa chiều ngang */}
      {pdfUrl && (
        <iframe title={fileName} src={`${pdfUrl}#navpanes=0&view=FitH`} className="w-full h-[65vh] rounded-xl border border-[#E5E2D8] bg-[#F7F5EF]" />
      )}

      {!loadingPdf && !pdfError && !hasPdf && (
        <div className="rounded-xl border border-[#E5E2D8] px-4 py-3.5 max-h-[60vh] overflow-y-auto">
          {loadingDoc && <p className="type-ui text-[#9A9CA3]">Đang tải bản cam kết...</p>}
          {docError && (
            <p className="type-ui text-[#4A4C53]">
              Không tải được bản cam kết.{' '}
              <button type="button" onClick={() => refetchDoc()} className="font-label underline cursor-pointer">Thử lại</button>
            </p>
          )}
          {doc && (
            <ConsentPaper
              doc={doc}
              // Đã ký được nghĩa là lúc ký đã tích "đủ 18 tuổi"
              info={{ ...info, isAdult: true }}
              signedAt={new Date(consent.acceptedAt)}
              signatureFallback={`Đã ký điện tử lúc ${formatDateTime(consent.acceptedAt)}`}
            />
          )}
        </div>
      )}
    </Modal>
  );
}

function CheckRow({ checked, onChange, disabled, children }) {
  return (
    <label className={`mt-3 flex items-start gap-2.5 type-ui text-[#2B2C31] ${disabled ? 'opacity-50 pointer-events-none' : 'cursor-pointer'}`}>
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} className="peer sr-only" />
      <span
        className={`mt-0.5 w-[18px] h-[18px] shrink-0 rounded-[5px] border flex items-center justify-center transition-colors peer-focus-visible:ring-3 peer-focus-visible:ring-[#16A34A]/20 ${
          checked ? 'text-white border-transparent' : 'border-[#D8D5C9] bg-white'
        }`}
        style={checked ? { background: ACCENT } : undefined}
        aria-hidden="true"
      >
        {checked && <Check className="w-3 h-3" strokeWidth={3} />}
      </span>
      <span>{children}</span>
    </label>
  );
}

// Ký xong -> dựng PDF tờ giấy -> gửi kèm; gửi PDF lỗi không làm hỏng lần ký
async function signAndUpload({ doc, info, signatureDataUrl }) {
  const consent = await recordConsentApi({ consentAccepted: true, consentVersion: doc.version, signatureDataUrl });
  let paperSaved = true;
  try {
    // API bắt buộc có file PDF: dựng không được thì ném lỗi luôn, không gửi rỗng
    const file = await createConsentPdf({ doc, info, signatureDataUrl });
    await uploadConsentDocumentApi({ version: doc.version, signatureDataUrl, document: file });
  } catch {
    paperSaved = false;
  }
  return { consent, paperSaved };
}

// Đọc hết -> đủ 18 tuổi -> ký tên -> tích đồng ý -> POST /api/me/consent + /api/auth/consent
function SignModal({ doc, info, onClose }) {
  const queryClient = useQueryClient();
  const boxRef = useRef(null);
  const [readToEnd, setReadToEnd] = useState(false);
  const [signature, setSignature] = useState(null);
  const [agreed, setAgreed] = useState(false);
  const [isAdult, setIsAdult] = useState(false);

  // Bản ngắn không cần cuộn -> coi như đã đọc hết
  useEffect(() => {
    const el = boxRef.current;
    if (el && el.scrollHeight <= el.clientHeight + 8) setReadToEnd(true);
  }, []);

  const { mutate: sign, isPending } = useMutation({
    mutationKey: [RECORD_CONSENT_API],
    mutationFn: signAndUpload,
    onSuccess: ({ consent, paperSaved }) => {
      queryClient.setQueryData([GET_MY_CONSENT_API], consent);
      // Lấy lại để có documentKey mới + bản PDF vừa nộp
      queryClient.invalidateQueries({ queryKey: [GET_MY_CONSENT_API] });
      queryClient.removeQueries({ queryKey: [GET_MY_CONSENT_DOCUMENT_API] });
      toast.success(`Đã ký bản cam kết ${consent.version}.`);
      if (!paperSaved) toast.warning('Chưa lưu được bản giấy đồng ý (PDF). Lần ký vẫn được ghi nhận.');
      onClose();
    },
    onError: (error) => toast.error(error.message),
  });

  const handleScroll = (e) => {
    const el = e.currentTarget;
    if (!readToEnd && el.scrollTop + el.clientHeight >= el.scrollHeight - 8) setReadToEnd(true);
  };

  const canSign = readToEnd && isAdult && Boolean(signature) && agreed && !isPending;
  const paperInfo = { ...info, isAdult };

  return (
    <Modal
      title={doc.title || 'Bản cam kết'}
      subtitle={`Phiên bản ${doc.version}${doc.effectiveFrom ? ` · hiệu lực từ ${formatDate(doc.effectiveFrom)}` : ''}`}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={onClose} className={BTN_GHOST}>Để sau</button>
          <button
            type="button"
            disabled={!canSign}
            onClick={() => sign({ doc, info: paperInfo, signatureDataUrl: signature })}
            className={BTN_PRIMARY}
            style={{ background: ACCENT }}
          >
            {isPending ? 'Đang gửi...' : 'Ký và xác nhận'}
          </button>
        </>
      }
    >
      <div ref={boxRef} onScroll={handleScroll} tabIndex={0} aria-label={doc.title} className="rounded-xl border border-[#E5E2D8] px-4 py-3.5 h-[38vh] min-h-[180px] overflow-y-auto">
        <ConsentPaper doc={doc} info={paperInfo} signatureDataUrl={signature} />
      </div>
      {!readToEnd && <p className="type-caption text-[#9A9CA3] mt-1.5">Cuộn đọc hết giấy đồng ý để ký tên.</p>}

      <CheckRow checked={isAdult} onChange={setIsAdult} disabled={!readToEnd}>Tôi xác nhận mình đủ 18 tuổi trở lên.</CheckRow>

      <p className="type-label text-[#2B2C31] mt-4 mb-1.5">Chữ ký của bạn *</p>
      <div className={readToEnd ? '' : 'opacity-50 pointer-events-none'} aria-disabled={!readToEnd}>
        <SignaturePad
          height={104}
          onChange={(dataUrl) => {
            // Nét ký đầu tiên -> cuộn giấy xuống cuối để thấy chữ ký hiện trong giấy
            if (dataUrl && !signature) boxRef.current?.scrollTo({ top: boxRef.current.scrollHeight, behavior: 'smooth' });
            setSignature(dataUrl);
          }}
        />
      </div>
      <p className="type-caption text-[#9A9CA3] mt-1.5">Ngày ký: {new Date().toLocaleDateString('vi-VN')}</p>

      <CheckRow checked={agreed} onChange={setAgreed} disabled={!readToEnd}>Tôi đã đọc và tự nguyện đồng ý với giấy đồng ý trên.</CheckRow>
    </Modal>
  );
}

// info: thông tin tình nguyện viên in lên giấy { fullName, gender, birthYear, region, phone, email }
export default function ConsentCard({ info }) {
  const [dialog, setDialog] = useState(null); // 'view' | 'sign' | null

  const { data: mine, isLoading: loadingMine, isError: mineError, refetch: refetchMine } = useQuery({
    queryKey: [GET_MY_CONSENT_API],
    queryFn: getMyConsentApi,
  });
  const { data: active, isLoading: loadingActive } = useQuery({
    queryKey: [GET_ACTIVE_CONSENT_API],
    queryFn: getActiveConsentApi,
    staleTime: 10 * 60 * 1000,
  });

  const status = !mine ? 'unsigned' : active && active.version !== mine.version ? 'outdated' : 'signed';
  const chip = STATUS[status];

  let body;
  if (loadingMine || loadingActive) {
    body = <p className="type-ui text-[#9A9CA3]">Đang tải...</p>;
  } else if (mineError) {
    body = (
      <p className="type-ui text-[#6E7078]">
        Không tải được thông tin cam kết.{' '}
        <button type="button" onClick={() => refetchMine()} className="font-label underline cursor-pointer">Thử lại</button>
      </p>
    );
  } else {
    const signBtn = active && (
      <button type="button" onClick={() => setDialog('sign')} className={BTN_PRIMARY} style={{ background: ACCENT }}>
        {status === 'outdated' ? `Đọc và ký ${active.version}` : 'Đọc và ký'}
      </button>
    );
    const viewBtn = mine && (
      <button type="button" onClick={() => setDialog('view')} className={BTN_GHOST}>
        <FileText className="w-4 h-4" /> Xem bản đã ký
      </button>
    );
    const [title, meta] = {
      signed: [active?.title || 'Bản cam kết', `Phiên bản ${mine?.version} · ký lúc ${formatDateTime(mine?.acceptedAt)}`],
      outdated: [
        `Bạn đã ký bản ${mine?.version} · ${formatDate(mine?.acceptedAt)}`,
        `Bản ${active?.version} có hiệu lực từ ${formatDate(active?.effectiveFrom)}. Vui lòng đọc và ký bản mới.`,
      ],
      unsigned: [
        'Bạn chưa ký bản cam kết sử dụng giọng nói',
        active ? 'Cần ký trước khi bản ghi của bạn được đưa vào tập dữ liệu.' : 'Hệ thống chưa có bản cam kết đang hiệu lực.',
      ],
    }[status];

    body = (
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3">
        <div className="min-w-0">
          <p className="type-body text-[#2B2C31]">{title}</p>
          <p className="type-meta text-[#6E7078] mt-0.5">{meta}</p>
        </div>
        <div className="flex flex-wrap gap-2 shrink-0">
          {viewBtn}
          {status !== 'signed' && signBtn}
        </div>
      </div>
    );
  }

  return (
    <div className={CARD}>
      <div className="flex items-center justify-between gap-3 border-b border-[#E5E2D8] pb-3 mb-4">
        <h3 className="type-card-title text-[#2B2C31]">Bản cam kết</h3>
        {!loadingMine && !loadingActive && !mineError && (
          <span className="type-caption px-2.5 py-0.5 rounded-full inline-flex items-center gap-1" style={{ background: chip.bg, color: chip.text }}>
            {status === 'signed' && <Check className="w-3 h-3" strokeWidth={3} />}
            {chip.label}
          </span>
        )}
      </div>
      {body}

      {dialog === 'view' && mine && <ViewSignedModal consent={mine} info={info} onClose={() => setDialog(null)} />}
      {dialog === 'sign' && active && <SignModal doc={active} info={info} onClose={() => setDialog(null)} />}
    </div>
  );
}
