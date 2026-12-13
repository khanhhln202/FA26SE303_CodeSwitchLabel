import { useEffect, useState } from "react";
import { Flag, X } from "lucide-react";
import { BORDER_LIGHT, CHIP_DANGER_BG, DANGER, TEXT_BODY, TEXT_HEADING } from "../../../constants/theme";

/**
 * Popup báo lỗi nội dung câu.
 * reasons = [{ reasonCode, description }] (GET /api/script-error-reasons); onSubmit({ reason, comment }).
 */
export default function ReportDialog({ number, reasons = [], loading = false, submitting = false, onClose, onSubmit }) {
  const [reason, setReason] = useState(null);
  const [other, setOther] = useState("");

  useEffect(() => {
    const onKeyDown = (e) => e.key === "Escape" && onClose();
    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, [onClose]);

  return (
    <div
      className="fixed inset-0 flex items-center justify-center z-50 px-4 lg:pl-64"
      style={{
        background: "rgba(22,23,28,0.55)",
        backdropFilter: "blur(2px)",
        WebkitBackdropFilter: "blur(2px)",
      }}
      onClick={onClose}
    >
      <div
        className="bg-white rounded-[24px] w-full max-w-md overflow-hidden"
        style={{ boxShadow: "0 20px 50px rgba(16,17,20,0.25)" }}
        onClick={(e) => e.stopPropagation()}
      >
        <div className="h-1.5 w-full" style={{ background: DANGER }} />
        <div className="p-6">
          <div className="flex items-center justify-between mb-1">
            <div className="flex items-center gap-2.5">
              <div
                className="w-9 h-9 rounded-full flex items-center justify-center flex-shrink-0"
                style={{ background: CHIP_DANGER_BG }}
              >
                <Flag
                  className="w-[18px] h-[18px]"
                  style={{ color: DANGER }}
                />
              </div>
              <span
                className="type-section"
                style={{ color: TEXT_HEADING }}
              >
                Báo lỗi câu {number}
              </span>
            </div>
            <button
              onClick={onClose}
              aria-label="Đóng"
              className="w-8 h-8 rounded-full flex items-center justify-center transition-colors flex-shrink-0"
              style={{ color: TEXT_BODY }}
            >
              <X className="w-[18px] h-[18px]" />
            </button>
          </div>
          <p
            className="text-meta mb-4 mt-1 ml-[46px]"
            style={{ color: TEXT_BODY }}
          >
            Chọn loại lỗi bạn gặp phải
          </p>

          <div className="flex flex-col gap-2">
            {loading && <p className="text-meta py-3" style={{ color: TEXT_BODY }}>Đang tải lý do...</p>}
            {reasons.map((r) => (
              <button
                key={r.reasonCode}
                type="button"
                onClick={() => setReason(r.reasonCode)}
                className="flex items-center gap-2.5 px-3.5 py-3 rounded-[14px] text-left transition-colors"
                style={{
                  border: `1px solid ${reason === r.reasonCode ? DANGER : BORDER_LIGHT}`,
                  background:
                    reason === r.reasonCode ? CHIP_DANGER_BG : "#FFFFFF",
                }}
              >
                <span
                  className="w-[16px] h-[16px] rounded-full flex-shrink-0"
                  style={{
                    border:
                      reason === r.reasonCode
                        ? `5px solid ${DANGER}`
                        : "1.5px solid #C7C4B8",
                  }}
                />
                <span>
                  <span
                    className={`block type-ui ${reason === r.reasonCode ? "font-label" : ""}`}
                    style={{ color: TEXT_HEADING }}
                  >
                    {r.description}
                  </span>
                </span>
              </button>
            ))}
          </div>

          {/other/i.test(reason ?? "") && (
            <textarea
              value={other}
              onChange={(e) => setOther(e.target.value)}
              placeholder="Mô tả lỗi bạn gặp phải..."
              autoFocus
              className="w-full min-h-[70px] mt-2.5 rounded-[14px] p-3 text-ui outline-none resize-none transition-all"
              style={{
                color: TEXT_HEADING,
                border: `1px solid ${BORDER_LIGHT}`,
                background: "#FFFFFF",
              }}
              onFocus={(e) => {
                e.target.style.borderColor = DANGER;
                e.target.style.boxShadow = `0 0 0 4px ${DANGER}1A`;
              }}
              onBlur={(e) => {
                e.target.style.borderColor = BORDER_LIGHT;
                e.target.style.boxShadow = "none";
              }}
            />
          )}

          <div className="flex justify-end gap-2.5 mt-5">
            <button
              onClick={onClose}
              className="px-5 py-2.5 rounded-full type-button transition-colors"
              style={{
                border: `1px solid ${BORDER_LIGHT}`,
                color: TEXT_BODY,
                background: "#FFFFFF",
              }}
            >
              Hủy
            </button>
            <button
              onClick={() => onSubmit({ reason, comment: other.trim() || null })}
              disabled={!reason || submitting}
              className="inline-flex items-center gap-1.5 px-5 py-2.5 rounded-full text-white type-button disabled:opacity-40 disabled:cursor-not-allowed transition-all"
              style={{
                background: DANGER,
                boxShadow: `0 4px 10px ${DANGER}4D`,
              }}
            >
              <Flag className="w-4 h-4" /> {submitting ? "Đang gửi..." : "Gửi báo lỗi"}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}
