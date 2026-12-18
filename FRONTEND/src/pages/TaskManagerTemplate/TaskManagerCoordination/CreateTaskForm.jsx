// Form tạo nhiệm vụ của Task Manager. Backend tự giao cho người tạo và tự chọn câu trong kho.
import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { toast } from "sonner";
import { ArrowRight, Calendar, Check, ChevronDown, Clapperboard, MessageSquarePlus, Mic, Search, X } from "lucide-react";
import { ADMIN_ACCENT, DANGER } from "../../../constants/theme";
import { WAREHOUSE_KEYS, apiMessage, warehouseService } from "../../../services/warehouseService";
import { fmt, topicName } from "../TaskManagerWarehouse/warehouseHelpers";

// Backend nhận tối đa 3 video cho 1 nhiệm vụ
const MAX_VIDEOS = 3;

const TYPES = [
  { key: "Recording", label: "Ghi âm", icon: Mic, hint: "Lấy câu sẵn sàng từ kho để speaker ghi âm." },
  { key: "Contribution", label: "Câu đóng góp", icon: MessageSquarePlus, hint: "Speaker viết câu mới theo chủ đề, duyệt xong đưa vào kho." },
  { key: "Video", label: "Video hội thoại", icon: Clapperboard, hint: "Duyệt câu cắt từ video đang có." },
];

const CARD = "bg-white dark:bg-[#1C1D22] rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)]";
const INPUT =
  "w-full h-10 px-3.5 bg-[#F7F5EF] dark:bg-[#25272E] border border-[#E5E2D8] dark:border-gray-700 rounded-xl type-ui text-[#16171C] dark:text-white outline-none transition-all placeholder:text-[#9A9CA3] focus:border-[#15803D] focus:shadow-[0_0_0_4px_rgba(22,163,74,0.1)]";

const formatDMY = (iso) => (iso && iso.length >= 10 ? iso.slice(0, 10).split("-").reverse().join("/") : "");
const mmss = (sec = 0) => `${Math.floor(sec / 60)}:${String(Math.round(sec % 60)).padStart(2, "0")}`;

const todayISO = () => {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
};
const daysBetweenISO = (a, b) => Math.round((new Date(`${b}T00:00:00`) - new Date(`${a}T00:00:00`)) / 86400000);

const emptyForm = () => ({ startDate: todayISO(), endDate: "", waveId: "", topic: "", taskName: "", targetQty: "100", videoIds: [] });

