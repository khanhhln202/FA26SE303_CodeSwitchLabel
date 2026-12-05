import { useState, useRef, useEffect } from 'react';
import { Bell, ChevronDown, User, LogOut, KeyRound, Loader2, CircleCheck, CircleX } from 'lucide-react';
import { useNavigate, useLocation } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import {
  TEXT_BODY,
  BORDER_LIGHT,
  CHIP_DANGER_BG, CHIP_DANGER_TEXT,
  ADMIN_ACCENT,
  TASK_MANAGER_ACCENT
} from '../../constants/theme';
import { HEADER_CONFIG } from '../../constants/headerConfig';
import useLogout from '../../hooks/auth/useLogout';
import { PAGE_TITLES } from '../../hooks/usePageTitle';
import { getMeApi } from '../../services/authApi';
import { adminService } from '../../services/adminService';
import { getCurrentUser, updateCurrentUser } from '../../utils/authStorage';
import { GET_ME_API } from '../../utils/queryKey';

/**
 * Header dùng chung cho mọi role (giống Sidebar): <Header role="speaker" /> / <Header role="reviewer" />.
 * Bên trái là tiêu đề trang, bên phải là thông báo + nút tài khoản
 * (chỉ tên, không avatar vì người dùng không có ảnh đại diện). Nền trắng, ngăn với nội dung bằng đường kẻ mảnh.
 */
