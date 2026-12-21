// Class dùng chung của trang Điều phối nhiệm vụ (mẫu)
export const GHOST_BTN =
  "h-8 px-3 rounded-lg border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] type-button text-[#4A4C53] dark:text-gray-200 inline-flex items-center gap-1.5 hover:border-[#15803D] hover:text-[#15803D] cursor-pointer transition-colors whitespace-nowrap";
export const DANGER_BTN = GHOST_BTN.replaceAll("#15803D", "#B42318");
export const PRIMARY_BTN =
  "h-9 px-4 rounded-xl bg-[#15803D] text-white type-button inline-flex items-center justify-center gap-1.5 hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer whitespace-nowrap disabled:opacity-45 disabled:cursor-not-allowed";
export const CANCEL_BTN =
  "h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer";
export const SELECT =
  "h-9 w-full px-2.5 rounded-lg border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-meta text-[#16171C] dark:text-gray-100 outline-none cursor-pointer focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.12)]";
export const INPUT =
  "w-full h-10 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.12)]";
export const PANEL = "rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22]";
export const TONE = { late: "text-[#B42318] dark:text-[#F59B9B]", soon: "text-[#8B5E0F] dark:text-[#F4C46A]", ok: "text-[#6E7078] dark:text-gray-400" };