// Chọn nhiều video: tìm theo tên, tối đa 3 video
function VideoPicker({ videos, loading, loadError, value, onChange, error }) {
  const [query, setQuery] = useState("");
  const q = query.trim().toLowerCase();
  const assignable = videos.filter((v) => !q || (v.title || "").toLowerCase().includes(q));
  const full = value.length >= MAX_VIDEOS;
  const toggle = (id) => onChange(value.includes(id) ? value.filter((x) => x !== id) : [...value, id]);
  return (
    <div>
      <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">
        Chọn video <span className="font-regular text-[#9A9CA3]">(tối đa {MAX_VIDEOS})</span>
      </span>
      <div className={`mt-1 rounded-xl border overflow-hidden ${error ? "border-[#E24B4A]" : "border-[#E5E2D8] dark:border-gray-700"}`}>
        <div className="flex items-center gap-2 px-3 py-2 bg-[#F7F5EF] dark:bg-[#25272E] border-b border-[#E5E2D8] dark:border-gray-700">
          <Search className="w-4 h-4 text-[#9A9CA3] shrink-0" />
          <input
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder="Tìm theo tên video"
            className="flex-1 min-w-0 bg-transparent outline-none type-ui text-[#16171C] dark:text-white placeholder:text-[#9A9CA3]"
          />
          <span className="type-caption text-[#9A9CA3] whitespace-nowrap">
            Đã chọn {value.length} / {MAX_VIDEOS}
          </span>
        </div>
        <div className="max-h-[208px] overflow-y-auto divide-y divide-[#F0EEE6] dark:divide-gray-800">
          {loading ? (
            <p className="px-3 py-4 text-center type-meta text-[#9A9CA3]">Đang tải danh sách video...</p>
          ) : loadError ? (
            <p className="px-3 py-4 text-center type-meta" style={{ color: DANGER }}>{loadError}</p>
          ) : (
            <>
              {assignable.map((v) => {
                const picked = value.includes(v.sourceVideoId);
                return (
                  <label
                    key={v.sourceVideoId}
                    className={`grid grid-cols-[16px_minmax(0,1fr)_48px] items-center gap-3 px-3 py-2 ${full && !picked ? "opacity-50 cursor-not-allowed" : "cursor-pointer hover:bg-[#F7F5EF]/70 dark:hover:bg-[#25272E]/50"} ${picked ? "bg-[#15803D]/[0.04]" : ""}`}
                  >
                    <input type="checkbox" checked={picked} disabled={full && !picked} onChange={() => toggle(v.sourceVideoId)} className="w-4 h-4 accent-[#15803D]" />
                    <span className="min-w-0">
                      <span className="block type-ui text-[#16171C] dark:text-gray-100 truncate">{v.title || "(chưa có tiêu đề)"}</span>
                      <span className="block type-caption text-[#9A9CA3] truncate">{(v.youtubeUrl || "").replace(/^https?:\/\//, "")}</span>
                    </span>
                    <span className="type-meta tabular-nums text-right text-[#6E7078]">{mmss(v.durationSec)}</span>
                  </label>
                );
              })}
              {assignable.length === 0 && (
                <p className="px-3 py-4 text-center type-meta text-[#9A9CA3]">{q ? "Không có video nào khớp." : "Chưa có video nào sẵn sàng để giao."}</p>
              )}
            </>
          )}
        </div>
      </div>
      {error && (
        <span className="mt-1 block type-caption" style={{ color: DANGER }}>
          {error}
        </span>
      )}
    </div>
  );
}

function DateInputVN({ value, min, onChange, ariaLabel }) {
  const inputRef = useRef(null);
  const openPicker = () => {
    const el = inputRef.current;
    if (!el) return;
    if (typeof el.showPicker === "function") el.showPicker();
    else el.focus();
  };
  return (
    <div
      onClick={openPicker}
      className={`${INPUT} relative flex items-center justify-between gap-2 cursor-pointer tabular-nums`}
    >
      <span className={value ? "text-[#16171C] dark:text-white" : "text-[#9A9CA3]"}>
        {value ? formatDMY(value) : "dd/mm/yyyy"}
      </span>
      <Calendar className="w-4 h-4 shrink-0 text-[#9A9CA3]" aria-hidden="true" />
      <input
        ref={inputRef}
        type="date"
        aria-label={ariaLabel}
        min={min}
        value={value}
        onChange={onChange}
        className="absolute inset-0 w-full h-full opacity-0 cursor-pointer"
      />
    </div>
  );
}

function Field({ label, error, hint, children }) {
  return (
    <label className="block">
      <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">{label}</span>
      <div className="mt-1">{children}</div>
      {error ? (
        <span className="mt-1 block type-caption" style={{ color: DANGER }}>
          {error}
        </span>
      ) : (
        hint && <span className="mt-1 block type-caption text-[#9A9CA3]">{hint}</span>
      )}
    </label>
  );
}

function WaveDropdown({ value, options, topics, onChange }) {
  const [open, setOpen] = useState(false);
  const ref = useRef(null);
  const selected = options.find((b) => String(b.waveId) === String(value));

  useEffect(() => {
    if (!open) return;
    const onDown = (e) => {
      if (ref.current && !ref.current.contains(e.target)) setOpen(false);
    };
    const onEsc = (e) => {
      if (e.key === "Escape") {
        e.stopPropagation();
        setOpen(false);
      }
    };
    document.addEventListener("mousedown", onDown);
    document.addEventListener("keydown", onEsc);
    return () => {
      document.removeEventListener("mousedown", onDown);
      document.removeEventListener("keydown", onEsc);
    };
  }, [open]);

  const formatOption = (w) => `${w.waveName} · ${topicName(w.domain, topics)} · ${fmt(w.counts.available)} câu sẵn sàng`;

  return (
    <div ref={ref} className="relative">
      <button
        type="button"
        aria-haspopup="listbox"
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
        className={`${INPUT} flex items-center justify-between gap-2 text-left cursor-pointer`}
      >
        <span className={`truncate ${selected ? "text-[#16171C] dark:text-white" : "text-[#9A9CA3]"}`}>
          {selected ? formatOption(selected) : "Chọn kho"}
        </span>
        <ChevronDown className={`w-4 h-4 shrink-0 text-[#9A9CA3] transition-transform duration-200 ${open ? "rotate-180" : ""}`} />
      </button>

      {open && (
        <ul
          role="listbox"
          className="dropdown-pop absolute z-40 left-0 right-0 top-11 max-h-60 overflow-y-auto p-1 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#1C1D22] shadow-[0_12px_32px_rgba(16,17,20,0.16)]"
        >
          {options.length === 0 ? (
            <li className="px-3 py-2.5 type-ui text-[#9A9CA3]">Không có kho nào còn câu sẵn sàng.</li>
          ) : (
            options.map((b) => {
              const active = String(b.waveId) === String(value);
              return (
                <li key={b.waveId}>
                  <button
                    type="button"
                    role="option"
                    aria-selected={active}
                    onClick={() => {
                      onChange(String(b.waveId));
                      setOpen(false);
                    }}
                    className={`w-full flex items-center gap-2 px-2.5 py-2 rounded-lg type-ui text-left cursor-pointer ${
                      active
                        ? "bg-[#15803D]/[0.06] text-[#15803D] dark:text-[#86EFAC] font-label"
                        : "text-[#16171C] dark:text-gray-200 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
                    }`}
                  >
                    <span className="w-4 shrink-0">{active && <Check className="w-4 h-4" />}</span>
                    <span className="truncate">{formatOption(b)}</span>
                  </button>
                </li>
              );
            })
          )}
        </ul>
      )}
    </div>
  );
}

export default function CreateTaskForm({ managerId, waves, wavesError, topics, onCreated, onCancel }) {
  const [type, setType] = useState("Recording");
  const [form, setForm] = useState(emptyForm);
  const [touched, setTouched] = useState(false);
  const [submitting, setSubmitting] = useState(false);

  const videosQuery = useQuery({
    queryKey: [...WAREHOUSE_KEYS.videos, "assignable"],
    queryFn: warehouseService.getAssignableVideos,
    enabled: type === "Video",
    staleTime: 0,
  });

  // Chỉ hiện đợt còn câu sẵn sàng
  const waveOptions = waves.filter((w) => (w.counts?.available || 0) > 0);

  const set = (key) => (e) => setForm((f) => ({ ...f, [key]: e.target.value }));
  const changeType = (key) => {
    setType(key);
    setForm((f) => ({ ...f, waveId: "", topic: "", targetQty: "100", videoIds: [] }));
    setTouched(false);
  };

  const wave = waveOptions.find((w) => String(w.waveId) === form.waveId) || null;
  const available = wave?.counts.available || 0;
  const today = todayISO();
  const parsedQty = Number(form.targetQty);
  const validQty = Number.isInteger(parsedQty) && parsedQty >= 1;

  const errors = {
    taskName: !form.taskName.trim() ? "Nhập tên nhiệm vụ." : "",
    startDate: !form.startDate ? "Chọn ngày bắt đầu." : form.startDate < today ? "Ngày bắt đầu phải từ hôm nay trở đi." : "",
    endDate: !form.endDate
      ? "Chọn ngày kết thúc."
      : form.startDate && form.endDate <= form.startDate
        ? "Ngày kết thúc phải sau ngày bắt đầu."
        : "",
    ...(type === "Video"
      ? { videoIds: form.videoIds.length === 0 ? "Chọn ít nhất 1 video." : "" }
      : type === "Recording"
        ? {
            waveId: !wave ? "Chọn kho." : "",
            targetQty: !validQty ? "Nhập chỉ tiêu." : wave && parsedQty > available ? `Kho chỉ còn ${fmt(available)} câu sẵn sàng.` : "",
          }
        : {
            topic: !form.topic ? "Chọn chủ đề." : "",
            targetQty: !validQty ? "Nhập số câu cần đóng góp." : "",
          }),
  };
  const show = (key) => (touched ? errors[key] : "");

  const submit = async (e) => {
    e.preventDefault();
    setTouched(true);
    if (Object.values(errors).some(Boolean) || submitting) return;

    const common = {
      taskType: type,
      ...(managerId != null ? { managerId } : {}),
      description: form.taskName.trim(),
      startDate: form.startDate,
      deadline: `${form.endDate}T23:59:59+07:00`,
    };
    const byType = {
      // Chỉ lấy câu của đợt đã chọn, backend tự chọn câu
      Recording: () => ({ waveId: wave.waveId, warehouseWaveOnly: true, domain: wave.domain, targetQty: parsedQty }),
      // Tạo đợt cùng tên để câu đóng góp được duyệt hiện trong Kho câu
      Contribution: () => ({ waveId: null, createWaveFromTaskName: true, domain: form.topic, targetQty: parsedQty }),
      // Video không có chủ đề riêng nhưng API bắt buộc có domain
      Video: () => ({
        waveId: null,
        warehouseVideoOnly: true,
        videoIds: form.videoIds,
        domain: topics[0]?.code || "DailyLife",
        targetQty: form.videoIds.length,
      }),
    };

    setSubmitting(true);
    try {
      await warehouseService.createTask({ ...common, ...byType[type]() });
    } catch (err) {
      toast.error(apiMessage(err, "Tạo nhiệm vụ thất bại."));
      setSubmitting(false);
      return;
    }
    toast.success("Đã tạo nhiệm vụ.");
    await onCreated();
  };

  const span = form.startDate && form.endDate && form.endDate > form.startDate ? daysBetweenISO(form.startDate, form.endDate) : null;
  const periodError = show("startDate") || show("endDate");
  const period = (
    <div className="sm:col-span-2">
      <span className="type-meta font-label text-[#6E7078] dark:text-gray-400">Thời gian thực hiện</span>
      <div className="mt-1 grid grid-cols-[minmax(0,1fr)_auto_minmax(0,1fr)] items-center gap-2">
        <DateInputVN ariaLabel="Ngày bắt đầu" min={today} value={form.startDate} onChange={set("startDate")} />
        <ArrowRight className="w-4 h-4 text-[#9A9CA3]" aria-hidden="true" />
        <DateInputVN ariaLabel="Ngày kết thúc" min={form.startDate || today} value={form.endDate} onChange={set("endDate")} />
      </div>
      {periodError ? (
        <span className="mt-1 block type-caption" style={{ color: DANGER }}>
          {periodError}
        </span>
      ) : (
        <span className="mt-1 block type-caption text-[#9A9CA3]">
          {span ? `Kéo dài ${span} ngày.` : "Bắt đầu mặc định là hôm nay; chọn ngày kết thúc."}
        </span>
      )}
    </div>
  );

  return (
    <form onSubmit={submit} noValidate className={`${CARD} w-full max-w-2xl max-h-[90vh] overflow-y-auto px-5 py-4`} onClick={(e) => e.stopPropagation()}>
      <div className="flex items-center justify-between">
        <p id="create-task-title" className="type-label font-label text-[#16171C] dark:text-gray-200">Tạo nhiệm vụ mới</p>
        <button type="button" onClick={onCancel} aria-label="Đóng" className="p-1 rounded-lg text-[#9A9CA3] hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer">
          <X className="w-4 h-4" />
        </button>
      </div>

      <div role="radiogroup" aria-label="Loại task" className="mt-3 grid grid-cols-1 sm:grid-cols-3 gap-2">
        {TYPES.map((t) => {
          const active = type === t.key;
          const Icon = t.icon;
          return (
            <button
              key={t.key}
              type="button"
              role="radio"
              aria-checked={active}
              onClick={() => changeType(t.key)}
              className={`text-left px-3.5 py-3 rounded-xl border transition-colors cursor-pointer ${
                active ? "border-[#15803D] bg-[#15803D]/[0.05]" : "border-[#E5E2D8] dark:border-gray-700 hover:bg-[#F7F5EF] dark:hover:bg-[#25272E]"
              }`}
            >
              <span className="flex items-center gap-2 type-ui font-label" style={{ color: active ? ADMIN_ACCENT : undefined }}>
                <Icon className="w-4 h-4" /> {t.label}
              </span>
              <span className="mt-0.5 block type-caption text-[#9A9CA3]">{t.hint}</span>
            </button>
          );
        })}
      </div>

      <div className="mt-4 grid grid-cols-1 sm:grid-cols-2 gap-3">
        <div className="sm:col-span-2">
          <Field label="Tên nhiệm vụ" error={show("taskName")}>
            <input
              maxLength={255}
              value={form.taskName}
              onChange={set("taskName")}
              placeholder={
                type === "Recording"
                  ? "Ghi âm câu công nghệ tháng 12"
                  : type === "Video"
                    ? "Duyệt video hội thoại tháng 12"
                    : "Câu về đời sống văn phòng"
              }
              className={INPUT}
            />
          </Field>
        </div>

        <div className="sm:col-span-2">
          {type === "Video" ? (
            <VideoPicker
              videos={videosQuery.data || []}
              loading={videosQuery.isPending}
              loadError={videosQuery.isError ? apiMessage(videosQuery.error, "Không tải được danh sách video.") : ""}
              value={form.videoIds}
              onChange={(ids) => setForm((f) => ({ ...f, videoIds: ids }))}
              error={show("videoIds")}
            />
          ) : type === "Recording" ? (
            <Field
              label="Lấy câu từ kho"
              error={wavesError ? "Không tải được danh sách kho câu. Vui lòng thử lại sau." : show("waveId")}
              hint="Chỉ lấy câu sẵn sàng trong kho đã chọn."
            >
              <WaveDropdown value={form.waveId} options={waveOptions} topics={topics} onChange={(waveId) => setForm((f) => ({ ...f, waveId }))} />
            </Field>
          ) : (
            <Field label="Chủ đề" error={show("topic")} hint="Hệ thống tạo 1 đợt cùng tên nhiệm vụ trong Kho câu để chứa câu được duyệt.">
              <select value={form.topic} onChange={set("topic")} className={`${INPUT} cursor-pointer`}>
                <option value="">Chọn chủ đề</option>
                {topics.map((t) => (
                  <option key={t.code} value={t.code}>
                    {t.name}
                  </option>
                ))}
              </select>
            </Field>
          )}
        </div>

        {type === "Video" ? null : type === "Recording" ? (
          <Field
            label="Chỉ tiêu (câu)"
            error={show("targetQty")}
          >
            <input
              type="number"
              min={1}
              step={1}
              max={available || undefined}
              disabled={!wave}
              value={form.targetQty}
              onChange={set("targetQty")}
              placeholder={wave ? "100" : "Chọn kho trước"}
              className={`${INPUT} tabular-nums ${!wave ? "opacity-60 cursor-not-allowed" : ""}`}
            />
          </Field>
        ) : (
          <Field label="Số câu cần đóng góp" error={show("targetQty")}>
            <input
              type="number"
              min={1}
              step={1}
              value={form.targetQty}
              onChange={set("targetQty")}
              placeholder="100"
              className={`${INPUT} tabular-nums`}
            />
          </Field>
        )}

        {period}
      </div>

      {type === "Recording" && wave && validQty && (
        <p className="mt-4 px-3.5 py-2.5 rounded-xl bg-[#F7F5EF] dark:bg-[#25272E] type-ui text-[#16171C] dark:text-gray-100">
          Ghi âm <b className="font-label tabular-nums">{fmt(parsedQty)}</b> câu từ{" "}
          <b className="font-label">
            {wave.waveName}
          </b>
        </p>
      )}

      <div className="mt-4 flex justify-end gap-2">
        <button
          type="button"
          onClick={onCancel}
          disabled={submitting}
          className="h-9 px-4 rounded-xl border border-[#E5E2D8] dark:border-gray-700 bg-white dark:bg-[#25272E] type-button text-[#6E7078] dark:text-gray-300 hover:bg-[#F7F5EF] dark:hover:bg-gray-800 cursor-pointer disabled:opacity-50"
        >
          Huỷ
        </button>
        <button
          type="submit"
          disabled={submitting}
          style={{ backgroundColor: ADMIN_ACCENT }}
          className="h-9 px-4 rounded-xl text-white type-button inline-flex items-center gap-1.5 hover:opacity-90 active:scale-[0.99] transition-all cursor-pointer disabled:opacity-50"
        >
          <Check className="w-4 h-4" /> {submitting ? "Đang tạo..." : "Tạo nhiệm vụ"}
        </button>
      </div>
    </form>
  );
}
