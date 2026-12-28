// Trang mẫu "Nhân sự": mỗi người một dòng cho biết đang rảnh hay đang giữ mấy nhiệm vụ, và tỉ lệ đạt.
// Bấm vào dòng để xem từng nhiệm vụ đang ở giai đoạn nào và người đó đang làm tới đâu. Chỉ dùng dữ liệu minh hoạ.
import { Fragment, useRef, useState } from "react";
import { Check, ChevronDown, Search } from "lucide-react";
import { TASK_MANAGER_ACCENT } from "../../../constants/theme";
import Pagination from "../../../components/Pagination/Pagination";
import { CARD, FilterDropdown, POP_CSS } from "../../AdminTemplate/AdminAssignTasks/AssignedTaskList";
import { dmy, fmt, timeLeft } from "../TaskManagerTaskManagement/stageModel";
import { PANEL, TONE } from "../TaskManagerTaskManagement/styles";
import { PEOPLE } from "./mockData";
import { byLoad, isFree, isWaiting, stagesOf, summarize, WORKS } from "./peopleModel";

const FREE = "free";
const WAITING = "waiting";
const PAGE_SIZE = 10;
// Chia đều phần còn lại của bảng (trừ hàng tiêu đề và các đường kẻ, 45px) cho 10 người để cả trang vừa một màn hình, không phải cuộn
const ROW_HEIGHT = "md:h-[clamp(40px,calc((100cqh_-_45px)/10),60px)]";
// Cách gọi tỉ lệ của từng vai trò
const RATE = {
  Speaker: { title: "Tỉ lệ ghi âm đạt", detail: (p) => `${fmt(p.approvedCount)}/${fmt(p.reviewedCount)} bản đạt`, empty: "Chưa có bản nào được duyệt" },
  Reviewer: { title: "Tỉ lệ duyệt", detail: (p) => `Duyệt ${fmt(p.approvedCount)}, từ chối ${fmt(p.reviewedCount - p.approvedCount)}`, empty: "Chưa duyệt bản nào" },
};

// Ngày và số ngày còn lại trên một dòng để hàng thấp
function Deadline({ date, quiet }) {
  const { text, tone } = timeLeft(date);
  return (
    <span className="tabular-nums whitespace-nowrap text-[#16171C] dark:text-gray-100">
      {dmy(date).slice(0, 5)} <span className={`type-meta ${TONE[quiet ? "ok" : tone]}`}>· {text}</span>
    </span>
  );
}

function Rate({ person: p, role }) {
  if (p.rate === null) return <p className="type-meta text-[#6E7078] dark:text-gray-400">{RATE[role].empty}</p>;
  return (
    <p className="flex items-baseline gap-2 tabular-nums whitespace-nowrap">
      <span className="w-10 font-bold text-[#16171C] dark:text-gray-100">{p.rate}%</span>
      <span className="type-meta text-[#6E7078] dark:text-gray-400">{RATE[role].detail(p)}</span>
    </p>
  );
}

// Các giai đoạn của cả nhiệm vụ: đã qua, đang ở, chưa tới
function StageTrack({ task: t }) {
  const stages = stagesOf(t);
  return (
    <div className="flex gap-1.5" role="img" aria-label={`Đang ở giai đoạn ${t.stage} trên ${stages.length}: ${stages[t.stage - 1].name}`}>
      {stages.map((s) => {
        const past = s.key < t.stage;
        const now = s.key === t.stage;
        return (
          <span key={s.key} className="flex-1 min-w-0 max-w-[104px]">
            <span className={`block h-1 rounded-full ${past ? "bg-[#15803D]" : now ? "bg-[#8CCBA4] dark:bg-[#3F8F62]" : "bg-[#E9E6DC] dark:bg-gray-700"}`} />
            <span className={`mt-1 flex items-center gap-0.5 type-caption whitespace-nowrap ${now ? "font-bold text-[#16171C] dark:text-white" : "text-[#6E7078] dark:text-gray-400"}`}>
              {past && <Check className="max-md:hidden w-3 h-3 shrink-0 text-[#15803D] dark:text-[#7FD3A6]" />}{s.name}
            </span>
          </span>
        );
      })}
    </div>
  );
}

