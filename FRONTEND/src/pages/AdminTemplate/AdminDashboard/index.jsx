import { useState, useMemo, useEffect } from "react";
import { 
  User, 
  Clock, 
  AlertTriangle 
} from "lucide-react";

import {
  ADMIN_ACCENT,
  TASK_MANAGER_ACCENT,
  REVIEWER_ACCENT,
  SPEAKER_ACCENT,
  SUCCESS,
  DANGER,
  WARNING
} from "../../../constants/theme";
import { adminService } from "../../../services/adminService";
import { getRejectionReasonsApi } from "../../../services/reviewerApi";

// Helper parse trạng thái backend
const parseBeRecordingStatus = (statusFromBe) => {
  if (statusFromBe !== undefined && statusFromBe !== null && statusFromBe !== "") {
    const str = String(statusFromBe).trim().toLowerCase();
    if (["approved", "accepted", "1"].includes(str)) return "Approved";
    if (["rejected", "discarded", "2"].includes(str)) return "Rejected";
    if (str === "qcfailed") return "QcFailed";
    if (["pending", "pendingreview", "0", "3"].includes(str)) return "Pending";
  }
  return "Pending";
};

export default function AdminDashboard() {
  const [roleCounts, setRoleCounts] = useState({});
  const [pairedRecordingsDataset, setPairedRecordingsDataset] = useState([]);
  const [rejectionStats, setRejectionStats] = useState([]);
  const [reasonLabels, setReasonLabels] = useState({});

  useEffect(() => {
    let active = true;
    const reportError = (error) => console.error("Lỗi khi tải dữ liệu dashboard:", error);

    for (const role of ["TaskManager", "Reviewer", "Speaker"]) {
      adminService.getUsers({ role, pageSize: 1 }).then(({ total }) => {
        if (active) setRoleCounts((counts) => ({ ...counts, [role]: total }));
      }).catch(reportError);
    }

    adminService.getRejectionStats().then((stats) => {
      if (active) setRejectionStats(stats);
    }).catch(reportError);

    getRejectionReasonsApi({ activeOnly: false }).then((reasons) => {
      if (active) setReasonLabels(Object.fromEntries(
        reasons.map(({ reasonCode, description }) => [reasonCode, description]),
      ));
    }).catch(reportError);

    async function loadPairs() {
      const pairs = [];
      let page = 1;
      let totalPages;
      do {
        const result = await adminService.getAdminRecordingPairs({ page, pageSize: 100 });
        if (!active) return;
        pairs.push(...result.items.map((pair) => ({
          durationSec: pair.totalDurationSec,
          status: parseBeRecordingStatus(pair.status),
        })).filter((pair) => pair.status !== "QcFailed"));
        totalPages = result.totalPages;
        page++;
      } while (page <= totalPages);

      setPairedRecordingsDataset(pairs);
    }

    loadPairs().catch(reportError);
    return () => { active = false; };
  }, []);

  const { TaskManager: taskManagersCount = 0, Reviewer: reviewersCount = 0, Speaker: speakersCount = 0 } = roleCounts;

  const qualityStats = useMemo(() => {
    let totalDuration = 0;
    let approvedCount = 0;
    let rejectedCount = 0;
    let pendingCount = 0;

    pairedRecordingsDataset.forEach((rec) => {
      totalDuration += rec.durationSec || 0;
      
      const status = rec.status || "Pending";
      if (status === "Approved") approvedCount++;
      else if (status === "Rejected") rejectedCount++;
      else pendingCount++;

    });

    const totalRecs = pairedRecordingsDataset.length;
    const approvalRate = totalRecs > 0 ? Math.round((approvedCount / totalRecs) * 100) : 0;

    const roundedDuration = Math.round(totalDuration);
    const minutes = Math.floor(roundedDuration / 60);
    const remainingSec = roundedDuration % 60;
    const formattedDuration = minutes > 0 ? `${minutes}m ${remainingSec}s` : `${roundedDuration}s`;

    return {
      totalRecs,
      formattedDuration,
      approvedCount,
      rejectedCount,
      pendingCount,
      approvalRate,
    };
  }, [pairedRecordingsDataset]);

  const reviewR = 20;
  const reviewCIRC = 2 * Math.PI * reviewR;
  const approvedDash = qualityStats.totalRecs > 0 ? (qualityStats.approvedCount / qualityStats.totalRecs) * reviewCIRC : 0;
  const rejectedDash = qualityStats.totalRecs > 0 ? (qualityStats.rejectedCount / qualityStats.totalRecs) * reviewCIRC : 0;
  const pendingDash = qualityStats.totalRecs > 0 ? (qualityStats.pendingCount / qualityStats.totalRecs) * reviewCIRC : 0;

  return (
    <div className="max-w-6xl mx-auto space-y-6 text-left font-sans p-1 transition-colors flex flex-col justify-start">

      {/* 1. NHÓM THỐNG KÊ NHÂN SỰ VAI TRÒ */}
      <div className="grid grid-cols-1 md:grid-cols-3 gap-3.5">
        <div className="bg-white dark:bg-[#1C1D22] p-4 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-3.5 transition-all hover:shadow-[0_4px_12px_rgba(16,17,20,0.06)]">
          <div 
            className="w-10 h-10 rounded-2xl shrink-0 flex items-center justify-center" 
            style={{ backgroundColor: `${TASK_MANAGER_ACCENT}1A`, color: TASK_MANAGER_ACCENT }}
          >
            <User className="w-5 h-5" />
          </div>
          <div>
            <p className="type-label text-[#6E7078] dark:text-gray-400">Số Task Manager</p>
            <h3 className="type-stat text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {taskManagersCount} <span className="type-label font-normal text-[#6E7078] dark:text-gray-400">người</span>
            </h3>
          </div>
        </div>

        <div className="bg-white dark:bg-[#1C1D22] p-4 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-3.5 transition-all hover:shadow-[0_4px_12px_rgba(16,17,20,0.06)]">
          <div 
            className="w-10 h-10 rounded-2xl shrink-0 flex items-center justify-center" 
            style={{ backgroundColor: `${REVIEWER_ACCENT}1A`, color: REVIEWER_ACCENT }}
          >
            <User className="w-5 h-5" />
          </div>
          <div>
            <p className="type-label text-[#6E7078] dark:text-gray-400">Số Reviewer</p>
            <h3 className="type-stat text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {reviewersCount} <span className="type-label font-normal text-[#6E7078] dark:text-gray-400">người</span>
            </h3>
          </div>
        </div>

        <div className="bg-white dark:bg-[#1C1D22] p-4 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-3.5 transition-all hover:shadow-[0_4px_12px_rgba(16,17,20,0.06)]">
          <div 
            className="w-10 h-10 rounded-2xl shrink-0 flex items-center justify-center" 
            style={{ backgroundColor: `${SPEAKER_ACCENT}1A`, color: SPEAKER_ACCENT }}
          >
            <User className="w-5 h-5" />
          </div>
          <div>
            <p className="type-label text-[#6E7078] dark:text-gray-400">Số Speaker</p>
            <h3 className="type-stat text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {speakersCount} <span className="type-label font-normal text-[#6E7078] dark:text-gray-400">người</span>
            </h3>
          </div>
        </div>
      </div>

      {/* 2. NHÓM THỐNG KÊ CHẤT LƯỢNG DỮ LIỆU */}
      <div className="grid grid-cols-1 md:grid-cols-2 gap-3.5">
        {/* Ô 1: THỜI LƯỢNG AUDIO */}
        <div className="bg-white dark:bg-[#1C1D22] p-4.5 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-4 transition-all">
          <div 
            className="w-11 h-11 rounded-2xl shrink-0 flex items-center justify-center" 
            style={{ backgroundColor: `${ADMIN_ACCENT}1A`, color: ADMIN_ACCENT }}
          >
            <Clock className="w-5 h-5" />
          </div>
          <div>
            <p className="type-label text-[#6E7078] dark:text-gray-400">Thời lượng bản thu</p>
            <h3 className="type-section text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {qualityStats.formattedDuration}
            </h3>
          </div>
        </div>

        {/* Ô 2: TỔNG SỐ CẶP BẢN THU ĐƯỢC DUYỆT / BỊ TỪ CHỐI / ĐANG CHỜ DUYỆT */}
        <div className="bg-white dark:bg-[#1C1D22] p-4.5 rounded-2xl border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] flex items-center gap-4 transition-all">
          <div className="relative w-[50px] h-[50px] shrink-0">
            <svg width="50" height="50" viewBox="0 0 48 48">
              <circle cx="24" cy="24" r={reviewR} fill="none" className="stroke-[#F0EEE6] dark:stroke-gray-700 transition-colors" strokeWidth="4.5" />
              {approvedDash > 0 && (
                <circle
                  cx="24" cy="24" r={reviewR} fill="none" stroke={SUCCESS} strokeWidth="4.5"
                  strokeDasharray={`${approvedDash} ${reviewCIRC}`}
                  strokeDashoffset={0}
                  transform="rotate(-90 24 24)"
                  className="transition-all duration-500"
                />
              )}
              {rejectedDash > 0 && (
                <circle
                  cx="24" cy="24" r={reviewR} fill="none" stroke={DANGER} strokeWidth="4.5"
                  strokeDasharray={`${rejectedDash} ${reviewCIRC}`}
                  strokeDashoffset={-approvedDash}
                  transform="rotate(-90 24 24)"
                  className="transition-all duration-500"
                />
              )}
              {pendingDash > 0 && (
                <circle
                  cx="24" cy="24" r={reviewR} fill="none" stroke={WARNING} strokeWidth="4.5"
                  strokeDasharray={`${pendingDash} ${reviewCIRC}`}
                  strokeDashoffset={-(approvedDash + rejectedDash)}
                  transform="rotate(-90 24 24)"
                  className="transition-all duration-500"
                />
              )}
            </svg>
            <div className="absolute inset-0 flex items-center justify-center type-caption font-bold font-sans text-[#16171C] dark:text-gray-100 tabular-nums">
              {qualityStats.totalRecs.toLocaleString('vi-VN')}
            </div>
          </div>
          <div className="min-w-0">
            <p className="type-label text-[#6E7078] dark:text-gray-400 truncate">Tổng số cặp bản thu được duyệt / bị từ chối / đang chờ duyệt</p>
            <h3 className="type-card-title text-[#16171C] dark:text-gray-100 font-sans mt-0.5">
              {qualityStats.totalRecs.toLocaleString('vi-VN')} <span className="type-label font-normal text-[#6E7078] dark:text-gray-400">cặp bản thu</span>
            </h3>
            <p className="type-caption mt-0.5 whitespace-nowrap">
              <span style={{ color: SUCCESS }}>●</span> <span className="font-bold text-[#16171C] dark:text-gray-100">{qualityStats.approvedCount}</span> <span className="text-[#6E7078] dark:text-gray-400">đã duyệt</span>{' '}
               <span style={{ color: DANGER }}>●</span> <span className="font-bold text-[#16171C] dark:text-gray-100">{qualityStats.rejectedCount}</span> <span className="text-[#6E7078] dark:text-gray-400">từ chối</span>{' '}
               <span style={{ color: WARNING }}>●</span> <span className="font-bold text-[#16171C] dark:text-gray-100">{qualityStats.pendingCount}</span> <span className="text-[#6E7078] dark:text-gray-400">chờ duyệt</span>
            </p>
          </div>
        </div>
      </div>

      {/* 3. KHU VỰC THỐNG KÊ LÝ DO TỪ CHỐI BẢN THU */}
      <div className="bg-white dark:bg-[#1C1D22] p-5 rounded-[24px] border border-[#E5E2D8] dark:border-gray-800 shadow-[0_1px_3px_rgba(16,17,20,0.04)] space-y-3 transition-colors">
        <h3 className="type-card-title text-[#16171C] dark:text-gray-100 flex items-center gap-2">
          <AlertTriangle className="w-4 h-4" style={{ color: DANGER }} />
          Thống kê lý do từ chối kiểm duyệt bản thu
        </h3>

        <div className="space-y-2 pt-1">
          {rejectionStats.length > 0 ? (
            rejectionStats.map(({ reasonCode, timesUsed }) => {
              return (
                <div key={reasonCode} className="p-3 bg-[#F7F5EF] dark:bg-[#25272E] rounded-xl border border-[#E5E2D8]/80 dark:border-gray-700/60 transition-colors">
                  <div className="flex justify-between items-center type-ui">
                    <span className="text-[#16171C] dark:text-gray-200 truncate pr-2 font-medium">{reasonLabels[reasonCode] ?? reasonCode}</span>
                    <span className="font-bold font-sans shrink-0 type-label" style={{ color: DANGER }}>
                      {timesUsed} lần
                    </span>
                  </div>
                </div>
              );
            })
          ) : (
            <p className="type-ui text-[#9A9CA3] dark:text-gray-500 py-4 text-center">Chưa ghi nhận bản thu nào bị từ chối.</p>
          )}
        </div>
      </div>
    </div>
  );
}