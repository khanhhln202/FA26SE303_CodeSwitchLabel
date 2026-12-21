// TRANG MẪU "Duyệt ghi âm (mẫu)": giống trang Duyệt ghi âm thật, thêm nhiệm vụ "(Duyệt lại ghi âm) ..." cho các bản speaker ghi lại.
import { useCallback, useState } from "react";
import { toast } from "sonner";
import { CheckCircle2, Info, XCircle } from "lucide-react";
import WaveformInline from "../../../../components/AudioPlayer/WaveformInline";
import CodeSwitchText from "../../../../components/CodeSwitchText/CodeSwitchText";
import { AUDIO_PRIMARY } from "../../../../constants/theme";
import SampleLayout, { ActionButton, CommentField, ConfirmDialog, DetailHead, Notice } from "./SampleLayout";
import { InlineLabel } from "./SentenceParts";
import { RECORDING_TASKS, REJECT_REASONS } from "./mockData";
import useSampleQueue from "./useSampleQueue";

const ROUNDS = 3; // mỗi cặp câu cần 3 lượt duyệt

export default function RecordingSample() {
  const { current, layout, finish } = useSampleQueue(RECORDING_TASKS);
  const [rejecting, setRejecting] = useState(false);
  const [code, setCode] = useState("");
  const [comment, setComment] = useState("");
  const redo = layout.task.kind === "redo";
  const reason = REJECT_REASONS.find((r) => r.code === code);

  const close = useCallback(() => {
    setRejecting(false);
    setCode("");
    setComment("");
  }, []);
  const decide = (message) => {
    finish();
    close();
    toast.success(`${message} (dữ liệu mẫu).`, { position: "bottom-right" }); // góc dưới để không che nút duyệt câu kế tiếp
  };

  return (
    <>
      <SampleLayout {...layout} meta={(it) => ({ name: `Người đọc #${it.speakerId}`, tag: `${it.reviewsDone}/${ROUNDS}` })} empty="Không còn bản ghi cần duyệt.">
        {current && (
          <>
            <DetailHead title={`Người đọc #${current.speakerId}`} sub={`${current.previous ? "Bản ghi lại · " : ""}Lượt duyệt ${current.reviewsDone}/${ROUNDS}`}>
              <ActionButton tone="danger" Icon={XCircle} onClick={() => setRejecting(true)}>Từ chối</ActionButton>
              <ActionButton tone="primary" Icon={CheckCircle2} onClick={() => decide("Đã duyệt cặp câu")}>Duyệt</ActionButton>
            </DetailHead>
            <div className="flex-1 min-h-0 overflow-y-auto px-5 py-5 flex flex-col gap-3">
              {redo && (
                <Notice>
                  {current.previous
                    ? <><span className="font-label">Lần trước bị từ chối: {current.previous.reason}.</span> {current.previous.comment}. Nghe kỹ chỗ này, rồi vẫn duyệt cả cặp như bình thường.</>
                    : <><span className="font-label">Lần trước speaker chưa ghi kịp câu này.</span> Đây là bản ghi đầu tiên, duyệt như bình thường.</>}
                </Notice>
              )}
              {[["cs", current.csContent], ["vi", current.viContent]].map(([variant, tagged]) => (
                <div key={variant} className="rounded-xl px-4 py-3.5 bg-white border border-[#E5E2D8]">
                  <InlineLabel variant={variant} />
                  <p className="text-title font-regular text-[#16171C] break-words mt-2.5"><CodeSwitchText transcript={tagged} accent={AUDIO_PRIMARY} /></p>
                  {/* Nhãn [vi]/[en] luôn hiện, đúng nguyên chuỗi */}
                  <code className="block mt-3 pt-3 border-t border-dashed border-[#E5E2D8] font-mono text-[14px] leading-6 text-[#4A4C53] break-words">{tagged}</code>
                  <div className="mt-3"><WaveformInline large label={variant === "cs" ? "VI-EN" : "VI"} demoSeed={`${layout.task.taskId}-${current.scriptId}-${variant}`} demoDuration={4} /></div>
                </div>
              ))}
            </div>
          </>
        )}
      </SampleLayout>

      {rejecting && (
        <ConfirmDialog title={`Từ chối cặp câu · Người đọc #${current.speakerId}`} confirmLabel="Xác nhận từ chối" disabled={!reason || (reason.needsComment && !comment.trim())} onClose={close} onConfirm={() => decide("Đã từ chối cặp câu")}>
          <p className="flex items-start gap-2 rounded-xl px-3 py-2.5 bg-[#FFF6E0] text-meta text-[#8A5A00]">
            <Info className="w-4 h-4 mt-0.5 shrink-0" />
            {current.previous ? "Đây là bản ghi lại. Nếu vẫn không đạt, câu này sẽ chuyển cho người khác ghi." : "Một bản có lỗi là từ chối cả cặp, kể cả bản còn lại đọc tốt."}
          </p>
          <fieldset>
            <legend className="text-meta font-label text-[#16171C] mb-1.5">Lý do từ chối</legend>
            <div className="flex flex-col gap-1.5">
              {REJECT_REASONS.map((r) => (
                <label key={r.code} className={`flex items-start gap-2.5 rounded-xl border px-3 py-2.5 cursor-pointer transition-colors ${code === r.code ? "border-[#C63B3B] bg-[#FDEAEA]" : "border-[#E5E2D8] hover:bg-[#F7F5EF]"}`}>
                  <input type="radio" name="reject-reason" checked={code === r.code} onChange={() => setCode(r.code)} className="mt-1 accent-[#C63B3B] shrink-0" />
                  <span>
                    <span className="block text-meta font-label text-[#16171C]">{r.title}</span>
                    <span className="block type-caption text-[#6E7078] mt-0.5">{r.hint}</span>
                  </span>
                </label>
              ))}
            </div>
          </fieldset>
          <CommentField required={reason?.needsComment} value={comment} onChange={setComment} placeholder={reason?.example ?? "Ví dụ: Thiếu từ “trước” ở bản VI-EN"} />
        </ConfirmDialog>
      )}
    </>
  );
}
