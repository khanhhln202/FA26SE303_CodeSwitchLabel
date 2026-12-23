import { useQuery } from "@tanstack/react-query";
import { RotateCcw } from "lucide-react";
import { getRejectionReasonsApi } from "../../services/reviewerApi";
import { GET_REJECTION_REASONS_API } from "../../utils/queryKey";

// Gộp phản hồi lần trước theo lý do: nhiều reviewer cùng từ chối thì mỗi lý do 1 dòng, bỏ ghi chú trùng
const groupFeedback = (feedback) => {
  const byCode = new Map();
  feedback.forEach(({ code, comment }) => {
    const notes = byCode.get(code) ?? new Set();
    const note = comment?.trim().replace(/\.$/, "");
    if (note) notes.add(note);
    byCode.set(code, notes);
  });
  return [...byCode].map(([code, notes]) => ({ code, notes: [...notes].join("; ") }));
};

/**
 * Khung vàng "Lý do lần trước bị từ chối", dùng chung cho trang Duyệt ghi âm (reviewer) và Câu chờ ghi âm (speaker).
 * - feedback: retakeReasons của API [{ code, comment }]; rỗng thì không hiện gì
 * Tên lý do lấy từ GET /api/rejection-reasons, chưa có tên thì chỉ hiện ghi chú.
 */
export default function RetakeNotice({ feedback }) {
  const { data: reasons = [] } = useQuery({
    queryKey: [GET_REJECTION_REASONS_API],
    queryFn: getRejectionReasonsApi,
    enabled: feedback.length > 0,
    staleTime: Infinity,
  });
  if (!feedback.length) return null;

  // "Đọc thiếu / Sai văn bản — phần đọc ..." -> chỉ lấy tên lý do
  const rows = groupFeedback(feedback).map((group) => ({
    ...group,
    title: reasons.find((r) => r.reasonCode === group.code)?.description?.split(" — ")[0] ?? "",
  }));
  return (
    <div className="shrink-0 px-3 py-2 rounded-xl flex items-start gap-2 text-meta text-left bg-[#FFF8EE] text-[#8B5E0F] border border-[#F5DFC0]">
      <RotateCcw className="w-4 h-4 mt-0.5 shrink-0" aria-hidden="true" />
      <div className="min-w-0 break-words">
        {rows.length === 1 ? (
          <p>
            <span className="font-label">Lý do lần trước bị từ chối: {rows[0].title}{rows[0].title && rows[0].notes && ". "}</span>
            {rows[0].notes}
          </p>
        ) : (
          <>
            <p className="font-label">Lý do lần trước bị từ chối:</p>
            <ul className="mt-1 list-disc pl-4">
              {rows.filter((r) => r.title || r.notes).map((r) => (
                <li key={r.code}>{r.title && <span className="font-label">{r.title}{r.notes && ": "}</span>}{r.notes}</li>
              ))}
            </ul>
          </>
        )}
      </div>
    </div>
  );
}