export default function Header({ role }) {
  const navigate = useNavigate();
  const logout = useLogout();
  const { pathname } = useLocation();
  const [menuOpen, setMenuOpen] = useState(false);
  const [notificationsOpen, setNotificationsOpen] = useState(false);
  const menuRef = useRef(null);
  const notificationsRef = useRef(null);
  const importStatuses = useRef(new Map());

  useEffect(() => {
    const handleClickOutside = (e) => {
      if (menuRef.current && !menuRef.current.contains(e.target)) setMenuOpen(false);
      if (notificationsRef.current && !notificationsRef.current.contains(e.target)) setNotificationsOpen(false);
    };
    document.addEventListener('mousedown', handleClickOutside);
    return () => document.removeEventListener('mousedown', handleClickOutside);
  }, []);

  const isAdmin = role === 'admin' || role === 'Admin';
  const isTaskManager = role === 'taskManager' || role === 'TaskManager' || role === 'task_manager';

  // Lấy accent & profilePath theo role
  const config = HEADER_CONFIG[role] || {};
  const accent = isAdmin 
    ? ADMIN_ACCENT 
    : isTaskManager 
    ? TASK_MANAGER_ACCENT 
    : config.accent;

  const profilePath = isAdmin 
    ? '/admin/profile' 
    : isTaskManager 
    ? '/task-manager/profile' 
    : config.profilePath;

  // Người đang đăng nhập: hiện ngay bản lưu lúc đăng nhập, rồi gọi GET /api/auth/me lấy bản mới nhất
  const { data: user } = useQuery({
    queryKey: [GET_ME_API],
    queryFn: async () => {
      const me = await getMeApi();
      updateCurrentUser(me);
      return me;
    },
    initialData: getCurrentUser,
    enabled: Boolean(getCurrentUser()),
  });

  const { data: importJobs = [] } = useQuery({
    queryKey: ['scriptImportJobs'],
    queryFn: adminService.getScriptImportJobs,
    enabled: isAdmin,
    refetchInterval: (query) =>
      query.state.data?.some((job) => job.status === 'Queued' || job.status === 'Processing') ? 1500 : 5000,
  });

  useEffect(() => {
    for (const job of importJobs) {
      const previous = importStatuses.current.get(job.jobId);
      if (previous && (previous === 'Queued' || previous === 'Processing') && job.status === 'Completed') {
        toast.success(`Import ${job.fileName} hoàn tất: ${job.imported.toLocaleString('vi-VN')} câu, ${job.skipped.toLocaleString('vi-VN')} câu bỏ qua.`);
      } else if (previous && (previous === 'Queued' || previous === 'Processing') && job.status === 'Failed') {
        toast.error(`Import ${job.fileName} thất bại: ${job.error || 'Lỗi xử lý.'}`);
      }
      importStatuses.current.set(job.jobId, job.status);
    }
  }, [importJobs]);

  const userName = user?.fullName || user?.email || (
    isAdmin ? 'Quản Trị Hệ Thống' : isTaskManager ? 'Quản Lý' : ''
  );

  let userRole = user?.role;
  if (userRole === 'TaskManager' || userRole === 'task_manager') {
    userRole = 'Task Manager';
  } else if (!userRole) {
    userRole = isAdmin ? 'Admin' : isTaskManager ? 'Task Manager' : '';
  }

  const handleLogout = () => {
    setMenuOpen(false);
    logout(); // xoá access token, thông tin người dùng và cache
    navigate('/login', { replace: true });
    toast.success('Đã đăng xuất');
  };

  // Mọi trang chỉ 1 tiêu đề, cùng vị trí và độ đậm (luồng ghi âm đã có sidebar + TaskStepper chỉ bước)
  const pageTitle = PAGE_TITLES[pathname];

  return (
    <header
      className="w-full h-[65px] flex justify-between items-center gap-3 px-6 lg:px-8 shrink-0 z-20 bg-white dark:bg-[#1C1D22] border-b border-[#E5E2D8] dark:border-gray-800 transition-colors"
    >
      {/* Bên trái: tiêu đề trang */}
      <div className="min-w-0 type-section">
        <span className="block truncate text-[#2B2C31] dark:text-gray-100">{pageTitle}</span>
      </div>

      {/* Bên phải: Nút Sáng Tối (chỉ hiện cho Admin & Task Manager) + Thông báo + Tài khoản */}
      <div className="flex items-center gap-1 shrink-0">
        {/* Chuông trong khung viền 36px như header cũ để header không trông mỏng */}
        {/* Nút thông báo nguyên bản */}
        <div className="relative" ref={notificationsRef}>
          <button
            onClick={() => setNotificationsOpen((open) => !open)}
            className="relative w-9 h-9 rounded-lg flex items-center justify-center transition-colors cursor-pointer hover:bg-black/[0.04] dark:hover:bg-white/[0.06]"
            style={{ color: TEXT_BODY, border: `1px solid ${BORDER_LIGHT}` }}
            aria-label="Thông báo import"
            aria-expanded={notificationsOpen}
          >
            <Bell className="w-4 h-4 text-[#6E7078] dark:text-gray-300" />
            {importJobs.some((job) => job.status === 'Queued' || job.status === 'Processing') && (
              <span className="absolute top-1.5 right-1.5 w-[7px] h-[7px] rounded-full" style={{ background: accent, boxShadow: '0 0 0 2px #FFFFFF' }} />
            )}
          </button>
          {notificationsOpen && isAdmin && (
            <div className="absolute right-0 top-full mt-2 w-[min(24rem,calc(100vw-2rem))] max-h-[min(70vh,34rem)] overflow-y-auto rounded-xl z-40 bg-white dark:bg-[#1C1D22] border border-[#E5E2D8] dark:border-gray-800 shadow-[0_12px_28px_rgba(16,17,20,0.14)]">
              <div className="px-4 py-3 border-b border-[#E5E2D8] dark:border-gray-800 type-ui font-semibold text-[#2B2C31] dark:text-gray-100">Import kho câu</div>
              {importJobs.length === 0 ? (
                <p className="px-4 py-5 type-meta text-[#6E7078] dark:text-gray-400">Chưa có tác vụ import.</p>
              ) : importJobs.map((job) => {
                const running = job.status === 'Queued' || job.status === 'Processing';
                const percent = job.total > 0 ? Math.min(100, Math.floor(job.processed * 100 / job.total)) : 0;
                return (
                  <div key={job.jobId} className="px-4 py-3 border-b last:border-b-0 border-[#F0EEE6] dark:border-gray-800">
                    <div className="flex items-start gap-2.5">
                      {running ? <Loader2 className="w-4 h-4 mt-0.5 animate-spin text-[#0052CC]" /> : job.status === 'Completed' ? <CircleCheck className="w-4 h-4 mt-0.5 text-emerald-600" /> : <CircleX className="w-4 h-4 mt-0.5 text-red-600" />}
                      <div className="min-w-0 flex-1">
                        <p className="type-meta font-semibold truncate text-[#2B2C31] dark:text-gray-100">{job.fileName}</p>
                        <p className="type-caption mt-0.5 text-[#6E7078] dark:text-gray-400">
                          {job.status === 'Queued' ? 'Đang chờ xử lý' : job.status === 'Processing' ? `Đang nhập ${job.processed.toLocaleString('vi-VN')}/${job.total.toLocaleString('vi-VN')} (${percent}%)` : job.status === 'Completed' ? `Hoàn tất: ${job.imported.toLocaleString('vi-VN')} câu, ${job.skipped.toLocaleString('vi-VN')} câu bỏ qua` : job.error || 'Import thất bại'}
                        </p>
                        {running && job.total > 0 && <div className="mt-2 h-1.5 rounded-full bg-[#E5E2D8] dark:bg-gray-700 overflow-hidden"><div className="h-full bg-[#0052CC] transition-all" style={{ width: `${percent}%` }} /></div>}
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>

        <span className="w-px h-5 mx-2 bg-[#E5E2D8] dark:bg-gray-800" />

        <div className="relative" ref={menuRef}>
          {/* Tên + vai trò (không avatar vì API không có ảnh đại diện); vai trò tô theo màu accent của role */}
          <button
            onClick={() => setMenuOpen((v) => !v)}
            className="h-[42px] flex items-center gap-2.5 pl-3.5 pr-2.5 rounded-[10px] cursor-pointer transition-colors bg-white dark:bg-[#1C1D22] hover:bg-black/[0.02] dark:hover:bg-white/[0.04]"
            style={{ border: `1px solid ${BORDER_LIGHT}`, boxShadow: '0 1px 2px rgba(16,17,20,0.06)' }}
            aria-haspopup="menu"
            aria-expanded={menuOpen}
          >
            <span className="flex flex-col text-left leading-tight">
              <span className="text-ui font-label text-[#2B2C31] dark:text-gray-100">{userName}</span>
              <span className="text-meta font-regular" style={{ color: accent }}>{userRole}</span>
            </span>
            <ChevronDown
              className={`w-4 h-4 transition-transform text-[#6E7078] dark:text-gray-400 ${menuOpen ? 'rotate-180' : ''}`}
            />
          </button>

          {menuOpen && (
            <div
              role="menu"
              className="absolute right-0 top-full mt-2 w-56 rounded-xl overflow-hidden z-30 p-1.5 bg-white dark:bg-[#1C1D22] border border-[#E5E2D8] dark:border-gray-800 shadow-[0_12px_28px_rgba(16,17,20,0.14)]"
            >
              <div className="px-2.5 pt-2 pb-2.5 mb-1 border-b border-[#E5E2D8] dark:border-gray-800">
                <p className="text-ui font-emphasis text-[#2B2C31] dark:text-gray-100">{userName}</p>
                <p className="type-meta mt-0.5" style={{ color: accent }}>{userRole}</p>
              </div>
              {/* Role nào không khai báo trang hồ sơ (vd. Reviewer) thì không hiện mục này */}
              {profilePath && (
                <button
                  role="menuitem"
                  onClick={() => { setMenuOpen(false); navigate(profilePath); }}
                  className="w-full flex items-center gap-2.5 px-2.5 py-2 rounded-lg text-ui font-label hover:bg-black/[0.04] dark:hover:bg-white/[0.06] transition-colors text-left text-[#2B2C31] dark:text-gray-200 cursor-pointer"
                >
                  <User className="w-4 h-4 text-[#6E7078] dark:text-gray-400" /> Hồ sơ cá nhân
                </button>
              )}
              {config.changePasswordPath && (
                <button
                  role="menuitem"
                  onClick={() => { setMenuOpen(false); navigate(config.changePasswordPath); }}
                  className="w-full flex items-center gap-2.5 px-2.5 py-2 rounded-lg text-ui font-label hover:bg-black/[0.04] dark:hover:bg-white/[0.06] transition-colors text-left text-[#2B2C31] dark:text-gray-200 cursor-pointer"
                >
                  <KeyRound className="w-4 h-4 text-[#6E7078] dark:text-gray-400" /> Đổi mật khẩu
                </button>
              )}
              <div className="h-px mx-1 my-1 bg-[#E5E2D8] dark:bg-gray-800" />
              <button
                role="menuitem"
                onClick={handleLogout}
                className="w-full flex items-center gap-2.5 px-2.5 py-2 rounded-lg text-ui font-label transition-colors text-left cursor-pointer"
                style={{ color: CHIP_DANGER_TEXT }}
                onMouseEnter={(e) => { e.currentTarget.style.background = CHIP_DANGER_BG; }}
                onMouseLeave={(e) => { e.currentTarget.style.background = 'transparent'; }}
              >
                <LogOut className="w-4 h-4" /> Đăng xuất
              </button>
            </div>
          )}
        </div>
      </div>
    </header>
  );
}
