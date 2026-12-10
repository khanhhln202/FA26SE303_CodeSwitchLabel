import { useLocation } from "react-router-dom";

// Các trang mẫu (video hội thoại, kho câu, giao nhiệm vụ) dùng chung cho Admin và Task Manager.
// Trả về phần đầu đường dẫn của vai trò đang mở để link bên trong không nhảy sang trang của vai trò khác.
export default function useSampleBase() {
  const { pathname } = useLocation();
  return pathname.startsWith("/task-manager") ? "/task-manager" : "/admin";
}
