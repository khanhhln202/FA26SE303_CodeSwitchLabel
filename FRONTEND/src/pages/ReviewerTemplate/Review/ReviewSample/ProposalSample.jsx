// TRANG MẪU "Duyệt đề xuất câu (mẫu)": nhiệm vụ "(Câu báo lỗi) ..." (câu speaker báo lỗi lúc ghi âm) và nhiệm vụ câu đóng góp.
import { useCallback, useState } from "react";
import { toast } from "sonner";
import { CheckCircle2, Trash2, XCircle } from "lucide-react";
import SampleLayout, { ActionButton, CommentField, ConfirmDialog, DetailHead, Notice } from "./SampleLayout";
import { DraftEditor, SentenceView } from "./SentenceParts";
import { draftOf, fixChecks } from "./draft";
import { PROPOSAL_TASKS, SENTENCE_REASONS } from "./mockData";
import useSampleQueue from "./useSampleQueue";

// Ba kết quả của câu báo lỗi: Lưu câu đã sửa / Từ chối (câu không lỗi) / Bỏ câu.
// Bên trang Điều phối của manager đếm là Đã sửa / Không lỗi / Đã bỏ
const DIALOG = {
  valid: { title: "Từ chối báo lỗi", confirm: "Xác nhận từ chối", done: "Đã từ chối báo lỗi, câu giữ nguyên", note: "Câu không có lỗi: giữ nguyên nội dung và trả về kho. Ghi lý do để speaker hiểu vì sao câu vẫn dùng được.", example: "Ví dụ: Câu nói tự nhiên trong hội thoại hằng ngày" },
  remove: { title: "Bỏ câu khỏi kho", confirm: "Xác nhận bỏ câu", done: "Đã bỏ câu khỏi kho", note: "Câu sẽ không được dùng để ghi âm nữa. Thao tác này không hoàn tác được.", example: "Ví dụ: Câu sai nghĩa, không sửa được" },
  reject: { title: "Từ chối câu đóng góp", confirm: "Xác nhận từ chối", done: "Đã từ chối câu đóng góp", example: "Ví dụ: Từ “check-in” chưa gắn nhãn [en]" },
};

export default function ProposalSample() {
  const { current, layout, finish } = useSampleQueue(PROPOSAL_TASKS);
  const [drafts, setDrafts] = useState({});
  const [dialog, setDialog] = useState(null); // valid | remove | reject
  const [comment, setComment] = useState("");
  const [reason, setReason] = useState("");

  const isReport = current?.type === "report";
  const original = current ? draftOf(current) : null;
  const draft = current ? drafts[current.scriptId] ?? original : null;
  const changed = JSON.stringify(draft) !== JSON.stringify(original);
  const failed = isReport ? fixChecks(draft).filter((c) => !c.ok).length : 0;

  const close = useCallback(() => {
    setDialog(null);
    setComment("");
    setReason("");
  }, []);
  const decide = (message) => {
    finish();
    close();
    toast.success(`${message} (dữ liệu mẫu).`, { position: "bottom-right" }); // góc dưới để không che nút duyệt câu kế tiếp
  };

  return (
    <>
      <SampleLayout {...layout} meta={(it) => ({ name: it.personName, tag: it.type === "report" ? it.reason : "Đóng góp" })} empty="Không còn câu nào chờ duyệt.">
        {isReport && (
          <>
            <DetailHead title={current.reason} sub={`${current.personName} báo lỗi`}>
              <ActionButton tone="danger" Icon={XCircle} onClick={() => setDialog("valid")}>Từ chối</ActionButton>
              <ActionButton tone="plain" Icon={Trash2} onClick={() => setDialog("remove")}>Bỏ câu</ActionButton>
              <ActionButton tone="primary" Icon={CheckCircle2} disabled={!changed || failed > 0} title={changed ? undefined : "Sửa câu bên dưới trước khi lưu"} onClick={() => decide("Đã lưu câu đã sửa, trả về kho")}>Lưu câu đã sửa</ActionButton>
            </DetailHead>
            <div className="flex-1 min-h-0 overflow-y-auto px-5 py-4 space-y-4">
              {current.comment && <Notice><span className="font-label">Speaker ghi chú:</span> {current.comment}</Notice>}
              <DraftEditor
                key={current.scriptId}
                original={current}
                draft={draft}
                onChange={(patch) => setDrafts((all) => ({ ...all, [current.scriptId]: { ...draft, ...patch } }))}
                showOriginal
                maxWords={3}
              />
            </div>
          </>
        )}
        {current && !isReport && (
          <>
            <DetailHead title="Đóng góp" sub={`${current.personName} viết`}>
              <ActionButton tone="danger" Icon={XCircle} onClick={() => setDialog("reject")}>Từ chối</ActionButton>
              <ActionButton tone="primary" Icon={CheckCircle2} onClick={() => decide("Đã duyệt câu đóng góp")}>Duyệt</ActionButton>
            </DetailHead>
            <div className="flex-1 min-h-0 overflow-y-auto px-5 py-4 space-y-4"><SentenceView sentence={current} /></div>
          </>
        )}
      </SampleLayout>

      {dialog && (
        <ConfirmDialog
          title={DIALOG[dialog].title} confirmLabel={DIALOG[dialog].confirm} onClose={close} onConfirm={() => decide(DIALOG[dialog].done)}
          disabled={dialog === "valid" ? !comment.trim() : dialog === "reject" && (!reason || (reason === "Lỗi khác" && !comment.trim()))}
        >
          {DIALOG[dialog].note && <Notice>{DIALOG[dialog].note}</Notice>}
          <div className="rounded-xl bg-[#F7F5EF] border border-[#E5E2D8] px-3 py-2.5 space-y-1.5 type-ui text-[#16171C] break-words">
            <p>{current.csContent}</p>
            <p>{current.viContent}</p>
          </div>
          {dialog === "reject" && (
            <label className="block">
              <span className="block text-meta font-label text-[#16171C] mb-1.5">Lý do lỗi câu</span>
              <select value={reason} onChange={(e) => setReason(e.target.value)} className="w-full text-meta border border-[#E5E2D8] rounded-xl p-2.5 bg-white text-[#16171C] outline-none focus:border-[#C63B3B]">
                <option value="">Chọn lý do</option>
                {SENTENCE_REASONS.map((r) => <option key={r} value={r}>{r}</option>)}
              </select>
            </label>
          )}
          <CommentField required={dialog === "valid" || reason === "Lỗi khác"} value={comment} onChange={setComment} placeholder={DIALOG[dialog].example} />
        </ConfirmDialog>
      )}
    </>
  );
}
