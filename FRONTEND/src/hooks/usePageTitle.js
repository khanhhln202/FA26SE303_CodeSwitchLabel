import { useEffect } from 'react';
import { useLocation } from 'react-router-dom';

/**
 * Tự đổi tiêu đề tab trình duyệt theo route hiện tại (kiểu GitHub: favicon giữ nguyên,
 * chỉ chữ trên tab đổi). Gọi 1 LẦN DUY NHẤT ở component layout cấp cao nhất (nơi có <Outlet />),
 * KHÔNG cần gọi lại trong từng trang con.
 *
 * Thêm route mới -> chỉ cần thêm 1 dòng vào PAGE_TITLES bên dưới.
 */

const SITE_NAME = 'CodeSwitchLabel';

export const PAGE_TITLES = {
  // Speaker
  '/': 'Trang chủ',
  '/speaker/guide-recording': 'Cách ghi âm',
  '/speaker/guide-contribution': 'Cách đóng góp câu',
  '/speaker/task': 'Nhiệm vụ',
  '/speaker/review-text-sample': 'Câu chờ ghi âm (mẫu)',
  '/speaker/leaderboard': 'Bảng xếp hạng',
  '/review-text': 'Duyệt văn bản',
  '/record-speech': 'Ghi âm',
  '/submit-task': 'Gửi bản ghi',
  '/contribute': 'Đóng góp văn bản',
  '/profile': 'Hồ sơ cá nhân',
  '/recording-history': 'Lịch sử ghi âm',
  '/contribution-history': 'Lịch sử đóng góp',
  '/speaker/change-password': 'Đổi mật khẩu',

  // Reviewer
  '/reviewer': 'Tổng quan & Tiến độ',
  '/reviewer/task': 'Nhiệm vụ',
  '/reviewer/recording': 'Kiểm duyệt ghi âm',
  '/reviewer/contribution': 'Đề xuất câu',
  '/reviewer/contribution-sample': 'Duyệt đề xuất câu (mẫu)',
  '/reviewer/source-video': 'Duyệt hội thoại',
  '/reviewer/guide-recording': 'Cách duyệt ghi âm',
  '/reviewer/guide-contribution': 'Cách duyệt đóng góp',
  '/reviewer/history-recording': 'Lịch sử kiểm duyệt ghi âm',
  '/reviewer/history-contribution': 'Lịch sử duyệt đề xuất câu',
  '/reviewer/profile': 'Hồ sơ cá nhân',
  '/reviewer/change-password': 'Đổi mật khẩu',

  // --- TASK MANAGER ---
  '/task-manager': 'Tổng quan',
  '/task-manager/received-tasks': 'Điều phối nhiệm vụ',
  '/task-manager/received-tasks-sample': 'Điều phối nhiệm vụ (mẫu)',
  '/task-manager/data-intake': 'Kho dữ liệu và phân công',
  '/task-manager/videos': 'Video hội thoại',
  '/task-manager/sentence-warehouse': 'Kho câu',
  '/task-manager/coordination': 'Điều phối nhiệm vụ',
  '/task-manager/task-management': 'Quản lý nhiệm vụ',
  '/task-manager/coordination-sample': 'Điều phối nhiệm vụ (mẫu)',
  '/task-manager/people-sample': 'Nhân sự (mẫu)',
  '/task-manager/source-videos-sample': 'Video hội thoại (mẫu)',
  '/task-manager/recording-batches-sample': 'Kho câu (mẫu)',
  '/task-manager/assign-tasks-sample': 'Giao nhiệm vụ (mẫu)',
  '/task-manager/profile': 'Hồ sơ cá nhân',
  '/task-manager/change-password': 'Đổi mật khẩu',

  // --- ADMIN ---
  '/admin': 'Bảng điều khiển',
  '/admin/users': 'Quản lý người dùng',
  '/admin/text-data': 'Quản lý dữ liệu văn bản',
  '/admin/recordings': 'Quản lý bản thu và bộ dữ liệu',
  '/admin/source-videos': 'Quản lý video hội thoại',
  '/admin/recording-batches': 'Kho câu & đợt ghi âm',
  '/admin/assign-tasks': 'Giao nhiệm vụ',
  '/admin/assign-tasks-new-sample': 'Giao nhiệm vụ (mẫu)',
  '/admin/configuration/topic': 'Chủ đề',
  '/admin/configuration/text': 'Câu đóng góp',
  '/admin/profile': 'Hồ sơ cá nhân',
  '/admin/change-password': 'Đổi mật khẩu',
};

export default function usePageTitle() {
  const location = useLocation();

  useEffect(() => {
    const pageName = PAGE_TITLES[location.pathname];
    document.title = pageName ? `${pageName} · ${SITE_NAME}` : SITE_NAME;
  }, [location.pathname]);
}
