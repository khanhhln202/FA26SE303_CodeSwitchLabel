# Đối chiếu UI mẫu với API

Các đường dẫn bên dưới dùng tiền tố `/api`. Các màn hình dùng mock vẫn cần bộ chuyển đổi dữ liệu ở frontend. `assign-tasks-new-sample` đã gọi service thật. Các màn hình Admin và Task Manager có thể dùng chung component nhưng quyền thao tác phụ thuộc tài khoản.

| Màn hình | API chính | Cách dùng |
| --- | --- | --- |
| Giao task mẫu | `POST /tasks`, `GET /tasks/assignable-videos`, `GET /config/topics` | Gửi `batchId` cho đợt nhập, `videoIds` cho video, `managerId` cho người phụ trách. Dùng danh sách video giao được hoặc cờ `isAssignable` trong kho. |
| Giao task mẫu mới | `GET /tasks`, `GET /waves`, `GET /users`, `GET /free-batches/domain-pools`, `PATCH /tasks/{id}` | Gửi `waveId` cho đợt ghi âm. Task độc lập có thể có `waveId=null`. Dùng `done` và `failed` từng người. Ghép task duyệt qua `recordingTaskId` hoặc `contributionTaskId`. |
| Task được giao | `GET /tasks?managerId=…`, `GET /tasks/{id}`, `PUT /tasks/{id}/assignments`, `PUT /tasks/{id}/videos` | Đổi tên qua `description`, gia hạn qua `deadline` có múi giờ. Kiểm tra `canDelete` trước khi xoá, huỷ qua `POST /tasks/{id}/cancel`. |
| Điều phối | `GET /tasks/{id}/coordination`, `GET/PUT /tasks/{id}/recording-schedule` hoặc `contribution-schedule` | Các thao tác POST dưới task gồm `advance`, `reserve`, `children`, `children/split`, `close-short`. Giữ cùng `requestId` khi gửi lại một thao tác. Đọc lại phiên bản sau khi thay đổi. |
| Nhân sự | `GET /tasks/people?role=Speaker` hoặc `Reviewer`, `GET /tasks/assignable-users?taskType=Video` | Dùng trực tiếp `doing`, `waiting`, `approvalRatePct`. Danh sách task chi tiết giới hạn theo quyền. Tổng tải có thể lớn hơn số task nhìn thấy. |
| Kho video và chi tiết | `POST /source-videos`, `GET /task-manager/source-videos`, `GET /task-manager/source-videos/{id}` | Kho chung hiển thị nguồn do Admin hoặc chính Task Manager nộp. Trang quản trị toàn hệ thống dùng `GET /admin/source-videos`. |
| Kho câu và gộp đợt | `POST /scripts/import`, `GET /scripts/import/batches`, `GET /waves`, `GET /free-batches/domain-pools` | Truyền file, tên đợt và chủ đề qua multipart. Xem phân quyền gộp bên dưới. |
| Chi tiết kho câu | `GET /scripts/import/batches/{batchId}/scripts`, `GET /admin/recording-batches/{waveId}/scripts` | Dùng `group`, `query` cho đợt nhập, đọc `inventoryStatus`, `history`, `recordings`. Tải CSV qua hậu tố `scripts.csv`. Lấy URL nghe qua `GET /recordings/{id}/audio-url`. |
| Speaker xem câu | `GET /speaker/tasks/{taskId}/scripts`, `POST /recordings`, `POST /speaker/tasks/{taskId}/scripts/{scriptId}/skip`, `POST /speaker/scripts/{scriptId}/proposals` | Chuyển tên trạng thái sang chữ thường cho UI. Hai biến thể thu âm nằm trong `variants`. |
| Reviewer duyệt đóng góp và báo lỗi | `GET /reviewer/tasks/{id}/contributions`, `GET /reviewer/proposals?reviewTaskId=…` | Duyệt đóng góp qua `POST /scripts/{scriptId}/review`. Với báo lỗi, dùng `proposalId` khi gọi `PUT /reviewer/proposals/{id}/draft` và `POST /reviewer/proposals/{id}/resolve`. |
| Reviewer duyệt video | `GET /tasks/{id}/videos`, `GET /reviewer/source-videos/next?taskId=…&sourceVideoId=…` | Hiển thị `sentenceCount`, `transcriptDoneCount`, `labelsDoneCount`. Dưới `/reviewer/source-videos/{id}`, dùng `PATCH segments/{segmentId}/progress`, `PUT review` và `POST approve-combined` kèm checklist. |

