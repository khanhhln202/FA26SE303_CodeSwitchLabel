# CodeSwitchLabel — Frontend

SPA cho nền tảng thu thập tiếng nói Việt–Anh code-switching: Speaker thu âm theo cặp câu, Reviewer duyệt mù, Task Manager giao việc, Admin quản trị. Deploy trên Vercel, gọi API backend qua HTTPS.

Khi sửa luồng ghi âm, đối chiếu [hợp đồng API](../docs/FE-INTEGRATION.md) với [hàm tải audio](src/services/recordingApi.js). Mỗi lần nộp chỉ gửi một biến thể. Nếu `qcPassed` là `false`, hiển thị `qcIssues` và cho thu lại dù HTTP đã trả thành công.

Với [task điều phối](../docs/task-coordination-api.md), dùng `child.taskId` để nộp bài và `child.reviewTaskId` để phân công người duyệt.

## Nối màn hình với API

Tra [danh mục API](../docs/api-index.md) theo thao tác rồi tìm đường dẫn trong [services](src/services). Đọc cả hàm gọi và nơi sử dụng để biết màn hình nhận dữ liệu gốc hay dữ liệu đã chuyển đổi.

- **Phiên đăng nhập** — [authApi](src/services/authApi.js) xử lý lỗi đăng nhập tại biểu mẫu. [httpClient](src/utils/setting.js) xóa phiên và chuyển về trang đăng nhập khi nhận 401 nếu không có skipAuthRedirect. Với 403, kiểm tra vai trò và quyền trên tài nguyên.
- **Giao việc** — [taskService](src/services/taskService.js) tạo Axios client riêng. Khi sửa cách lưu token hoặc xử lý phiên hết hạn, kiểm tra cả trang quản lý và trang Speaker.
- **Thu âm** — [recordingApi](src/services/recordingApi.js) gửi FormData. Khi ghi bù, lấy taskId từ nhiệm vụ con của Speaker. Dùng Network để đối chiếu ScriptId, SentenceVariant và TaskId trước khi kiểm tra tiến độ.

## Stack

React 19 + Vite + react-router-dom 7, TanStack Query 5, axios, TailwindCSS 4 + shadcn (`base-nova`), lucide-react, sonner, wavesurfer.js (waveform), formik + yup.

## Yêu cầu

- Node 20.19+ (20.x), 22.13+ (22.x), hoặc 24+
- Backend đang chạy (dev `http://localhost:5053` hoặc URL prod)

## Chạy

```bash
cp .env.example .env.local   # sửa VITE_API_BASE_URL, không có / ở cuối, file này không commit
npm ci
npm run dev      # Vite dev, /api được proxy sang backend để tránh CORS
npm run build
npm run preview
npm run lint     # eslint .
```

| Biến | Ví dụ |
|---|---|
| `VITE_API_BASE_URL` (local) | `http://localhost:5053` |
| `VITE_API_BASE_URL` (prod) | `https://api.<domain>` (bỏ phần `/index.html`) |
| `VITE_GOOGLE_CLIENT_ID` | Client ID công khai, trùng với `GoogleAuth:ClientId` nếu dùng Google. |

- **Dev** — Client dùng chung gọi đường dẫn tương đối. Vite chỉ chuyển tiếp `/api` khi có `VITE_API_BASE_URL`. Riêng `taskService.js` dùng trực tiếp URL đã cấu hình. Khởi động lại Vite sau khi sửa `.env.local`.
- **Preview và production** — Bản build gọi trực tiếp URL đã cấu hình lúc build. Nếu đổi URL, chạy lại `npm run build`. Khi hai origin khác nhau, cho phép origin của frontend trong cấu hình CORS của API.
- **Bảo mật** — Người dùng có thể đọc giá trị `VITE_*` trong bản build. Chỉ lưu bí mật ở backend.

## Cấu trúc

```
src/
├── main.jsx        # QueryClientProvider + BrowserRouter + Toaster
├── App.jsx
├── routes/index.jsx # ProtectedRoute theo role
├── pages/           # Landing, Auth (Login/Register/Onboarding), HomeTemplate (Speaker),
│                    # ReviewerTemplate, TaskManagerTemplate, AdminTemplate, HelpCenter, NotFound
├── components/      # UI dùng chung (shadcn)
├── services/        # authApi.js, speakerApi.js, ...
├── hooks/ lib/ utils/ constants/ assets/ mocks/
```

## Tính năng Admin đang nối API

- **TextData**: nhập câu bằng file **`.txt`** (mỗi cặp hai dòng) kèm ô chọn **chủ đề** lấy từ `GET /api/config/topics`; có lọc theo chủ đề, thêm/sửa cặp câu và hiện cột nội dung có nhãn. API vẫn nhận `.json` nhưng UI chưa mở lại đường đó.
- **TopicConfig**: gọi API thật `/api/admin/domains` để tạo, đổi tên và xóa mềm chủ đề; danh sách đọc từ `GET /api/config/topics`.
- **Recordings**: lọc theo người đọc/thời gian, hiện thời điểm duyệt gần nhất; nút "Tải dataset" xuất ZIP theo đúng các cặp đã chọn — gửi `recordingIds` (mã các bản thật trong cặp) lên `POST /api/datasets/export`; backend chỉ đóng gói cặp đã duyệt đủ cs+vi.

## Hồ sơ và duyệt câu

- Speaker có thể chọn giọng (`region`) khi đăng ký hoặc sửa hồ sơ.
- Màn duyệt câu đóng góp hiển thị `semanticWarning` khi API trả về cảnh báo.

## Liên quan

- Root: [`../README.md`](../README.md) — quickstart full-stack, tài khoản demo, luồng thử 7 bước
- Hợp đồng API: [`../docs/FE-INTEGRATION.md`](../docs/FE-INTEGRATION.md) — Swagger là nguồn sự thật
- Tạo task có thể gửi `assigneeUserIds` để phân công Speaker/Reviewer ngay; quy tắc chia quota và lỗi API nằm trong mục TEAM_021 của hợp đồng API
- Backend: [`../backend/README.md`](../backend/README.md)
