import { lazy, Suspense } from "react";
import { Route, Navigate } from "react-router-dom";
import HomeTemplate from "../pages/HomeTemplate/index";
import ReviewerTemplate from "../pages/ReviewerTemplate/index";
import Loading from "../components/Loading/Loading";
import TaskManagerTemplate from "../pages/TaskManagerTemplate/index";
import AdminTemplate from "../pages/AdminTemplate/index";
import ProtectedRoute from "../components/Auth/ProtectedRoute";

// eslint-disable-next-line react-refresh/only-export-components -- This component is used only in the route factory below.
const SpeakerIndexRedirect = () => <Navigate to="/speaker/review-text" replace />;

// eslint-disable-next-line react-refresh/only-export-components -- This lazy route is shared by several layouts.
const HelpCenterLazy = lazy(() => import("../pages/HelpCenter/HelpCenter"));

const routes = [
  // LANDING PAGE & LOGIN ROUTE
  {
    path: "/",
    element: lazy(() => import("../pages/LandingPage")),
  },
  {
    path: "/login",
    element: lazy(() => import("../pages/Auth/Login/index")),
  },
  {
    path: "/register",
    element: lazy(() => import("../pages/Auth/Register/index")),
  },
  {
    path: "/onboarding",
    element: lazy(() => import("../pages/Auth/Onboarding/index")),
  },
  {
    path: "/speaker",
    element: HomeTemplate,
    role: "Speaker",
    nested: [
      // Vào /speaker là tới thẳng Câu chờ ghi âm để ghi luôn
      {
        path: "",
        element: SpeakerIndexRedirect,
      },
      {
        path: "guide-recording",
        element: lazy(() => import("../pages/HomeTemplate/SpeakerGuide/RecordGuide")),
      },
      {
        path: "guide-contribution",
        element: lazy(() => import("../pages/HomeTemplate/SpeakerGuide/ContributeGuide")),
      },
      {
        path: "leaderboard",
        element: lazy(() => import("../pages/HomeTemplate/Home/index")),
      },
      {
        path: "task",
        element: lazy(() => import("../pages/HomeTemplate/SpeakerTask/index")),
      },
      {
        path: "review-text",
        element: lazy(() => import("../pages/HomeTemplate/ReviewText/index")),
      },
      // Trang mẫu (dữ liệu minh hoạ, không gọi API)
      {
        path: "review-text-sample",
        element: lazy(() => import("../pages/HomeTemplate/ReviewTextSample/index")),
      },
      {
        path: "record-speech",
        element: lazy(() => import("../pages/HomeTemplate/RecordSpeech/index")),
      },
      {
        path: "submit-task",
        element: lazy(() => import("../pages/HomeTemplate/SubmitTask/index")),
      },
      {
        path: "contribute",
        element: lazy(
          () => import("../pages/HomeTemplate/ContributeText/index"),
        ),
      },
      {
        path: "recording-history",
        element: lazy(
          () => import("../pages/HomeTemplate/History/RecordingHistory/index"),
        ),
      },
      {
        path: "contribution-history",
        element: lazy(
          () => import("../pages/HomeTemplate/History/ContributionHistory/index"),
        ),
      },
      {
        path: "profile",
        element: lazy(() => import("../pages/HomeTemplate/Profile/index")),
      },
      {
        path: "change-password",
        element: lazy(() => import("../pages/HomeTemplate/ChangePassword/index")),
      },
      {
        path: "help-center",
        element: HelpCenterLazy,
      },
    ],
  },
  {
    path: "/reviewer",
    element: ReviewerTemplate,
    role: "Reviewer",
    nested: [
      {
        path: "",
        element: lazy(
          () => import("../pages/ReviewerTemplate/ReviewDashboard/index"),
        ),
      },
      {
        path: "task",
        element: lazy(
          () => import("../pages/ReviewerTemplate/ReviewTask/index"),
        ),
      },
      // Kiểm duyệt
      {
        path: "recording",
        element: lazy(
          () => import("../pages/ReviewerTemplate/Review/ReviewRecording/index"),
        ),
      },
      {
        path: "contribution",
        element: lazy(
          () => import("../pages/ReviewerTemplate/Review/ReviewContribution/index"),
        ),
      },
      // Trang mẫu (dữ liệu minh hoạ, không gọi API)
      {
        path: "contribution-sample",
        element: lazy(
          () => import("../pages/ReviewerTemplate/Review/ReviewSample/ProposalSample"),
        ),
      },
      {
        path: "source-video",
        element: lazy(
          () => import("../pages/ReviewerTemplate/Review/ReviewSourceVideo/index"),
        ),
      },
      {
        path: "source-video-sample",
        element: lazy(
          () => import("../pages/ReviewerTemplate/Review/ReviewSourceVideoSample/VideoList"),
        ),
      },
      {
        path: "source-video-sample/:videoId",
        element: lazy(
          () => import("../pages/ReviewerTemplate/Review/ReviewSourceVideoSample/index"),
        ),
      },
      // Lịch sử kiểm duyệt
      {
        // Hướng dẫn (nội dung tĩnh)
        path: "guide-recording",
        element: lazy(() => import("../pages/ReviewerTemplate/ReviewerGuide/RecordingGuide")),
      },
      {
        path: "guide-contribution",
        element: lazy(() => import("../pages/ReviewerTemplate/ReviewerGuide/ContributionGuide")),
      },
      {
        path: "history-recording",
        element: lazy(
          () => import("../pages/ReviewerTemplate/ReviewHistory/ReviewHistoryRecording/index"),
        ),
      },
      {
        path: "history-contribution",
        element: lazy(
          () => import("../pages/ReviewerTemplate/ReviewHistory/ReviewHistoryContribution/index"),
        ),
      },
      {
        path: "profile",
        element: lazy(() => import("../pages/ReviewerTemplate/Profile/index")),
      },
      {
        // Dùng chung trang Đổi mật khẩu với Speaker
        path: "change-password",
        element: lazy(() => import("../pages/HomeTemplate/ChangePassword/index")),
      },
      {
        path: "help-center",
        element: HelpCenterLazy,
      },
    ],
  },
  // Bắt mọi URL không tồn tại - phải đặt cuối danh sách
  {
    path: "*",
    element: lazy(() => import("../pages/NotFound/index")),
  },
    // 3. TASK MANAGER ROLE
  {
    path: "/task-manager",
    element: TaskManagerTemplate,
    role: "TaskManager",
    nested: [
      {
        path: "profile",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerProfile/index")),
      },
      {
        path: "",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerHome/index")),
      },
      {
        path: "management",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerManagement/index")),
      },
      {
        path: "data-intake",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerDataIntake/index")),
      },
      {
        path: "received-tasks-sample",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerReceivedTasksSample/index")),
      },
      {
        path: "received-tasks",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerReceivedTasks/index")),
      },     
      // 3 trang mới nối API thật (làm từ 3 trang mẫu bên dưới)
      {
        path: "videos",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerVideos/index")),
      },
      {
        path: "videos/:videoId",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerVideos/VideoDetail")),
      },
      {
        path: "sentence-warehouse",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerWarehouse/index")),
      },
      {
        path: "sentence-warehouse/:waveId",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerWarehouse/WaveDetail")),
      },
      {
        path: "coordination",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerCoordination/index")),
      },
      {
        path: "task-management",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerTaskManagement/index")),
      },
      // Trang mẫu (dữ liệu minh hoạ, không gọi API): điều phối theo 4 giai đoạn
      {
        path: "coordination-sample",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerCoordinationSample/index")),
      },
      // Trang mẫu (dữ liệu minh hoạ, không gọi API): ai đang làm gì, còn bao nhiêu việc
      {
        path: "people-sample",
        element: lazy(() => import("../pages/TaskManagerTemplate/TaskManagerPeopleSample/index")),
      },
      // Trang mẫu (dữ liệu minh hoạ) dùng chung giao diện với Admin
      {
        path: "source-videos-sample",
        element: lazy(() => import("../pages/AdminTemplate/AdminSourceVideoDetailSample/VideoList")),
      },
      {
        path: "source-videos-sample/:videoId",
        element: lazy(() => import("../pages/AdminTemplate/AdminSourceVideoDetailSample/index")),
      },
      {
        path: "recording-batches-sample",
        element: lazy(() => import("../pages/AdminTemplate/AdminRecordingBatchesSample/index")),
      },
      {
        path: "recording-batches-sample/:batchId",
        element: lazy(() => import("../pages/AdminTemplate/AdminBatchDetailSample/index")),
      },
      {
        path: "assign-tasks-sample",
        element: lazy(() => import("../pages/AdminTemplate/AdminAssignTasksSample/index")),
      },
      {
        path: "change-password",
        element: lazy(() => import("../pages/HomeTemplate/ChangePassword/index")),
      },
      {
        path: "help-center",
        element: HelpCenterLazy,
      },
    ],
  },

  // 4. ADMIN ROLE (Đã thêm 2 route con mới cho Thiết lập tiêu chuẩn kiểm duyệt)
  {
    path: "/admin",
    element: AdminTemplate,
    role: "Admin",
    nested: [
      {
        path: "profile",
        element: lazy(() => import("../pages/AdminTemplate/AdminProfile/index")),
      },
      {
        path: "change-password",
        element: lazy(() => import("../pages/HomeTemplate/ChangePassword/index")),
      },
      {
        path: "",
        element: lazy(() => import("../pages/AdminTemplate/AdminDashboard/index")),
      },
      {
        path: "dashboard",
        element: lazy(() => import("../pages/AdminTemplate/AdminDashboard/index")),
      },
      {
        path: "users",
        element: lazy(() => import("../pages/AdminTemplate/AdminUserManagement/index")),
      },
      {
        path: "tasks",
        element: lazy(() => import("../pages/AdminTemplate/AdminTaskManagement/index")),
      },
      {
        path: "text-data",
        element: lazy(() => import("../pages/AdminTemplate/AdminTextData/index")),
      },
      {
        path: "recordings",
        element: lazy(() => import("../pages/AdminTemplate/AdminRecordings")),
      },
      {
        path: "source-videos",
        element: lazy(() => import("../pages/AdminTemplate/AdminSourceVideos/index")),
      },
      {
        path: "source-videos/:videoId",
        element: lazy(() => import("../pages/AdminTemplate/AdminSourceVideoDetail/index")),
      },
      {
        path: "source-videos-sample",
        element: lazy(() => import("../pages/AdminTemplate/AdminSourceVideoDetailSample/VideoList")),
      },
      {
        path: "source-videos-sample/:videoId",
        element: lazy(() => import("../pages/AdminTemplate/AdminSourceVideoDetailSample/index")),
      },
       {
        path: "recording-batches-sample",
        element: lazy(() => import("../pages/AdminTemplate/AdminRecordingBatchesSample/index")),
      },
      {
        path: "recording-batches-sample/:batchId",
        element: lazy(() => import("../pages/AdminTemplate/AdminBatchDetailSample/index")),
      },
      {
        path: "assign-tasks-sample",
        element: lazy(() => import("../pages/AdminTemplate/AdminAssignTasksSample/index")),
      },
      {
        path: "recording-batches",
        element: lazy(() => import("../pages/AdminTemplate/AdminRecordingBatches/index")),
      },    
      {
        path: "recording-batches/:batchId",
        element: lazy(() => import("../pages/AdminTemplate/AdminRecordingBatchDetail/index")),
      },
      {
        path: "recording-waves/:batchId",
        element: lazy(() => import("../pages/AdminTemplate/AdminWaveBatchDetail/index")),
      },
      {
        path: "assign-tasks",
        element: lazy(() => import("../pages/AdminTemplate/AdminAssignTasks/index")),
      },
      {
        path: "assign-tasks-new-sample",
        element: lazy(() => import("../pages/AdminTemplate/AdminAssignTasksNewSample/index")),
      },    
      // ROUTE MỚI: Quản lý Chủ đề tiêu chuẩn
      {
        path: "configuration/topic",
        element: lazy(() => import("../pages/AdminTemplate/AdminTopicConfig/index")),
      },
      // ROUTE MỚI: Quản lý Câu đóng góp tiêu chuẩn
      {
        path: "configuration/text",
        element: lazy(() => import("../pages/AdminTemplate/AdminTextConfig/index")),
      },
      {
        path: "help-center",
        element: HelpCenterLazy,
      },
    ],
  },
];

export const renderRoutes = () => {
  return routes.map((route, idx) => {
    const Component = route.element;

    if (route.nested) {
      return (
        <Route
          key={idx}
          path={route.path}
          // Route có `role` (tên vai đúng như backend trả về) -> phải đăng nhập đúng vai mới vào được
          element={route.role ? <ProtectedRoute role={route.role}><Component /></ProtectedRoute> : <Component />}
        >
          {route.nested.map((item) => {
            const NestedComponent = item.element;
            return (
              <Route
                key={item.path}
                path={item.path}
                element={
                  <Suspense fallback={<Loading />}>
                    <NestedComponent {...item.props} />
                  </Suspense>
                }
              />
            );
          })}
        </Route>
      );
    }

    return (
      <Route
        key={idx}
        path={route.path}
        element={
          <Suspense fallback={<Loading className="min-h-screen" />}>
            <Component />
          </Suspense>
        }
      />
    );
  });
};
