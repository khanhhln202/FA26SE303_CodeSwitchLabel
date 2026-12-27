import { useQuery } from "@tanstack/react-query";
import { RefreshCw } from "lucide-react";
import { adminService } from "../../../services/adminService";

const count = new Intl.NumberFormat("vi-VN");
const usd = new Intl.NumberFormat("vi-VN", {
  style: "currency", currency: "USD", currencyDisplay: "code", maximumFractionDigits: 8,
});
const dateTime = new Intl.DateTimeFormat("vi-VN", { dateStyle: "short", timeStyle: "short" });


function date(value) {
  return dateTime.format(new Date(value));
}

function DailyUsage({ daily }) {
  if (!daily) return "Không thể tải thống kê";
  const known = daily.requests > daily.missingTokens;
  return (
    <>
      <span className="block font-mono text-xs opacity-75">#{daily.keyId}</span>
      <span className="block whitespace-nowrap">{count.format(daily.requests)} yêu cầu</span>
      {known || !daily.requests ? `${count.format(daily.tokens)} token` : "Chưa rõ số token"}
      {daily.missingTokens > 0 && (
        <span className="block text-xs text-amber-700 dark:text-amber-400">
          Thiếu số token của {count.format(daily.missingTokens)} yêu cầu
        </span>
      )}
    </>
  );
}

function RateLimit({ limit, row }) {
  if (limit?.remaining == null) {
    return row.observedAt || row.isBlocked ? "Không có thông tin hạn mức" : "—";
  }

  return (
    <>
      {count.format(limit.remaining)}
      <span className="block opacity-75">{date(limit.observedAt)}</span>
      {limit.stale && <span className="block text-amber-700 dark:text-amber-400">Dữ liệu đã hết hạn</span>}
      {limit.resetsAt && <span className="block opacity-75">Đặt lại {date(limit.resetsAt)}</span>}
    </>
  );
}

function KeyBudget({ row }) {
  if (row.keyBudgetStatus == null) return "—";
  if (row.keyBudgetStatus === "unavailable") return "Không thể kiểm tra";
  if (row.keyBudgetRemainingUsd == null) return "Không có hạn mức riêng";

  return (
    <>
      {usd.format(row.keyBudgetRemainingUsd)}
      <span className="block opacity-75">{date(row.keyBudgetObservedAt)}</span>
    </>
  );
}

export default function LlmUsage() {
  const { data, isPending, isFetching, isError, refetch } = useQuery({
    queryKey: ["admin", "llm-usage"],
    queryFn: ({ signal }) => adminService.getLlmUsage(signal),
    refetchOnWindowFocus: false,
  });

  return (
    <section className="my-1.5 shrink-0 overflow-hidden rounded-[24px] border border-[#E5E2D8] bg-white text-[#16171C] dark:border-gray-800 dark:bg-[#1C1D22] dark:text-gray-200">
      <div className="flex items-center justify-between gap-4 bg-[#F7F5EF] px-6 py-3.5 dark:bg-[#25272E]">
        <h3 className="type-card-title">Hạn mức mô hình AI</h3>
        <button
          type="button"
          onClick={() => refetch()}
          disabled={isFetching}
          className="type-button inline-flex items-center gap-2 rounded-lg border border-current px-3 py-1.5 disabled:opacity-50"
        >
          <RefreshCw className="size-4" aria-hidden="true" />
          Làm mới
        </button>
      </div>
      {isPending && <p role="status" className="px-6 py-5">Đang tải hạn mức…</p>}
      {isError && <p role="alert" className="px-6 py-5">Không thể tải hạn mức mô hình.</p>}
      {data?.length === 0 && <p className="px-6 py-5">Chưa có mô hình AI được cấu hình.</p>}
      {data?.length > 0 && (
        <div className="overflow-x-auto px-6 py-2">
          <p className="py-2 text-xs opacity-75">
            Thống kê từ 00:00 giờ Việt Nam, gồm cả lần thử lại và kiểm tra mô hình trong hệ thống.
            Các dòng cùng mã khóa dùng chung số liệu. Token chỉ tính theo phản hồi của nhà cung cấp.
          </p>
          <table className="w-full text-left text-sm">
            <thead>
              <tr className="border-b border-[#E5E2D8] dark:border-gray-800">
                {["Mô hình", "Vai trò", "Đã dùng hôm nay theo khóa", "Yêu cầu còn lại", "Token còn lại", "Hạn mức còn lại của khóa (USD)", "Lần gọi gần nhất"].map((label) => (
                  <th key={label} scope="col" className="min-w-28 px-3 py-3">{label}</th>
                ))}
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E5E2D8] dark:divide-gray-800">
              {data.map((row) => (
                <tr key={`${row.stage}-${row.priority}`} className="align-top">
                  <th scope="row" className="break-all px-3 py-3 font-medium">
                    {row.model}
                    <span className="block font-normal opacity-75">{row.name === "primary" ? "Chính" : row.name}</span>
                    {row.reportedModel && row.reportedModel !== row.model && (
                      <span className="block font-normal opacity-75">Đã dùng {row.reportedModel}</span>
                    )}
                  </th>
                  <td className="px-3 py-3">
                    {row.stage === "initial" ? "Gán nhãn" : "Đối chiếu"}
                    <span className="block opacity-75">Ưu tiên {row.priority}</span>
                  </td>
                  <td className="px-3 py-3"><DailyUsage daily={row.daily} /></td>
                  <td className="px-3 py-3"><RateLimit row={row} limit={row.requests} /></td>
                  <td className="px-3 py-3"><RateLimit row={row} limit={row.tokens} /></td>
                  <td className="px-3 py-3"><KeyBudget row={row} /></td>
                  <td className="px-3 py-3">
                    {row.isBlocked && row.blockReason === "HTTP 429" && (
                      <strong className="block text-amber-700 dark:text-amber-400">Đang bị giới hạn</strong>
                    )}
                    {row.observedAt ? (
                      <>
                        {date(row.observedAt)}
                        <span className="block">
                          {row.lastHttpStatus > 0 ? `HTTP ${row.lastHttpStatus}` : row.lastError}
                        </span>
                      </>
                    ) : row.blockReason || (row.daily?.requests ? "Chưa ghi nhận lần gọi mô hình" : "Chưa sử dụng")}
                    {row.retryAt && <span className="block opacity-75">Thử lại sau {date(row.retryAt)}</span>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
