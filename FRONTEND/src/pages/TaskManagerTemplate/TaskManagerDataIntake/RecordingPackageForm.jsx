import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { toast } from "sonner";
import { taskService } from "../../../services/taskService";

const errorMessage = (error, fallback) => error.response?.data?.detail || error.response?.data?.title || fallback;
const sources = [
  { kind: "free", label: "Kho tự do" },
  { kind: "wave", label: "Kho theo đợt" },
  { kind: "contribution", label: "Kho theo nhiệm vụ đóng góp" },
];

export default function RecordingPackageForm({ today, plusWeek, fieldClass }) {
  const [kind, setKind] = useState("free");
  const [sourceId, setSourceId] = useState("");
  const [page, setPage] = useState(1);
  const [wavePage, setWavePage] = useState(1);
  const [selected, setSelected] = useState([]);
  const [speakerIds, setSpeakerIds] = useState([]);
  const [reviewerIds, setReviewerIds] = useState([]);
  const [name, setName] = useState("");
  const [deadline, setDeadline] = useState(plusWeek);
  const [saving, setSaving] = useState(false);

  const sourceQuery = useQuery({
    queryKey: ["recording-package-sources", kind, wavePage],
    queryFn: async () => {
      if (kind === "wave") {
        const result = await taskService.getWaves({ page: wavePage, pageSize: 100 });
        return { rows: result.items.map((row) => ({
          id: row.waveId, name: row.waveName, domain: row.domain,
        })), hasNext: result.hasNext };
      }
      if (kind === "contribution") {
        const rows = await taskService.getTaskPools();
        return { rows: rows.map((row) => ({
          id: row.taskId, name: row.description || `Task #${row.taskId}`, domain: row.domain,
        })) };
      }
      const rows = await taskService.getDomainPools();
      return { rows: rows.map((row) => ({ id: row.domain, name: row.domainName, domain: row.domain })) };
    },
  });

  const source = sourceQuery.data?.rows.find((row) => String(row.id) === sourceId);
  const scriptQuery = useQuery({
    queryKey: ["recording-package-scripts", kind, sourceId, page],
    enabled: Boolean(source),
    queryFn: () => {
      const params = { page, pageSize: 20 };
      if (kind === "wave") return taskService.getWarehouseWaveScripts(sourceId, params);
      if (kind === "contribution") return taskService.getTaskPoolScripts(sourceId, params);
      return taskService.getDomainPoolScripts(sourceId, params);
    },
  });
  const people = useQuery({
    queryKey: ["recording-package-assignees"],
    queryFn: async () => {
      const [speakers, reviewers, minimum] = await Promise.all([
        taskService.getAssignableUsers("Recording"),
        taskService.getAssignableUsers("Review"),
        taskService.getMinimumRecordingReviewers(),
      ]);
      return { speakers, reviewers, minimum };
    },
  });

  const resetSource = (id) => {
    setSourceId(id);
    setPage(1);
    setSelected([]);
  };
  const canSubmit = source && speakerIds.length > 0 && selected.length >= speakerIds.length &&
    people.data && reviewerIds.length >= people.data.minimum && reviewerIds.length > 0;

  const submit = async (event) => {
    event.preventDefault();
    if (!canSubmit || saving) return;
    setSaving(true);
    try {
      const schedule = {
        domain: source.domain,
        waveId: kind === "wave" ? Number(sourceId) : null,
        startDate: today(),
        deadline: `${deadline}T23:59:59+07:00`,
      };
      const result = await taskService.createRecordingReview({
        recording: {
          ...schedule,
          taskType: "Recording",
          description: name.trim(),
          targetQty: selected.length,
          scriptIds: selected,
          assigneeUserIds: speakerIds,
          freePoolOnly: kind === "free",
          sourceContributionTaskId: kind === "contribution" ? Number(sourceId) : null,
        },
        review: {
          ...schedule,
          taskType: "Review",
          description: `Duyệt bản thu · ${name.trim()}`,
          targetQty: selected.length * 2,
          assigneeUserIds: reviewerIds,
        },
      });
      toast.success(`Đã giao nhiệm vụ thu âm #${result.recording.summary.taskId} và duyệt #${result.review.summary.taskId}.`);
      setSelected([]);
      setName("");
    } catch (error) {
      toast.error(errorMessage(error, "Không tạo được nhiệm vụ."));
      if ([409, 422].includes(error.response?.status)) setSelected([]);
    } finally {
      await scriptQuery.refetch();
      setSaving(false);
    }
  };

  const assignees = (label, rows, value, change) => (
    <label className="text-sm">{label}
      <select className={`${fieldClass} mt-1 h-28`} multiple value={value.map(String)}
        onChange={(event) => change(Array.from(event.target.selectedOptions, (option) => Number(option.value)))}>
        {rows?.map((row) => <option key={row.userId} value={row.userId}>{row.fullName || row.email}</option>)}
      </select>
    </label>
  );

  return (
    <section className="rounded-2xl border border-[#E5E2D8] bg-white p-5 sm:p-6">
      <h2 className="type-card-title">Giao gói câu thu âm và duyệt bản thu</h2>
      <form onSubmit={submit} className="mt-4 space-y-4">
        <fieldset disabled={saving} className="space-y-4">
          <div className="grid gap-4 sm:grid-cols-2">
            <label className="text-sm">Loại kho
              <select className={`${fieldClass} mt-1`} value={kind}
                onChange={(event) => { setKind(event.target.value); setWavePage(1); resetSource(""); }}>
                {sources.map((item) => <option key={item.kind} value={item.kind}>{item.label}</option>)}
              </select>
            </label>
            <label className="text-sm">Nguồn câu
              <select className={`${fieldClass} mt-1`} value={sourceId} onChange={(event) => resetSource(event.target.value)}>
                <option value="">Chọn nguồn câu</option>
                {sourceQuery.data?.rows.map((row) => <option key={row.id} value={row.id}>{row.name} · {row.domain}</option>)}
              </select>
            </label>
          </div>
          {kind === "wave" && (wavePage > 1 || sourceQuery.data?.hasNext) && (
            <div className="flex gap-3 text-sm">
              <button type="button" disabled={wavePage === 1} onClick={() => { setWavePage(wavePage - 1); resetSource(""); }}>Đợt trước</button>
              <button type="button" disabled={!sourceQuery.data?.hasNext} onClick={() => { setWavePage(wavePage + 1); resetSource(""); }}>Đợt tiếp theo</button>
            </div>
          )}
          {(sourceQuery.isError || scriptQuery.isError || people.isError) && <p role="alert">Không tải được dữ liệu phân công.</p>}
          {source && (
            <div className="space-y-2">
              <p className="text-sm" aria-live="polite">Đã chọn {selected.length} cặp câu</p>
              {scriptQuery.isFetching && <p className="text-sm">Đang tải câu…</p>}
              {scriptQuery.data?.items.map((row) => (
                <label key={row.scriptId} className="flex gap-3 rounded-xl border border-[#E5E2D8] p-3 text-sm">
                  <input type="checkbox" checked={selected.includes(row.scriptId)} disabled={row.isAvailable === false || (kind === "free" && row.waveId != null)}
                    onChange={(event) => setSelected(event.target.checked
                      ? [...selected, row.scriptId] : selected.filter((id) => id !== row.scriptId))} />
                  <span>{row.csContent}<span className="block text-[#6E7078]">{row.viContent}</span></span>
                </label>
              ))}
              {scriptQuery.data?.items.length === 0 && <p className="text-sm">Kho chưa có câu phù hợp.</p>}
              <div className="flex items-center gap-3 text-sm">
                <button type="button" disabled={page === 1} onClick={() => setPage(page - 1)}>Trang trước</button>
                <span>Trang {page}</span>
                <button type="button" disabled={!scriptQuery.data?.hasNext} onClick={() => setPage(page + 1)}>Trang sau</button>
              </div>
            </div>
          )}
          <div className="grid gap-4 sm:grid-cols-2">
            <label className="text-sm">Tên nhiệm vụ
              <input className={`${fieldClass} mt-1`} required maxLength={980} value={name} onChange={(event) => setName(event.target.value)} />
            </label>
            <label className="text-sm">Hạn chót
              <input className={`${fieldClass} mt-1`} required type="date" min={today()} value={deadline} onChange={(event) => setDeadline(event.target.value)} />
            </label>
            {assignees("Speaker", people.data?.speakers, speakerIds, setSpeakerIds)}
            {assignees(`Reviewer${people.data ? ` (tối thiểu ${people.data.minimum})` : ""}`, people.data?.reviewers, reviewerIds, setReviewerIds)}
          </div>
          <button disabled={!canSubmit || !name.trim()} className="rounded-xl bg-[#2F855A] px-4 py-2.5 text-sm font-semibold text-white disabled:opacity-50">
            {saving ? "Đang giao…" : "Tạo và giao nhiệm vụ"}
          </button>
        </fieldset>
      </form>
    </section>
  );
}
