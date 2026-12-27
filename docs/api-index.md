# Tra cứu API theo nghiệp vụ

<!-- Tạo bằng scripts/api-index.mjs. Sửa XML, thuộc tính controller hoặc ApiTags rồi tạo lại. -->

Xem [hướng dẫn tích hợp](FE-INTEGRATION.md) và [quy trình điều phối](task-coordination-api.md).
Tên vai trò trong bảng luôn yêu cầu JWT. Cột quyền chỉ mô tả xác thực và vai trò ở cấp endpoint. Dịch vụ có thể kiểm tra thêm người được giao, trạng thái và thời hạn.
Thay phần trong ngoặc nhọn bằng ID thực. Cột đầu vào liệt kê tham số truy vấn và định dạng thân yêu cầu. Mở Swagger để xem trường dữ liệu, ví dụ và mã trả về.

- [Health](#health) (2)
- [Authentication](#authentication) (5)
- [Account](#account) (14)
- [Waves](#waves) (14)
- [Recording Batches & Pools](#recording-batches--pools) (16)
- [Scripts](#scripts) (18)
- [Task Manager Warehouse](#task-manager-warehouse) (3)
- [Tasks](#tasks) (23)
- [Task Coordination](#task-coordination) (8)
- [Speaker](#speaker) (14)
- [Speaker Rounds](#speaker-rounds) (5)
- [Recordings](#recordings) (7)
- [Recording Review](#recording-review) (8)
- [Reviewer Reports](#reviewer-reports) (7)
- [Text Review](#text-review) (8)
- [Source Corpus](#source-corpus) (20)
- [AI Review](#ai-review) (5)
- [Datasets & Exports](#datasets--exports) (8)
- [Dashboard & Statistics](#dashboard--statistics) (5)
- [Users](#users) (11)
- [Rejection Reasons](#rejection-reasons) (2)
- [System Configuration](#system-configuration) (7)
- [LLM Usage](#llm-usage) (7)

## Health

/health kiểm tra PostgreSQL. /ready kiểm tra thêm quyền truy cập kho âm thanh

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /health` | Công khai | — | Kiểm tra kết nối cơ sở dữ liệu của API
`GET /ready` | Công khai | — | Kiểm tra PostgreSQL và quyền truy cập kho âm thanh

## Authentication

Đăng nhập, xem tài khoản đang đăng nhập

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`POST /api/auth/consent` | JWT | multipart/form-data | Lưu bản giấy cam kết đã ký hoàn chỉnh dạng PDF.
`POST /api/auth/google` | Công khai | JSON | Xác minh Google ID token và đổi token đăng nhập ứng dụng.
`POST /api/auth/login` | Công khai | JSON | Đăng nhập và lấy access token.
`GET /api/auth/me` | JWT | — | Thông tin tài khoản đang đăng nhập.
`POST /api/auth/register-speaker` | Công khai | JSON | Tình nguyện viên tự đăng ký làm Speaker — hoạt động ngay, không qua duyệt.

## Account

Tài khoản của chính mình: đổi mật khẩu, hồ sơ người đọc

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/admin/consent-documents` | Admin | — | Mọi phiên bản đã phát hành, mới nhất trước.
`POST /api/admin/consent-documents` | Admin | JSON | Phát hành một phiên bản cam kết mới.
`GET /api/admin/users/{userId}/consent.pdf` | Admin | — | Admin xuất PDF bằng chứng đồng ý mới nhất của tài khoản.
`GET /api/admin/users/{userId}/consent/document` | Admin | — | Admin tải nguyên bản PDF cam kết do Speaker nộp.
`GET /api/consent` | Công khai | — | Bản cam kết đang hiệu lực.
`GET /api/consent/{version}` | Công khai | — | Nội dung một phiên bản cụ thể, kể cả bản đã cũ.
`PATCH /api/me` | JWT | JSON | Sửa họ tên, số điện thoại của chính mình. Trường nào không gửi thì giữ nguyên; gửi chuỗi rỗng để xoá số điện thoại.
`GET /api/me/consent` | JWT | — | Lấy thông tin đồng ý cam kết hiện tại của chính mình.
`POST /api/me/consent` | JWT | JSON | Ghi nhận đồng ý cam kết sử dụng dữ liệu sinh trắc âm thanh của chính mình.
`GET /api/me/consent/document` | JWT | — | Tải nguyên bản PDF cam kết đã ký của chính mình.
`GET /api/me/domains` | Reviewer | — | Chủ đề mình đủ trình độ duyệt — để Reviewer biết mình duyệt được câu thuộc chủ đề nào.
`PUT /api/me/password` | JWT | JSON | Đổi mật khẩu của chính mình — trả về token mới.
`GET /api/me/speaker-profile` | Speaker | — | Hồ sơ người đọc của chính mình: năm sinh, tỉnh, vùng miền, trình độ tiếng Anh, nghề nghiệp, giới tính, chuyên ngành.
`PUT /api/me/speaker-profile` | Speaker | JSON | Cập nhật hồ sơ người đọc.

## Waves

Đợt thu thập: gom các nhiệm vụ cùng kế hoạch. Nhiệm vụ độc lập có thể để trống waveId

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/waves` | TaskManager hoặc Admin | Status, Page, PageSize, Sort, Dir | Danh sách đợt, lọc theo trạng thái, có phân trang.
`POST /api/waves` | TaskManager hoặc Admin; đồng thời phải thuộc Admin hoặc TaskManager | JSON | Tạo đợt mới cho Task Manager hiện tại hoặc giao một đợt cho Manager (Admin).
`GET /api/waves/{id}` | TaskManager hoặc Admin | — | Chi tiết một đợt.
`PATCH /api/waves/{id}` | TaskManager hoặc Admin | JSON | Sửa tên hoặc chủ đề. targetQty cũ được nhận nhưng bỏ qua.
`DELETE /api/waves/{id}` | TaskManager hoặc Admin | — | Xoá đợt. Task đang gắn tự động thành task độc lập (wave_id = null).
`POST /api/waves/{id}/assign` | TaskManager hoặc Admin; đồng thời phải thuộc Admin | JSON | Giao hoặc lấy lại đợt cho Task Manager. Chỉ Admin.
`GET /api/waves/{id}/dashboard` | TaskManager hoặc Admin | — | Dashboard chiến dịch: quy mô câu, thời lượng audio và nhân khẩu Speaker.
`POST /api/waves/{id}/recording-task` | TaskManager hoặc Admin | autoFill, JSON | Lấy task thu âm duy nhất của đợt; nếu chưa có thì tạo mới theo chỉ tiêu riêng trong request.
`GET /api/waves/{id}/scripts` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir | Liệt kê cặp câu và lịch sử xử lý trong một đợt.
`DELETE /api/waves/{id}/tasks/{taskId}` | TaskManager hoặc Admin | — | Xoá vĩnh viễn một task khỏi đợt.
`GET /api/waves/available-scripts` | TaskManager hoặc Admin | domain (bắt buộc) | Đếm script đã duyệt, chưa thuộc wave, chưa được giữ trong task chưa huỷ và chưa có recording chờ duyệt/đạt.
`POST /api/waves/from-domain-pool` | TaskManager hoặc Admin | JSON | Tạo đợt từ kho câu tự do của một chủ đề.
`POST /api/waves/import` | TaskManager hoặc Admin; đồng thời phải thuộc Admin hoặc TaskManager | multipart/form-data | Tạo đợt mới và xếp file câu vào đợt để import nền.
`POST /api/waves/merge` | TaskManager hoặc Admin | JSON | Gộp từ hai nguồn cùng chủ đề trở lên thành một đợt mới.

## Recording Batches & Pools

Kho câu ghi âm: xem đợt, lịch sử từng câu, gộp đợt và lấy câu từ kho tự do

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`POST /api/admin/free-batches` | TaskManager hoặc Admin; đồng thời phải thuộc Admin | JSON | Tạo Free Batch từ các câu đã duyệt, chưa ghi âm và chưa thuộc task ghi âm đang chạy.
`POST /api/admin/free-batches/merge` | TaskManager hoặc Admin; đồng thời phải thuộc Admin | JSON | Gộp các Free Batch và Wave đã hoàn thành; chỉ câu cùng chủ đề còn sẵn sàng được chuyển.
`GET /api/admin/recording-batches` | TaskManager hoặc Admin | Status, Page, PageSize, Sort, Dir | Danh sách Wave cho trang Kho câu theo đợt.
`GET /api/admin/recording-batches/{id}` | TaskManager hoặc Admin | — | Chi tiết Wave trong kho câu theo đợt.
`POST /api/admin/recording-batches/{id}/fill` | TaskManager hoặc Admin; đồng thời phải thuộc Admin | count | Bổ sung câu sẵn sàng cùng chủ đề vào đợt.
`POST /api/admin/recording-batches/{id}/fill-from-free-batches` | TaskManager hoặc Admin; đồng thời phải thuộc Admin | JSON | Chuyển câu từ các Free Batch đã chọn vào đợt.
`GET /api/admin/recording-batches/{id}/scripts` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir | Danh sách script thuộc Wave, có trạng thái và lịch sử.
`POST /api/admin/recording-batches/merge` | TaskManager hoặc Admin; đồng thời phải thuộc Admin | JSON | Tạo Wave mới từ các nguồn đã chọn, chuyển câu sẵn sàng và task của các Wave nguồn.
`GET /api/free-batches` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir, status | Danh sách Free Batch và số câu hiện còn sẵn sàng giao.
`GET /api/free-batches/{id}` | TaskManager hoặc Admin | — | Chi tiết câu trong Free Batch, giữ mã và nguồn gốc của từng script.
`GET /api/free-batches/{id}/scripts` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir | Câu trong Free Batch, có phân trang.
`GET /api/free-batches/contribution-pool` | TaskManager hoặc Admin | Domain (bắt buộc), Page, PageSize, Sort, Dir | Câu Speaker đóng góp ngoài task, đã được duyệt và còn sẵn sàng theo chủ đề.
`GET /api/free-batches/domain-pools` | TaskManager hoặc Admin | — | Liệt kê kho câu tự do theo từng chủ đề.
`GET /api/free-batches/domain-pools/{domain}/scripts` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir | Danh sách câu trong kho tự do của một Domain.
`GET /api/free-batches/task-pools` | TaskManager hoặc Admin | — | Danh sách kho câu theo từng Task đóng góp.
`GET /api/free-batches/task-pools/{taskId}/scripts` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir | Danh sách câu thuộc kho của một Task đóng góp.

## Scripts

Kho cặp câu: nhập file, theo dõi job nhập và quản lý câu

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/scripts` | JWT | Status, Domain, Keyword, ImportBatchId, WaveId, Page, PageSize, Sort, Dir | Tìm kiếm, lọc theo trạng thái và chủ đề, có phân trang.
`POST /api/scripts` | Admin hoặc TaskManager | JSON | Admin thêm tay một cặp câu — vào thẳng trạng thái đã duyệt kèm lượt duyệt tự động.
`GET /api/scripts/{id}` | JWT | — | Chi tiết một cặp câu, kèm bản đã bỏ nhãn, alignment và lịch sử duyệt nội dung.
`PUT /api/scripts/{id}` | Admin hoặc TaskManager | JSON | Admin sửa nội dung một cặp câu đang chờ duyệt hoặc đã sẵn sàng — sửa bao nhiêu lần cũng được.
`DELETE /api/scripts/{id}` | Admin | — | Xoá cứng một câu đang chờ duyệt hoặc đã sẵn sàng.
`POST /api/scripts/{id}/deactivate` | Admin hoặc TaskManager | — | Ngừng dùng một câu (xoá mềm).
`POST /api/scripts/{id}/reactivate` | Admin hoặc TaskManager | — | Khôi phục câu đã bị loại/ngừng dùng về chờ duyệt nội dung.
`POST /api/scripts/auto-label` | Admin | JSON | Gợi ý nhãn vi/en và liên kết từ tương ứng cho một cặp câu cs/vi.
`POST /api/scripts/contribute` | Speaker | JSON | Đóng góp một cặp câu mới — dành cho Speaker.
`POST /api/scripts/import` | Admin hoặc TaskManager | multipart/form-data | Nhập hàng loạt câu từ file .json hoặc .txt.
`GET /api/scripts/import/batches` | Admin hoặc TaskManager | Page, PageSize, Sort, Dir | Danh sách batch đã nhập, mới nhất trước.
`GET /api/scripts/import/batches/{batchId}` | Admin hoặc TaskManager | — | Chi tiết một batch: file, số câu nhập được, danh sách mã câu.
`GET /api/scripts/import/batches/{batchId}/scripts` | Admin hoặc TaskManager | Page, PageSize, Sort, Dir | Danh sách câu trong một batch, kèm trạng thái kho và lịch sử xử lý.
`POST /api/scripts/import/batches/{batchId}/validate` | Admin | — | Chấp nhận hàng loạt câu đang chờ duyệt của một batch nhập.
`POST /api/scripts/import/batches/merge` | Admin | JSON | Gộp câu sẵn sàng của nhiều đợt nhập cùng chủ đề thành một đợt mới.
`GET /api/scripts/import/jobs` | Admin hoặc TaskManager | — | Liệt kê các tác vụ nhập dữ liệu gần đây của tôi.
`POST /api/scripts/import/jobs` | Admin hoặc TaskManager | multipart/form-data | Đưa tệp câu vào hàng đợi nhập dữ liệu.
`GET /api/scripts/import/jobs/{jobId}` | Admin hoặc TaskManager | — | Xem tiến độ và kết quả của một tác vụ nhập dữ liệu.

## Task Manager Warehouse

Task Manager xem video nguồn và câu sẵn sàng giao của đợt

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/task-manager/source-videos` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir, assignableOnly | Liệt kê video nguồn trong kho của Task Manager.
`GET /api/task-manager/source-videos/{id}` | TaskManager hoặc Admin | — | Xem chi tiết video nguồn và các đoạn transcript.
`GET /api/task-manager/waves/{id}/scripts` | TaskManager hoặc Admin | Page, PageSize, Sort, Dir | Liệt kê câu sẵn sàng giao ghi âm trong kho của một đợt.

## Tasks

Tạo, chia và theo dõi nhiệm vụ ghi âm, đóng góp, duyệt và video

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/task-manager/overview` | TaskManager hoặc Admin | — | Tổng quan trang chủ Task Manager: đợt phụ trách, tải từng người, task còn chạy.
`GET /api/task-manager/text-queue/stats` | TaskManager hoặc Admin | — | Số câu đang tồn trong hàng đợi — cho Task Manager quyết định chia lô.
`GET /api/tasks` | TaskManager hoặc Admin | TaskType, Status, AssigneeId, Domain, Overdue, IncludeOverdue, ManagerId, Page, PageSize, Sort, Dir | Danh sách task, có lọc và phân trang.
`POST /api/tasks` | TaskManager hoặc Admin | includeItems, JSON | Tạo task mới — ở trạng thái InProgress. `waveId` để trống tạo task độc lập.
`GET /api/tasks/{id}` | TaskManager hoặc Admin | — | Chi tiết task: tiến độ, toàn bộ lịch sử giao việc, và từng mục.
`PATCH /api/tasks/{id}` | TaskManager hoặc Admin | includeItems, JSON | Sửa mô tả, chỉ tiêu, hạn, hoặc đổi trạng thái bằng tay. Trường nào để trống thì giữ nguyên.
`DELETE /api/tasks/{id}` | TaskManager hoặc Admin | — | Xoá nhiệm vụ. Chỉ xoá được task đã gỡ khỏi đợt và chưa có dữ liệu nộp/duyệt thật.
`POST /api/tasks/{id}/assign` | TaskManager hoặc Admin | includeItems, JSON | Giao task cho một hoặc nhiều người.
`DELETE /api/tasks/{id}/assign/{userId}` | TaskManager hoặc Admin | includeItems | gỡ một người khỏi task.
`PUT /api/tasks/{id}/assignments` | TaskManager hoặc Admin | includeItems, JSON | Thay toàn bộ người nhận đang hoạt động và đặt quota từng người.
`POST /api/tasks/{id}/cancel` | TaskManager hoặc Admin | includeItems | Huỷ task.
`POST /api/tasks/{id}/items` | TaskManager hoặc Admin | includeItems, JSON | Thêm mục vào task — chọn tay, hoặc để hệ thống tự lấp.
`DELETE /api/tasks/{id}/items/{itemId}` | TaskManager hoặc Admin | includeItems | Gỡ một mục chưa làm khỏi task.
`POST /api/tasks/{id}/text-items` | TaskManager hoặc Admin | JSON | Chia lô câu chờ duyệt cho một người nhận task (mặc định 100 câu).
`GET /api/tasks/{id}/videos` | TaskManager hoặc Admin hoặc Reviewer | — | Xem các video đã gắn với task video.
`PUT /api/tasks/{id}/videos` | TaskManager hoặc Admin | JSON | Gán mỗi video cho một Reviewer chịu trách nhiệm cả transcript và nhãn.
`PATCH /api/tasks/{id}/wave` | TaskManager hoặc Admin | includeItems, JSON | Gắn task vào đợt (attach), chuyển giữa các đợt (move), hoặc gỡ ra (detach khi waveId null).
`GET /api/tasks/assignable-users` | TaskManager hoặc Admin | taskType (bắt buộc) | Danh sách người có thể giao việc theo loại task.
`GET /api/tasks/assignable-videos` | TaskManager hoặc Admin | warehouseOnly | Danh sách video đã phiên âm và đang chờ duyệt transcript để đưa vào task video.
`GET /api/tasks/by-assignee` | TaskManager hoặc Admin | — | Tổng hợp theo từng người đang nhận việc.
`POST /api/tasks/contribution-review` | TaskManager hoặc Admin | includeItems, JSON | Tạo task Contribution và Review ghép cặp.
`POST /api/tasks/recording-review` | TaskManager hoặc Admin | includeItems, JSON | Tạo task Recording và Review cùng lúc trong một chiến dịch.
`GET /api/tasks/recording-review/minimum-reviewers` | TaskManager hoặc Admin | — | Lấy số Reviewer tối thiểu cho task duyệt bản ghi.

## Task Coordination

Đọc lịch và tiến độ trước khi chuyển giai đoạn, cấp câu dự phòng hoặc giao việc bổ sung

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`POST /api/tasks/{id}/advance` | TaskManager hoặc Admin | JSON | Chuyển giai đoạn theo phiên bản đang xem.
`POST /api/tasks/{id}/children` | TaskManager hoặc Admin | JSON | Giao ghi bù, ghi dự phòng hoặc đóng góp bổ sung.
`GET /api/tasks/{id}/contribution-schedule` | TaskManager hoặc Admin | — | Đọc hạn đóng góp và hạn kiểm duyệt.
`PUT /api/tasks/{id}/contribution-schedule` | TaskManager hoặc Admin | JSON | Đặt lịch hoặc gia hạn nhiệm vụ đóng góp.
`GET /api/tasks/{id}/coordination` | TaskManager hoặc Admin | userId, status, stage, page, pageSize | Đọc tiến độ gốc, việc con và phần việc còn thiếu.
`GET /api/tasks/{id}/recording-schedule` | TaskManager hoặc Admin | — | Xem giai đoạn thu âm của nhiệm vụ.
`PUT /api/tasks/{id}/recording-schedule` | TaskManager hoặc Admin | JSON | Cập nhật lịch thu âm của nhiệm vụ.
`POST /api/tasks/{id}/reserve` | TaskManager hoặc Admin | JSON | Bổ sung câu dự phòng và thay các câu lỗi chưa được cấp bù.

## Speaker

Xem gói câu, báo lỗi hoặc bỏ qua câu, đóng góp và xem tiến độ

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/speaker/contributions/history` | Speaker | Category, Search, Page, PageSize, Sort, Dir | Lịch sử đóng góp câu của chính mình.
`GET /api/speaker/progress` | Speaker | — | Tiến độ thu âm và đóng góp chưa quá hạn của chính mình.
`GET /api/speaker/proposals/history` | Speaker | Kind, Status, Page, PageSize, Sort, Dir | Lịch sử đề xuất của chính mình: câu báo lỗi (Report) và câu chỉnh sửa (Edit).
`GET /api/speaker/recordings/history` | Speaker | Status, TaskId, Search, Page, PageSize, Sort, Dir | Lịch sử ghi âm của chính mình, kèm kết quả duyệt đã chốt.
`GET /api/speaker/recordings/rejected` | Speaker | limit | Cặp câu bị từ chối của chính mình, kèm lý do và link nghe lại để thu lại.
`POST /api/speaker/scripts/{scriptId}/proposals` | Speaker | JSON | Gửi đề xuất cho một câu đã duyệt: báo lỗi (Report) hoặc kèm bản sửa (Edit).
`POST /api/speaker/scripts/{scriptId}/skip` | Speaker | taskId | Bỏ qua câu đang hiển thị và lấy câu kế tiếp — wrapper tương thích.
`POST /api/speaker/scripts/contribute` | Speaker | JSON | Đóng góp một cặp câu mới.
`GET /api/speaker/scripts/next` | Speaker | taskId, exclude | Lấy cặp câu tiếp theo để thu âm — wrapper tương thích của gói câu cố định.
`POST /api/speaker/scripts/submit` | Speaker | JSON | Đóng góp cặp câu mới hoặc báo lỗi cặp câu đã có — endpoint thống nhất.
`GET /api/speaker/stats` | Speaker | — | Tổng hợp số bản đã nộp / đạt / bị từ chối / đang chờ của chính mình.
`GET /api/speaker/tasks/{taskId}/scripts` | Speaker | — | Gói câu cố định đã ghim cho Speaker trong một task thu âm.
`PUT /api/speaker/tasks/{taskId}/scripts/{scriptId}/pronunciation-flag` | Speaker | JSON | Đặt hoặc gỡ cờ kiểm tra phát âm của riêng Speaker trong gói.
`POST /api/speaker/tasks/{taskId}/scripts/{scriptId}/skip` | Speaker | — | Bỏ qua một câu trong gói cố định.

## Speaker Rounds

Tìm đợt đang mở, đăng ký hoặc hủy đăng ký và xem bảng xếp hạng

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/speaker/rounds/{waveId}/leaderboard` | Speaker | top | Xếp hạng Speaker trong đợt theo số bản ghi đã nộp.
`POST /api/speaker/rounds/{waveId}/register` | Speaker | — | Đăng ký tham gia một đợt.
`DELETE /api/speaker/rounds/{waveId}/registration` | Speaker | — | Huỷ đăng ký một đợt.
`GET /api/speaker/rounds/current` | Speaker | — | Đợt đang tham gia của chính mình. 204 = chưa tham gia đợt nào.
`GET /api/speaker/rounds/upcoming` | Speaker | — | Các đợt đang mở đăng ký.

## Recordings

Nộp bản ghi CS và VI, tra cứu và lấy link nghe

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/admin/recordings` | Admin | Page, PageSize, Speaker, Topic, PairStatus, Keywords, ReviewedFrom, ReviewedTo, HideQcFailed | Lọc và phân trang theo cặp.
`GET /api/admin/recordings/summary` | Admin | — | Thời lượng và số cặp theo trạng thái.
`GET /api/admin/recordings/filters` | Admin | — | Người nói và chủ đề.
`GET /api/recordings` | JWT | Status, ScriptId, SpeakerId, From, To, Domain, Page, PageSize, Sort, Dir | Danh sách bản ghi, có lọc và phân trang.
`POST /api/recordings` | Speaker | multipart/form-data | Nộp một bản ghi âm cho một biến thể của cặp câu.
`GET /api/recordings/{id}` | JWT | — | Thông tin một bản ghi.
`GET /api/recordings/{id}/audio-url` | JWT | — | Lấy link nghe tạm thời.
`POST /api/recordings/{id}/discard-pair` | Reviewer hoặc TaskManager hoặc Admin | JSON | TEAM_010 (yêu cầu 2.4) — nút XÓA HOÀN TOÀN cả văn bản lẫn audio.
`POST /api/recordings/{id}/reject-audio` | Reviewer hoặc TaskManager hoặc Admin | JSON | TEAM_010 (yêu cầu 2.4) — nút CHỈ XÓA AUDIO.

## Recording Review

Hàng đợi, checklist, kết quả và lịch sử duyệt bản ghi

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/recordings/{id}/reviews` | JWT | — | Lịch sử duyệt của một bản ghi.
`POST /api/recordings/{id}/reviews` | Reviewer | JSON | Duyệt đạt hoặc từ chối một bản ghi.
`GET /api/reviewer/recordings/{id}` | Reviewer | — | Mở một bản ghi cụ thể để duyệt.
`GET /api/reviewer/recordings/next` | Reviewer | taskId, speakerId, random | Lấy bản ghi tiếp theo cần duyệt.
`GET /api/reviewer/review-checklist` | Reviewer | — | Checklist duyệt hiện hành và các ngưỡng audio đang cấu hình.
`GET /api/reviewer/tasks` | Reviewer | — | Liệt kê các task đang được giao cho reviewer hiện tại, gồm Review, Contribution và Video.
`GET /api/reviewer/tasks/{taskId}` | Reviewer | — | Lấy thông tin tổng quát và toàn bộ mục của task duyệt được giao cho mình.
`GET /api/reviewer/tasks/{taskId}/recordings` | Reviewer | OnlyReviewable, GroupBy, Page, PageSize, Sort, Dir | Danh sách bản ghi trong một task duyệt được giao cho mình.

## Reviewer Reports

Theo dõi tiến độ, phân tích lý do từ chối và tra lịch sử duyệt âm thanh, văn bản

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/reviewer/history/contributions` | Reviewer | Kind, Status, Category, Search, Page, PageSize, Sort, Dir | Lịch sử duyệt câu của chính mình.
`GET /api/reviewer/history/recordings` | Admin hoặc Reviewer | TaskId, Status, Search, Page, PageSize, Sort, Dir | Lịch sử duyệt bản ghi của chính mình.
`GET /api/reviewer/progress` | Reviewer | — | Tiến độ duyệt của chính mình.
`GET /api/reviewer/stats/reject-reasons` | Reviewer | — | Lý do từ chối tôi dùng nhiều nhất, kèm tỉ lệ.
`GET /api/reviewer/stats/top-rejected-sentences` | Reviewer | limit | Các câu tôi từ chối nhiều nhất.
`GET /api/reviewer/stats/top-rejected-speakers` | Reviewer | limit | Các người đọc có bản ghi tôi từ chối nhiều nhất.
`GET /api/reviewer/stats/totals` | Reviewer | — | Đếm lượt duyệt đạt và lượt từ chối của Reviewer hiện tại.

## Text Review

Hàng đợi, đề xuất sửa câu và quyết định duyệt câu đóng góp

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/reviewer/contributions` | Reviewer | Domain, OnlyReviewable, TaskId, Page, PageSize, Sort, Dir | Danh sách câu đóng góp đang chờ duyệt — cho màn hình duyệt của Reviewer.
`GET /api/reviewer/pending-items` | Reviewer | type, domain, taskId, page, pageSize | Hàng đợi chờ thống nhất: câu đóng góp (contribution) và báo lỗi (report).
`GET /api/reviewer/proposals` | Reviewer | Kind, Domain, Keyword, TaskId, FreePoolOnly, Page, PageSize, Sort, Dir | Hàng chờ đề xuất — mặc định cũ nhất trước, vì đây là hàng chờ.
`PUT /api/reviewer/proposals/{id}/draft` | Reviewer | JSON | Lưu bản nháp Reviewer đã kiểm luật lên máy chủ.
`POST /api/reviewer/proposals/{id}/resolve` | Reviewer | JSON | Chốt một đề xuất: duyệt (ghi nội dung mới vào câu), từ chối (giữ nguyên câu), hoặc xoá câu.
`GET /api/reviewer/scripts/next` | Reviewer | taskId | Lấy câu văn bản chờ duyệt kế tiếp theo thứ tự FIFO.
`GET /api/reviewer/tasks/{id}/contributions` | Reviewer | Domain, OnlyReviewable, TaskId, Page, PageSize, Sort, Dir | Danh sách câu đóng góp gắn với task Review được giao cho Reviewer.
`POST /api/scripts/{id}/review` | Admin hoặc Reviewer | JSON | Duyệt nội dung một cặp câu: chấp nhận, sửa, hoặc từ chối.

## Source Corpus

Gửi link YouTube, sửa transcript, xác nhận nhãn và xuất hội thoại

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/admin/source-corpus/export` | Admin | — | ZIP gồm transcript ở JSON/SRT/TSV/TXT/VTT và âm thanh WAV của video đã duyệt.
`GET /api/admin/source-video-quality` | Admin | — | Tổng hợp kết quả checklist chất lượng của video đã được đánh giá.
`POST /api/admin/source-video-quality/evaluate` | Admin | JSON | So sánh nhãn LLM và luật với tập chuẩn do hai Reviewer gán độc lập.
`GET /api/admin/source-videos` | Admin | Page, PageSize, Sort, Dir, status | Danh sách video nguồn, có lọc theo trạng thái và phân trang.
`GET /api/admin/source-videos/{id}/export` | Admin | — | ZIP chứa transcript, audio và các clip của một video đã duyệt.
`POST /api/admin/source-videos/{id}/retry` | Admin | — | Đưa job Failed về hàng đợi và đặt lại số lần thử.
`PUT /api/admin/source-videos/{id}/reviewer` | Admin | JSON | Gán một Reviewer chịu trách nhiệm cả transcript và nhãn cho video trong task Video.
`POST /api/reviewer/source-videos/{id}/approve` | Reviewer | — | Cắt clip WAV từng câu và đánh dấu hoàn tất sau khi cả hai bước được duyệt.
`POST /api/reviewer/source-videos/{id}/approve-combined` | Reviewer | JSON | Hoàn tất transcript, nhãn và checklist trong một lượt duyệt.
`POST /api/reviewer/source-videos/{id}/approve-transcript` | Reviewer | — | Hoàn tất transcript, tự gợi ý nhãn và chuyển video sang chờ duyệt nhãn.
`PUT /api/reviewer/source-videos/{id}/labels` | Reviewer | JSON | Cập nhật nhãn và nội dung các segment trong bước duyệt nhãn; có thể thêm câu mới.
`PUT /api/reviewer/source-videos/{id}/review` | Reviewer | JSON | Lưu đồng thời transcript và nhãn trong lượt duyệt kết hợp.
`PUT /api/reviewer/source-videos/{id}/segments` | Reviewer | JSON | Ghi đè toàn bộ danh sách câu của video đang giữ.
`PATCH /api/reviewer/source-videos/{id}/segments/{segmentId}/progress` | Reviewer | JSON | Đánh dấu hoặc bỏ dấu câu đã kiểm tra để tiếp tục duyệt video sau này.
`POST /api/reviewer/source-videos/{id}/suggest-labels` | Reviewer | — | Gợi ý hoặc kiểm tra lại nhãn vi/en cho các segment chưa được Reviewer duyệt.
`GET /api/reviewer/source-videos/checklist` | Reviewer | — | Tiêu chí và phiên bản checklist cần xác nhận khi duyệt video kết hợp.
`GET /api/reviewer/source-videos/next` | Reviewer | taskId, stage, sourceVideoId | Nhận video kế tiếp ở bước transcript, labels hoặc kết hợp. 204 nếu hàng chờ rỗng.
`POST /api/source-videos` | Speaker hoặc TaskManager hoặc Admin | JSON | Gửi một video YouTube, TikTok hoặc Facebook vào corpus hội thoại.
`GET /api/source-videos/{id}` | Speaker hoặc TaskManager hoặc Admin | — | Người gửi xem tiến độ; Admin xem được mọi video.
`POST /api/source-videos/upload` | Speaker hoặc TaskManager hoặc Admin | multipart/form-data | Gửi MP3 hoặc MP4 vào cùng hàng đợi phiên âm. Tối đa 24 MB.

## AI Review

Máy duyệt bản ghi: so transcript ASR với văn bản, bỏ phiếu hoặc bỏ quyền

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/ai-review/pending` | TaskManager hoặc Admin | limit | Hàng đợi các bản ghi đang chờ máy phán.
`POST /api/ai-review/run` | Admin | limit | Cho máy phá thế một lô bản ghi đang bị hai người duyệt lệch nhau.
`GET /api/recordings/{id}/ai-review` | Reviewer hoặc TaskManager hoặc Admin | — | Xem bằng chứng máy đã phán cho một bản ghi.
`POST /api/recordings/{id}/ai-review` | TaskManager hoặc Admin | — | Cho máy bỏ phiếu thứ ba để phá thế hai người duyệt lệch nhau.
`POST /api/recordings/{id}/ai-review-pair` | TaskManager hoặc Admin | — | Máy xử lý mọi bản ghi của một cặp đang cần AI phá thế.

## Datasets & Exports

Quản lý, phát hành và xuất bộ dữ liệu

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/datasets` | Admin | Page, PageSize, Sort, Dir | Danh sách dataset, mới nhất trước.
`POST /api/datasets` | Admin | JSON | Tạo dataset nháp từ bản duyệt đạt (chọn tay và/hoặc theo đợt).
`GET /api/datasets/{id}` | Admin | — | Chi tiết dataset, kèm các cặp câu còn thiếu một biến thể.
`DELETE /api/datasets/{id}` | Admin | — | Xoá dataset nháp. Dataset đã phát hành hoặc lưu trữ thì không xoá được.
`POST /api/datasets/{id}/archive` | Admin | — | Lưu trữ dataset đã phát hành.
`GET /api/datasets/{id}/download` | Admin | includeAudio | Tải dataset đã phát hành (ZIP gồm manifest.json, metadata.csv và audio/ nếu includeAudio=true).
`POST /api/datasets/{id}/release` | Admin | JSON | Phát hành dataset. Mỗi cặp câu phải đủ cả hai bản cs và vi.
`POST /api/admin/jobs` | Admin | JSON | Tạo tác vụ dataset, corpus hoặc report. Trả 202 và mã tác vụ.
`GET /api/admin/jobs?kind=report` | Admin | Query | Xem tiến độ 20 tác vụ gần nhất theo loại của chính mình.
`GET /api/admin/jobs/{id}/download` | Admin | Path | Tải ZIP hoặc CSV khi tác vụ hoàn tất.
`POST /api/datasets/export` | Admin hoặc TaskManager | JSON | Tải thẳng ZIP dữ liệu đã duyệt theo bản ghi, Speaker hoặc theo đợt, không cần tạo dataset.

## Dashboard & Statistics

Số liệu tổng quan và chất lượng dữ liệu

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/admin/dashboard` | Admin | — | Bảng tổng quan: số câu, số bản ghi, tổng thời lượng đã duyệt đạt, số người tham gia.
`GET /api/admin/statistics/rejection-reasons` | Admin | — | Nguyên nhân từ chối phổ biến — xếp theo số lần bị dùng.
`GET /api/admin/statistics/reviewers` | Admin | — | Số lượt duyệt audio và số báo lỗi nội dung đã xử lý của từng Reviewer.
`GET /api/admin/statistics/speakers` | Admin | — | Chất lượng theo từng người đọc: số bản nộp, số đạt, số bị từ chối, tỉ lệ đạt.
`GET /api/admin/statistics/waves` | Admin | — | Tiến độ từng đợt cùng các trường legacy và số task đã xong.

## Users

Quản lý tài khoản và phân quyền

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/users` | Admin hoặc TaskManager | Role, Status, Keyword, Page, PageSize, Sort, Dir | Danh sách tài khoản, lọc theo vai, trạng thái, họ tên hoặc email.
`POST /api/users` | Admin hoặc TaskManager | JSON | Tạo tài khoản.
`GET /api/users/{id}` | Admin hoặc TaskManager | — | Chi tiết một tài khoản, kèm hồ sơ người đọc và các task đang nhận.
`PATCH /api/users/{id}` | Admin hoặc TaskManager | JSON | Sửa họ tên hoặc số điện thoại. Trường nào không gửi thì giữ nguyên; gửi chuỗi rỗng để xoá số điện thoại.
`GET /api/users/{id}/domains` | Admin hoặc TaskManager | — | Chủ đề Reviewer này đủ trình độ duyệt nội dung.
`PUT /api/users/{id}/domains` | Admin hoặc TaskManager | JSON | Đặt lại toàn bộ chủ đề duyệt của một Reviewer.
`POST /api/users/{id}/lock` | Admin hoặc TaskManager | — | Khoá tài khoản.
`POST /api/users/{id}/reset-password` | Admin hoặc TaskManager | — | Cấp lại mật khẩu tạm khi người dùng quên mật khẩu, hoặc khi nghi tài khoản bị lộ.
`PUT /api/users/{id}/role` | Admin hoặc TaskManager | JSON | Đổi vai.
`POST /api/users/{id}/unlock` | Admin hoặc TaskManager | — | Mở khoá tài khoản.
`GET /api/users/speakers` | Admin hoặc TaskManager | WaveId, Keyword, Page, PageSize, Sort, Dir | Bảng Speaker của Admin: họ tên, email, giới tính, trạng thái và số cặp đã duyệt.

## Rejection Reasons

Danh mục lý do từ chối bản ghi và lý do lỗi câu

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/rejection-reasons` | JWT | activeOnly | Lý do từ chối BẢN GHI ÂM, chia theo bốn nhóm: nội dung, âm thanh, phát âm, khác.
`GET /api/script-error-reasons` | JWT | activeOnly | Lý do từ chối NỘI DUNG CÂU, dùng khi duyệt văn bản trước lúc thu.

## System Configuration

Tham số hệ thống, đổi được khi đang chạy

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`PUT /api/admin/config/{key}` | Admin | JSON | Đổi giá trị một tham số.
`POST /api/admin/domains` | Admin | JSON | Tạo chủ đề mới. Backend tự sinh `code` và chữ số trong mã câu.
`PUT /api/admin/domains/{code}` | Admin | JSON | Đổi tên hiển thị. `code` và chữ số trong mã câu không đổi.
`DELETE /api/admin/domains/{code}` | Admin | — | Xóa mềm: chủ đề biến khỏi danh sách chọn, dữ liệu cũ giữ nguyên code.
`GET /api/config` | JWT | — | Toàn bộ tham số hệ thống (đọc).
`GET /api/config/{key}` | JWT | — | Một tham số theo khoá.
`GET /api/config/topics` | JWT | includeInactive | Danh sách chủ đề (domain) đang dùng.

## LLM Usage

Hạn mức và thời điểm thử lại của các mô hình gán nhãn

Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích
--- | --- | --- | ---
`GET /api/llm/configs` | Admin | — | Xem phiên bản và danh sách cấu hình LLM.
`PUT /api/llm/configs` | Admin | JSON | Lưu danh sách cấu hình LLM.
`PUT /api/llm/configs/{id}/key` | Admin | JSON | Thay khóa API của một cấu hình LLM.
`POST /api/llm/models` | Admin | JSON | Liệt kê mô hình của nhà cung cấp.
`POST /api/llm/test` | Admin | JSON | Thử kết nối một mô hình.
`POST /api/llm/test-all` | Admin | JSON | Thử các mô hình đang bật.
`GET /api/llm/usage` | Admin | — | Xem mức sử dụng LLM.