const DETAIL_ROW = "grid md:grid-cols-[minmax(0,1.1fr)_minmax(0,1.6fr)_minmax(0,1.1fr)_150px] items-center gap-x-5 gap-y-1.5 px-4";
function PersonTasks({ tasks }) {
  return (
    <div className={`${PANEL} overflow-hidden`}>
      <div className={`${DETAIL_ROW} max-md:hidden py-1.5 type-label text-[#6E7078] dark:text-gray-400 border-b border-[#EFEDE6] dark:border-gray-800`}>
        <span>Nhiệm vụ</span><span>Giai đoạn của nhiệm vụ</span><span>Công việc hiện tại</span><span>Hạn giai đoạn</span>
      </div>
      <ul>
        {tasks.map((t) => (
          <li key={t.taskId} className={`${DETAIL_ROW} py-2 type-ui border-b last:border-b-0 border-[#EFEDE6] dark:border-gray-800`}>
            <span className="text-[#16171C] dark:text-gray-100 truncate" title={t.taskName}>{t.taskName}</span>
            <StageTrack task={t} />
            {t.state === "doing" && <span className="tabular-nums text-[#16171C] dark:text-gray-100">{t.text} {fmt(t.done)}/{fmt(t.target)} {t.taskType === "Video" ? "video" : "câu"}</span>}
            {t.state === "waiting" && <span className="text-[#6E7078] dark:text-gray-400">{t.text}</span>}
            <Deadline date={t.deadline} quiet={t.state === "waiting"} />
          </li>
        ))}
      </ul>
    </div>
  );
}

// Mở và đóng trượt theo chiều cao. Mở xong mà phần dưới bị khuất thì cuộn nhẹ cho thấy hết
const EASE = "duration-300 ease-[cubic-bezier(0.2,0.8,0.2,1)] motion-reduce:transition-none";
function Collapse({ open, children }) {
  const ref = useRef(null);
  const onEnd = (e) => {
    if (open && e.target === e.currentTarget && e.propertyName === "grid-template-rows") ref.current.scrollIntoView({ block: "nearest", behavior: "smooth" });
  };
  return (
    <div ref={ref} inert={!open} onTransitionEnd={onEnd} className={`scroll-mt-[60px] grid transition-[grid-template-rows,opacity] ${EASE} ${open ? "grid-rows-[1fr] opacity-100" : "grid-rows-[0fr] opacity-0"}`}>
      <div className="min-h-0 overflow-hidden"><div className="px-4 pb-4 pt-1">{children}</div></div>
    </div>
  );
}

function Load({ person: p }) {
  if (isFree(p)) return <p className="text-[#1E7A4F] dark:text-[#7FD3A6]">Đang rảnh</p>;
  return (
    <p className="tabular-nums text-[#16171C] dark:text-gray-100">
      {p.doing + p.waiting} nhiệm vụ
      {p.waiting > 0 && <span className="text-[#6E7078] dark:text-gray-400">{p.doing ? `, ${p.waiting} đang chờ` : ", đang chờ"}</span>}
    </p>
  );
}