## Kho video

`GET /api/task-manager/source-videos?statusGroup=InReview&page=1&pageSize=20` trả `total` của nhóm đã chọn và `statusCounts` của toàn bộ nguồn nhìn thấy trước khi lọc nhóm và phân trang. Nếu chọn `assignableOnly=true`, cả hai số đều chỉ tính video giao được. Nhóm vắng mặt có số lượng bằng 0.

- `ReadyForTranscriptReview` gồm chờ duyệt transcript và chờ duyệt nhãn.
- `InReview` gồm đang duyệt transcript, nhãn hoặc cả hai.
- Các nhóm khác là `Queued`, `Processing`, `Approved`, `Failed`.

Giữ nguyên `status` gốc khi mở chi tiết. `assignedTaskId` có thể rỗng nếu người dùng thiếu quyền xem task. Luôn dựa vào `isAssignable` để bật nút chọn.

## Các điểm cần giữ khi nối lại frontend

Bản FE dùng để kiểm thử đã được gỡ theo yêu cầu. Khi tích hợp lại, cần lưu ý các trường hợp sau.

- Task ghi âm có `progress.submittedPairs` để đếm cặp đã gửi đủ hai bản của cùng Speaker trong nhiệm vụ. Ví dụ, khi `submitted=2`, `submittedPairs=1` và `done=0`, giao diện hiển thị một cặp chờ duyệt. Dùng số liệu từng người trong `assignees` và `reviewers`. Không chia tổng theo tỷ lệ chỉ tiêu.
- Khi tạo task ghi âm từ đợt, gửi `warehouseWaveOnly=true` cùng `waveId` để backend chọn câu. Khi tạo task video với `videoIds`, backend đã gắn video. Không tự xoá phân công của task khác dựa trên tên hoặc thứ tự ID.
- Cả `GET /api/scripts/import/batches/{id}` và `GET /api/admin/recording-batches/{id}` trả `counts`. Chi tiết đợt nhập có thêm `domain` và `mergedInto`.
- Tab nhân sự phải xử lý cả `taskType=Review` của nhiệm vụ duyệt độc lập. Tôn trọng `state` do API trả về.
- Khi xử lý báo lỗi, truyền `reviewTaskId` của nhiệm vụ được giao. Với báo lỗi ngoài luồng điều phối chưa có ID, chọn task Review hợp lệ của Reviewer. Thiếu ID sẽ nhận HTTP 422.
- Khi phát triển với Vite, dùng proxy cùng origin cho cả client của task và các API khác. Khi có sẵn bản ghi, lấy URL phát từ `recordingId` của từng biến thể.

## Phân quyền và phân trang

- Admin gộp đợt nhập qua `POST /api/scripts/import/batches/merge`. Task Manager dùng `POST /api/waves/merge` với `waveIds` thuộc quyền phụ trách và có thể bật `includeDomainPool`. Giao diện mẫu dùng chung tên `batchId` cho nhiều loại kho. Khi nối API cần giữ riêng loại nguồn và ID. Không gửi ID đợt nhập dưới dạng ID đợt ghi âm.
- Chọn duy nhất kho tự do thì dùng `POST /api/waves/from-domain-pool` với `domain`, `waveName` và `count`.
- `GET /api/recordings?waveId=…&taskId=…` lấy giao của hai điều kiện theo nhiệm vụ thu âm. Speaker chỉ thấy bản thu của mình.
- `GET /api/waves` và `GET /api/users` nhận tối đa 200 dòng mỗi trang. Đọc tiếp khi `hasNext=true`. Khi nối lại trang giao task mới, tải đủ các trang task, đợt và người phụ trách.