export default function TaskManagerPeopleSample() {
  const [role, setRole] = useState("Speaker");
  const [stage, setStage] = useState("all");
  const [query, setQuery] = useState("");
  const [openId, setOpenId] = useState(null);
  const [page, setPage] = useState(1);

  const people = PEOPLE[role].map((p) => summarize(role, p));
  const inStage = (p, key) => {
    if (key === "all") return true;
    if (key === FREE) return isFree(p);
    return key === WAITING ? isWaiting(p) : p.tasks.some((t) => t.work === key);
  };
  const stageOptions = [["all", "Tất cả"], [FREE, "Đang rảnh"], [WAITING, "Đang chờ"], ...WORKS[role].map((w) => [w, w])]
    .map(([value, label]) => ({ value, label, count: people.filter((p) => inStage(p, value)).length }));
  const q = query.trim().toLocaleLowerCase("vi");
  const rows = people
    .filter((p) => inStage(p, stage) && (!q || [p.fullName, ...p.tasks.map((t) => t.taskName)].some((v) => v.toLocaleLowerCase("vi").includes(q))))
    .sort(byLoad);
  const totalPages = Math.max(1, Math.ceil(rows.length / PAGE_SIZE));
  const from = (page - 1) * PAGE_SIZE;
  const shown = rows.slice(from, from + PAGE_SIZE);
  // Đổi trang, bộ lọc hay từ khoá thì đóng dòng đang mở
  const goTo = (next) => { setPage(next); setOpenId(null); };
  // Đang lọc hoặc tìm thì nhiệm vụ khớp đứng đầu phần chi tiết, để thấy ngay vì sao người này có trong danh sách
  const matches = (t) => (stage === "all" || stage === WAITING || t.work === stage) && (!q || t.taskName.toLocaleLowerCase("vi").includes(q));
  const matchFirst = (tasks) => [...tasks.filter(matches), ...tasks.filter((t) => !matches(t))];
  const chooseRole = (next) => { setRole(next); setStage("all"); goTo(1); };

  return (
    <div className="h-full min-h-0 flex flex-col text-left font-sans">
      <style>{POP_CSS}</style>
      <section className={`${CARD} flex-1 min-h-0 flex flex-col overflow-hidden`} aria-label="Danh sách nhân sự">
        <div className="shrink-0 px-4 py-3 border-b border-[#F0EEE6] dark:border-gray-800">
          <div className="flex flex-wrap items-center gap-2.5">
            <div className="inline-flex p-1 rounded-xl bg-[#F0EEE6] dark:bg-[#25272E]" role="group" aria-label="Vai trò">
              {Object.keys(PEOPLE).map((key) => (
                <button key={key} type="button" aria-pressed={role === key} onClick={() => chooseRole(key)} className={`h-7 px-3.5 rounded-lg type-ui cursor-pointer transition-colors ${role === key ? "bg-white dark:bg-[#1C1D22] font-label text-[#16171C] dark:text-white" : "text-[#6E7078] dark:text-gray-400 hover:text-[#16171C] dark:hover:text-white"}`}>
                  {key} <span className="tabular-nums">({PEOPLE[key].length})</span>
                </button>
              ))}
            </div>
            <label className="relative flex-1 min-w-[200px] max-w-[320px]">
              <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-[#6E7078]" />
              <input
                value={query}
                onChange={(e) => { setQuery(e.target.value); goTo(1); }}
                placeholder="Tìm người hoặc nhiệm vụ"
                aria-label="Tìm người hoặc nhiệm vụ"
                className="w-full h-9 pl-9 pr-3 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none placeholder:text-[#6E7078] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.12)]"
              />
            </label>
            <FilterDropdown label="Tình trạng" value={stage} options={stageOptions} onChange={(next) => { setStage(next); goTo(1); }} accent={TASK_MANAGER_ACCENT} />
          </div>
        </div>

        <div className="flex-1 min-h-0 overflow-auto md:[container-type:size]">
          {/* Điện thoại: các cột xếp dọc trong khối của từng người */}
          <table className="max-md:block w-full table-fixed text-left border-collapse type-ui">
            <thead className="max-md:hidden">
              <tr className="h-[33px] bg-[#F7F5EF] dark:bg-[#25272E] type-label whitespace-nowrap text-[#6E7078] dark:text-gray-400 border-b border-[#E5E2D8] dark:border-gray-800">
                <th scope="col" className="pl-4 pr-3 font-label w-[24%]">Người</th>
                <th scope="col" className="px-3 font-label">Nhiệm vụ đang làm</th>
                <th scope="col" className="px-3 font-label w-[24%]">{RATE[role].title}</th>
                <th className="w-[44px]" aria-label="Mở rộng" />
              </tr>
            </thead>
            <tbody className="max-md:block">
              {shown.map((p) => {
                const open = openId === p.userId;
                const canOpen = p.tasks.length > 0; // không giữ nhiệm vụ nào đang chạy thì không có gì để mở
                const toggle = () => canOpen && setOpenId(open ? null : p.userId);
                const accent = { boxShadow: `inset 3px 0 0 ${open ? TASK_MANAGER_ACCENT : "transparent"}` };
                const tint = `transition-[background-color,box-shadow] duration-300 ${open ? "bg-[#F7F5EF] dark:bg-[#25272E]" : ""}`;
                return (
                  <Fragment key={p.userId}>
                    <tr onClick={toggle} style={accent} className={`${ROW_HEIGHT} max-md:grid grid-cols-[minmax(0,1fr)_44px] items-center ${tint} ${canOpen ? "cursor-pointer" : ""} ${open ? "" : "hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"}`}>
                      <td className="pl-4 pr-3 py-2.5 md:py-0.5">
                        <p className="font-bold text-[#16171C] dark:text-gray-100 truncate" title={p.fullName}>{p.fullName}</p>
                      </td>
                      <td className="max-md:order-3 max-md:col-span-2 max-md:pl-4 max-md:pt-0 px-3 py-2.5 md:py-0.5">
                        <Load person={p} />
                      </td>
                      <td className="max-md:order-4 max-md:col-span-2 max-md:pl-4 max-md:pt-0 px-3 py-2.5 md:py-0.5">
                        <p className="md:hidden type-caption text-[#6E7078] dark:text-gray-400">{RATE[role].title}</p>
                        <Rate person={p} role={role} />
                      </td>
                      <td className="pr-3 py-2.5 md:py-0.5">
                        {canOpen && (
                          <button type="button" aria-expanded={open} aria-label={`${open ? "Thu gọn" : "Xem nhiệm vụ của"} ${p.fullName}`} onClick={(e) => { e.stopPropagation(); toggle(); }} className="w-7 h-7 rounded-lg inline-flex items-center justify-center text-[#6E7078] cursor-pointer hover:bg-white dark:hover:bg-gray-800">
                            <ChevronDown className={`w-4 h-4 transition-transform duration-300 motion-reduce:transition-none ${open ? "rotate-180" : ""}`} />
                          </button>
                        )}
                      </td>
                    </tr>
                    <tr style={accent} className={`max-md:block ${tint} border-b border-[#EFEDE6] dark:border-gray-800`}>
                      <td colSpan={4} className="max-md:block p-0">{canOpen && <Collapse open={open}><PersonTasks tasks={matchFirst(p.tasks)} /></Collapse>}</td>
                    </tr>
                  </Fragment>
                );
              })}
              {rows.length === 0 && <tr className="max-md:block"><td colSpan={4} className="max-md:block px-4 py-12 text-center type-ui text-[#6E7078] dark:text-gray-400">Không có ai khớp bộ lọc.</td></tr>}
            </tbody>
          </table>
        </div>

        <div className="relative shrink-0 border-t border-[#F0EEE6] dark:border-gray-800 px-4">
          <p className="sm:absolute sm:left-4 sm:top-1/2 sm:-translate-y-1/2 max-sm:pt-2 max-sm:text-center type-meta text-[#6E7078] dark:text-gray-400" aria-live="polite">
            {rows.length ? `${from + 1}–${from + shown.length} trong ${rows.length} người` : "0 người"}
          </p>
          <Pagination currentPage={page} totalPages={totalPages} onPageChange={goTo} accent={TASK_MANAGER_ACCENT} variant="soft" showPageSize={false} compact />
        </div>
      </section>
    </div>
  );
}
