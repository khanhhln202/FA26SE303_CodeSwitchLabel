# CodeSwitchLabel — Backend

API thu thập và kiểm soát chất lượng dữ liệu tiếng nói Việt–Anh (code-switching).
Đồ án tốt nghiệp FA26SE303.

**Lược đồ database là `docs/FA26SE303_CodeSwitchLabel.sql` — file nhóm đã chốt.** Dự án không dùng EF migration:
PostgreSQL chạy file đó khi tạo database, còn EF Core chỉ ánh xạ vào lược đồ có sẵn. Khi sửa lược đồ,
cập nhật file này và `CodeSwitchLabelDbContext`; database đã chạy nhận thay đổi qua migration SQL trong `migrations/`.

## Duy trì hợp đồng API

1. Tìm nhóm trong [danh mục API](../docs/api-index.md). Khai báo tên và vị trí nhóm mới trong [ApiTags.cs](src/CodeSwitchLabel.Api/Infrastructure/ApiTags.cs). Đặt [Tags] ở controller khi các thao tác cùng nghiệp vụ, ở action khi cần chuyển riêng một thao tác sang nhóm khác.
2. Viết summary cho kết quả của thao tác. Trong remarks, nêu nơi lấy ID, điều kiện trạng thái và tác động khi gửi lại yêu cầu. Ghi rõ trường nào được phép bỏ qua trong DTO. Quyền truy cập lấy từ Authorize và AllowAnonymous.
3. Kiểm tra ví dụ trong [ApiUsageOperationFilter](src/CodeSwitchLabel.Api/Infrastructure/ApiUsageOperationFilter.cs) và chạy [SwaggerUsageTests](tests/CodeSwitchLabel.Tests/Integration/SwaggerUsageTests.cs) với cơ sở dữ liệu kiểm thử.
4. Chạy lại API để nạp XML mới. Từ thư mục gốc, dùng PowerShell và Node.js để cập nhật bảng. Kiểm tra diff trước khi commit để phát hiện route bị mất hoặc quyền bị thay đổi.

~~~powershell
$spec = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
Invoke-WebRequest http://localhost:5053/swagger/v1/swagger.json -OutFile $spec
node scripts/api-index.mjs $spec
git diff -- docs/api-index.md
~~~

Bảng chỉ chứa thông tin tra cứu. Khi cần phân biệt trường bắt buộc, giá trị mặc định hoặc các mã phản hồi, mở thao tác tương ứng trong Swagger.

## Yêu cầu máy

| Thứ | Phiên bản | Kiểm tra bằng |
|---|---|---|
| .NET SDK | **10.0** | `dotnet --version` |
| Docker Desktop | đang chạy | `docker info` |
| ffmpeg | 9.x, nằm trong PATH | `ffmpeg -version` |

Chạy `dotnet --list-sdks` và kiểm tra có SDK 10.0. Nếu chỉ cài runtime, bạn chưa thể build hoặc chạy test. Trên Windows, cài SDK bằng lệnh sau.

```bash
winget install --id Microsoft.DotNet.SDK.10 -e
```

Không cần `dotnet-ef` nữa vì dự án không còn migration.

Cài ffmpeg xong **phải mở terminal mới** thì PATH mới có hiệu lực:

```bash
winget install --id Gyan.FFmpeg -e
```

## Chạy

```bash
docker compose up -d postgres minio
```

Lần đầu, PostgreSQL tự chạy `docs/FA26SE303_CodeSwitchLabel.sql`: 27 bảng thật (+ partition `audit_log_default` = 28 `CREATE TABLE`),
25 kiểu ENUM, 33 trigger, 7 view, 29 hàm (trong đó có 2 hàm sinh mã) và dữ liệu danh mục. Con số này sinh ra từ chính file lược đồ —
đếm lại sau mỗi lần sửa:

```powershell
Select-String -Path docs/FA26SE303_CodeSwitchLabel.sql -Pattern '^CREATE (TABLE|TYPE|TRIGGER|VIEW|OR REPLACE FUNCTION)' -AllMatches |
  ForEach-Object { $_.Matches.Value } | Group-Object | Select-Object Count, Name
```

Trên bash/Git Bash:

```bash
grep -oE '^CREATE (TABLE|TYPE|TRIGGER|VIEW|OR REPLACE FUNCTION)' docs/FA26SE303_CodeSwitchLabel.sql | sort | uniq -c
```

```bash
dotnet run --project backend/src/CodeSwitchLabel.Api
```

API chờ tới khi lược đồ sẵn sàng, nạp tài khoản demo cùng vài cặp câu mẫu, rồi tạo bucket `recordings`.
Mở **http://localhost:5053** là vào thẳng Swagger.

Giao diện quản trị MinIO: **http://localhost:9090** — tài khoản ghi trong `docker-compose.yml`.

> **Vì sao MinIO lấy từ kho Coolify và giao diện ở cổng 9090?**
> Kho chính chủ `minio/minio` (Docker Hub lẫn quay.io) đều đã bị gỡ, nên dùng bản sao `coollabsio/minio`, ghim tag + digest.
> Windows giữ riêng cổng 9001 cho tiến trình System nên Docker không mở được — đổi cổng phía máy thật sang 9090.

### Chạy cả hệ thống bằng Docker — dành cho đội frontend

Máy chỉ cần Docker Desktop, không cần cài .NET hay ffmpeg:

```bash
docker compose --profile api up -d --build
```

Lệnh này dựng image API (nền Ubuntu 24.04, cài sẵn ffmpeg), rồi chạy cùng PostgreSQL và MinIO.
API ở **http://localhost:5053**, đúng cổng như khi chạy `dotnet run`, nên frontend không phải đổi cấu hình.
Lần build đầu phải tải image nền nên mất vài phút; các lần sau nhanh hơn nhiều.

Có code backend mới thì kéo về rồi chạy lại đúng lệnh trên. Dừng hệ thống:

```bash
docker compose --profile api down
```

> **Vì sao có hai địa chỉ kho file?** Trong mạng Docker, API gọi MinIO bằng `http://minio:9000`,
> nhưng trình duyệt chỉ vào được `http://localhost:9000`. Link nghe tạm có chữ ký gắn với tên máy chủ,
> nên phải ký bằng đúng địa chỉ trình duyệt sẽ mở. `ObjectStorage:PublicUrl` là địa chỉ đó; để trống
> thì dùng luôn `ObjectStorage:ServiceUrl`. Khi deploy, đặt nó bằng domain công khai của kho file.

Xoá sạch dữ liệu và dựng lại lược đồ từ đầu:

```bash
docker compose down -v; docker compose up -d postgres minio
```

## Tài khoản demo

Mật khẩu ở `appsettings.Development.json`, khoá `Seed:DefaultPassword`. Hash bằng **bcrypt**,
đúng độ rộng `VARCHAR(60)` của lược đồ.

| Tài khoản | Vai | `user_id` khi seed từ đầu |
|---|---|---|
| `admin@codeswitchlabel.local` | Admin | 1 |
| `manager@codeswitchlabel.local` | Task Manager | 2 |
| `reviewer@codeswitchlabel.local` | Reviewer | 3 |
| `reviewer2@codeswitchlabel.local` | Reviewer | 4 |
| `reviewer3@codeswitchlabel.local` | Reviewer | 5 |
| `speaker1@codeswitchlabel.local` | Speaker | 6 |
| `speaker2@codeswitchlabel.local` | Speaker | 7 |

Ba Reviewer để phủ trường hợp hai phiếu đầu lệch nhau: mỗi bản ghi duyệt mù **tối đa ba lượt của ba người khác nhau**, nhưng chốt ngay khi một bên đủ 2 phiếu.

`POST /api/auth/login` → chép `accessToken` → bấm **Authorize** → dán vào. Không cần gõ chữ `Bearer`.

## Mô hình dữ liệu cốt lõi

**Một `script` là một CẶP CÂU**, không phải một câu:

| Cột | Nội dung |
|---|---|
| `cs_content` | Câu chen tiếng Anh, **giữ nguyên nhãn**: `[vi]Em nên [en]scan [vi]tài liệu này.` |
| `vi_content` | Câu thuần Việt tương đương: `[vi]Em nên quét tài liệu này.` |
| `alignment` | JSON ánh xạ từng từ: `scan → quét`. Cột này nhóm thêm vào lược đồ để dữ liệu của cô không mất sau khi nhập |

**Mã câu có nghĩa**, do hàm `fn_generate_script_id` của database sinh — 12 chữ số sau `s_`:

```
s_ 2 1 1 000000001
   │ │ │ └──── 9 chữ số thứ tự, tăng dần
   │ │ └────── quan hệ Anh–Việt: 1 dịch trực tiếp, 2 danh từ riêng
   │ └──────── chủ đề: `id_digit` của bảng `domain` (1..9; seed: 1 IT, 2 giáo dục, 3 đời sống)
   └────────── số từ tiếng Anh trong câu (1..9)
```

ID cũ 9 chữ số (`s_211000001`) vẫn hợp lệ và không bị đổi; frontend coi ID là chuỗi mờ.

Trigger `fn_script_word_consistency` (kèm FK `script.domain → domain.code`) bắt hai chữ số đầu phải
khớp `en_word_count` và `domain.id_digit`, nên **không thể ghi một mã sai ý nghĩa**, kể cả bằng SQL tay.

### Chủ đề là dữ liệu, không phải ENUM

Bảng `domain` (V29) thay enum `script_domain`: Admin tạo/đổi tên/xóa mềm qua `/api/admin/domains`
mà không phải deploy lại code. `code` và `id_digit` bất biến (trigger database); chỉ tên hiển thị đổi được.

- Tối đa **9 chủ đề kể cả chủ đề đã xóa mềm**, vì mã câu chỉ có một chữ số cho chủ đề; chữ số không tái sử dụng.
- Xóa là **xóa mềm**: dữ liệu cũ vẫn mang `code`. Chủ đề đã xóa không chọn được cho câu/đợt/task mới
  hay gán mới cho Reviewer (`422 domain_inactive`), nhưng sửa đợt/task cũ vẫn giữ được chủ đề đó và
  Reviewer đã được gán từ trước vẫn giữ nguyên chủ đề đó.
- Không xóa được chủ đề hoạt động cuối cùng (`409 domain_last_active`). Xóa chủ đề đã dùng vẫn là xóa mềm;
  câu/đợt/task cũ giữ nguyên code. Tạo trùng tên → `409 domain_name_exists`; quá 9 → `409 domain_limit_reached`;
  tên phải 2–100 ký tự (`422 invalid_domain_name`).
- `GET /api/config/topics` trả `{ code, name, isActive }`; `?includeInactive=true` chỉ Admin.
  Backend nhận `code` hoặc tên (không phân biệt hoa thường/dấu) ở mọi trường `domain`, nhưng nên gửi `code`.
  Mã chính xác được ưu tiên; nếu chỉ có tên thì chủ đề đang hoạt động thắng chủ đề đã xóa cùng tên.

**Mỗi cặp câu cần hai bản ghi âm**, mã suy ra từ mã câu:

```
r_cs_211000000001_u6      Speaker 6 đọc câu chen tiếng Anh
r_vi_211000000001_u6      Speaker 6 đọc câu thuần Việt
r_cs_211000000001_u6_t2   Speaker 6 thu lại lần hai
```

**Nhiều Speaker có thể đọc cùng một cặp câu.** Mã bản ghi mang `_u<speakerId>` để không đụng
nhau; mỗi Speaker chỉ có tối đa một bản `pending_review`/`approved` cho mỗi cặp + biến thể
(`uq_recording_active_variant`). Bản của người khác không chặn. ID lịch sử không có `_u`
vẫn hợp lệ và không bị đổi.

## Vòng đời dữ liệu

```
Admin nhập input_text.json (hoặc .txt, LLM/luật)  →  script: pending_validation
        │
        │  Speaker/Reviewer duyệt nội dung (Review Text)
        ▼
    validated  ──►  Speaker thu 2 bản: cs + vi  ──►  mỗi bản duyệt mù tối đa 3 lượt
        ▲                                                      │
        │                                                      ▼
        └──── lý do nhóm "content" ◄──── đa số từ chối ──► rejected
                                     └── đa số duyệt đạt ──► approved
                                                               │
                                          cả cs và vi đạt ──►  cặp câu tính là XONG
```

## Cấu hình model dự phòng cho gán nhãn

Từ V75, chạy [V76](../migrations/V76__llm_label_retry.sql) rồi [V77](../migrations/V77__task_coordination.sql) trước khi khởi động API. Chạy V77 trong một giao dịch. Database mới dùng [schema đầy đủ](../docs/FA26SE303_CodeSwitchLabel.sql). Xem [lịch điều phối và nhiệm vụ con](../docs/task-coordination-api.md).

Các máy chạy API cần cùng `LLM_ENCRYPTION_KEY` hoặc cùng `Jwt:Key` khi để trống khóa mã hóa riêng. Xem [hướng dẫn đổi khóa](../README.md) trước khi đổi khóa ký JWT.

1. Đăng nhập Swagger với quyền Admin. Đọc GET /api/llm/configs để lấy version và toàn bộ items.
2. Dùng POST /api/llm/models để xem model và POST /api/llm/test để thử từng cấu hình. Hai thao tác này không lưu cấu hình.
3. Gửi PUT /api/llm/configs với version và toàn bộ danh sách cần giữ. Mỗi mục có UUID riêng. Đặt các model dự phòng cùng stage initial, bật isEnabled và xếp theo thứ tự muốn thử. crossCheck có danh sách riêng. Bỏ apiKey để giữ khóa cũ nếu endpoint không đổi.
4. Đọc GET /api/llm/usage để kiểm tra isBlocked, blockReason và retryAt. Khi gặp 401, dùng PUT /api/llm/configs/{id}/key với version hiện tại và apiKey mới. Khi gặp 409, đọc lại cấu hình trước khi lưu.

Với câu trong source_segment, worker kiểm tra hàng đợi mỗi 10 giây khi rảnh. Mỗi lượt nhận tối đa 16 câu cùng video và bước. Kết quả hợp lệ được lưu ngay cùng giao dịch tạo hàng chờ cho các câu thiếu. Worker bỏ qua câu đã được người duyệt sửa. Khi tiến trình dừng đột ngột, lượt nhận việc hết hạn sau 12 phút. Nhà cung cấp có thể nhận lại yêu cầu nếu server dừng sau khi gọi model và trước khi lưu kết quả.

Lỗi 429 dùng Retry-After hoặc 5 phút. Lỗi 403 và 404 chờ 30 phút, lỗi mạng và 5xx chờ 1 phút, phản hồi sai định dạng chờ 30 giây. Lỗi 401 chờ thay khóa. Việc lưu cấu hình đánh thức hàng chờ. Chỉ chọn các nhà cung cấp được phép nhận dữ liệu và kiểm tra hạn mức từng model.

## Nhập câu từ file .txt (LLM hoặc luật)

`POST /api/scripts/import` nhận thêm file `.txt` bên cạnh JSON:

- Giao diện Admin dùng `POST /api/scripts/import/jobs`: API lưu file vào object storage, tạo job rồi trả `202` cùng `jobId`; worker xử lý tuần tự, kể cả sau khi request hoặc trang kết thúc. Theo dõi 20 job gần nhất bằng `GET /api/scripts/import/jobs`, xem kết quả đầy đủ bằng `GET /api/scripts/import/jobs/{jobId}`. Job chỉ hiện với Admin đã gửi nó. Route đồng bộ `POST /api/scripts/import` vẫn được giữ cho client cũ.

- Mỗi cặp đúng **hai dòng không rỗng**: dòng đầu là câu trộn Việt–Anh, dòng sau là câu thuần Việt; dòng trống bị bỏ qua.
- Mỗi câu phải kết thúc bằng **dấu chấm, chấm than hoặc dấu hỏi**; không có giới hạn riêng về số cặp (request tối đa **20 MB**).
- Bắt buộc gửi kèm trường form `Domain`: dùng `code` lấy từ `GET /api/config/topics` (`ItTechnology`, `Education`, `DailyLife`, hoặc chủ đề Admin tự tạo). Backend khớp `code` hoặc tên, không phân biệt hoa thường/dấu; tên cũ như `IT/Technology` vẫn nhận, nhưng chủ đề đã xóa mềm trả `422 domain_inactive`.
- Có cấu hình `Llm:Endpoint`/`Model` thì backend chạy luật trước; chỉ gọi LLM OpenAI-compatible (`LabelingService`) cho cặp mà luật để trống nghĩa tiếng Việt hoặc báo hai câu lệch nghĩa. Từ ngữ và thứ tự hai câu phải giữ nguyên; LLM sửa từ thì cặp đó bị bỏ qua và giữ kết quả luật.
- Khi không gọi LLM, backend gán nhãn bằng luật: từ có ký tự ngoài ASCII là tiếng Việt; từ ASCII là tiếng Việt khi là hư từ quen thuộc hoặc có trong từ điển âm tiết Việt không dấu và cũng xuất hiện trong câu thuần Việt. Nghĩa tiếng Việt lấy bằng cách đối chiếu các từ chung của hai câu: đoạn giữa hai từ chung là nghĩa của đoạn tiếng Anh giữa hai mốc đó, nên một từ có thể ứng với nhiều từ (`email` → `thư điện tử`) mà không làm lệch các từ phía sau; đoạn không đối chiếu được thì lấy theo vị trí, hết từ thì để trống cho người duyệt điền. Đây là heuristic, không thay thế bước duyệt nội dung. Luật cũng đặt `semanticWarning` khi một từ `[vi]` của câu trộn không có trong câu thuần Việt (so sau khi bỏ dấu, không phân biệt hoa thường, giữ thứ tự).
- Cấu hình trong section `Llm`: `Endpoint`, `Model`, `ApiKey` (tuỳ chọn), `TimeoutSeconds` (mặc định 60). Thiếu `Endpoint`/`Model` thì API vẫn chạy và import `.txt` dùng luật.
- Cặp gán nhãn lỗi được ghi vào `skipped` với `id = pair-N`: LLM lỗi hoặc trả kết quả không đọc được thì giữ kết quả luật; chỉ cặp mà luật cũng lỗi mới bị bỏ với mã `invalid_text_format`/`invalid_language_tags`, các cặp còn lại vẫn nhập bình thường.
- Khi bước gán nhãn tự động thấy hai câu **lệch nghĩa** (LLM) hoặc từ `[vi]` của câu trộn không khớp câu thuần Việt (luật), nó trả `semanticWarning` (backend cắt còn tối đa 500 ký tự) và lưu vào
  `script.semantic_warning`. Cảnh báo hiện ở chi tiết câu và bản ghi của Speaker/Reviewer, **không có trong DTO danh sách**;
  sửa nội dung câu thì service xóa cảnh báo cũ. File JSON không gửi trường này.

## Luật duyệt

- **Mặc định có tối đa ba phiếu độc lập (`review.rounds_required`).** `UNIQUE(recording_id, reviewer_id)` chặn một
  người duyệt hai lần; `UNIQUE(recording_id, review_round)` chặn hai người cùng ghi một vòng.
- **Mọi lượt đều duyệt mù.** Reviewer không thấy ý kiến người khác trên màn hình duyệt; lịch sử của
  chính họ thì mở đủ phiếu sau khi họ đã bỏ phiếu (xem `docs/FE-INTEGRATION.md`).
- **Trigger `trg_review_majority` chốt ngay khi một bên đủ đa số** `(n/2)+1` — với 3 lượt là 2 phiếu.
  Lượt thứ ba chỉ còn cần khi hai phiếu đầu lệch nhau; hoà ở số vòng chẵn thì tính là trượt.
- **Reviewer dùng chung hàng chờ ghi âm.** GET next theo task ghép luôn chọn ngẫu nhiên,
  bỏ qua bộ lọc Speaker. Chỉ tiêu cá nhân không chặn lượt duyệt tiếp theo. Mức gợi ý bằng
  60% trung bình của nhóm người trong khoảng thời gian từ khi từng Reviewer được giao việc.
  Xem [quy tắc đếm và ví dụ](../docs/task-coordination-api.md#theo-dõi-đóng-góp).
  Với cấu hình 3 lượt, cần ít nhất hai người khác nhau. Nếu AI không thể phân xử,
  quản lý có thể bổ sung người thứ ba. Lấy mức tối thiểu qua
  `GET /api/tasks/recording-review/minimum-reviewers`. Khi giao việc, có thể bỏ qua
  `targetQty` của từng người. Ví dụ 1.000 cặp cần 2.000 lượt, chia cho ba người
  thành 667, 667, 666. Tiến độ cá nhân có thể vượt 100%. Tiến độ task đếm cặp đã chốt.
  Khi ASR bị giới hạn tần suất, worker ngừng xử lý lô hiện tại và thử lại ở lần quét tiếp theo
  theo thời gian chờ của nhà cung cấp. Lỗi này không trừ số lần thử của bản ghi.
  Với cấu hình 3 lượt, AI chỉ phân xử khi hai người duyệt bất đồng. Phiếu AI không được
  tính vào đóng góp cá nhân hay chỉ tiêu của nhóm người duyệt.
  Khi đổi nhóm trong giai đoạn duyệt, mỗi người giữ các cặp đã bắt đầu.
  Chỉ các cặp chưa ai duyệt được chia lại theo số phiếu cần để đạt đa số.
- **Từ chối bắt buộc ít nhất một lý do**; duyệt đạt thì không được kèm lý do.
- **Lý do thuộc nhóm `content`** là lỗi của bản ghi — người đọc đọc lệch văn bản.
  Từ V18, từ chối bản ghi vì nhóm này **không** đưa cặp câu về `pending_validation` nữa;
  câu giữ nguyên `Validated` và chỉ cần thu lại. Câu viết sai thật thì dùng đề xuất sửa câu.

> **Trạng thái bản ghi do DATABASE chốt, không phải code.** `ReviewService` ghi lượt duyệt rồi
> **đọc lại** trạng thái. Lớp `ReviewRules` trong C# chỉ là bản sao của luật để tầng trên hiển thị
> và để unit test — không bao giờ được dùng để ghi.

### Bản ghi tự vào hàng chờ task duyệt (TEAM_018)

Task Manager giao nhiệm vụ duyệt cho Reviewer **trước khi có bản ghi** là chuyện thường — hàng chờ
lúc đó trống. Speaker thu xong (bản `pending_review`), hệ thống tự thêm bản ghi vào **mọi task duyệt
chưa huỷ của cùng đợt** (`task_recording`, trạng thái `queued`), kể cả task đã đủ chỉ tiêu —
quyền nhận cặp mới phụ thuộc chỉ tiêu của từng Reviewer. Task Manager không phải "Thêm mục" lần nữa; cách thêm tay/autoFill
vẫn giữ nguyên cho việc điều chỉnh.

- Bản **trượt QC** (`qc_failed`) không bao giờ tới vòng duyệt nên không vào hàng chờ.
- Bản thu **ngoài đợt** (task độc lập hoặc thu ngoài task) không push vào task nào — Reviewer nhặt
  ở hàng chờ chung (`GET /api/reviewer/recordings/next`).
- Việc thêm nằm **trong cùng transaction** với lúc lưu bản ghi (`RecordingService` →
  `TaskProgressTracker`), nên không có cửa sổ "bản ghi có mà hàng chờ chưa có".

### Hai người duyệt cùng lúc

| Lớp | Cách làm | Chặn được gì |
|---|---|---|
| **Khoá bi quan** | `SELECT ... FOR UPDATE` trên hàng `recording` trong transaction | Hai người không ghi **cùng lúc** |
| **Kiểm tra lạc quan** | Client gửi `expectedRound` — vòng họ thấy lúc nhận bản ghi | Người đến sau không bị **ghi nhầm vòng**, nhận 409 `round_changed` |
| **Ràng buộc database** | `UNIQUE(recording_id, review_round)` | Lưới chắn cuối, kể cả khi ghi thẳng bằng SQL |

## Máy duyệt bản ghi (tuỳ chọn)

Bật bằng `ai_review.enabled=true` và cấu hình `Asr:*`. Máy **không phải nút bấm lúc nào cũng được**:
hai Reviewer duyệt trước; cùng kết quả thì bản ghi chốt ở lượt 2 và máy không tham gia. Chỉ khi hai
phiếu **lệch nhau** máy mới vào làm **phiếu thứ ba** — gọi `POST /api/recordings/{id}/ai-review`, hoặc
để `ai_review.auto_enabled=true` cho worker tự nhặt hàng đợi.

- Máy lấy audio, gọi ASR chuyển thành chữ, so với câu phải đọc và tính **WER** (cả bản có dấu lẫn bỏ dấu,
  lấy số nhỏ hơn). WER ≥ `ai_review.wer_decision_threshold` (mặc định 0.40) → `rejected` với lý do
  `content_mismatch`; dưới ngưỡng → `approved`. Máy không bao giờ chọn ba lý do còn lại
  (`background_noise`, `mispronunciation`, `other`).
- Phiếu máy đi đúng đường của người (`IReviewService.SubmitAsync`), nên chịu đủ ràng buộc: không tự duyệt,
  không duyệt hai lần; trigger đa số chốt ngay sau phiếu thứ ba.
- Endpoint: `POST /api/recordings/{id}/ai-review` (TaskManager/Admin), `POST /api/ai-review/run?limit=10`
  (Admin), `GET /api/ai-review/pending`, `GET /api/recordings/{id}/ai-review` (Reviewer trở lên).
  Chưa tới lượt máy → `409 ai_review_not_tiebreak` và **không gọi ASR** (không tốn tiền).
- Tắt mặc định. Thiếu `Asr:Endpoint`/`Model` → `422 asr_not_configured`; tính năng tắt → `422 ai_review_disabled`.

## Đề xuất câu (yêu cầu 2.5)

Speaker **báo lỗi nội dung** hoặc **đề xuất sửa** một câu đã duyệt nội dung
— đề xuất vào thẳng hàng chờ của Reviewer (`script_proposal`), không cần giao việc.
`Edit` chỉ dành cho câu **chưa có bản ghi âm**; `Report` gửi được cả khi câu đã thu:

```http
POST /api/speaker/scripts/s_211000000001/proposals     (Speaker)
     { "kind": "Report", "errorReasonCode": "mismatch", "comment": "…" }
     { "kind": "Edit", "proposedCsContent": "…", "proposedViContent": "…", "proposedAlignment": [ … ] }
GET  /api/reviewer/proposals                        (Reviewer) — lọc ?kind=&domain=&keyword=, FIFO cũ nhất trước
POST /api/reviewer/proposals/12/resolve             (Reviewer)
     { "decision": "Accepted", "appliedCsContent": "…", "appliedViContent": "…" }
     { "decision": "Rejected", "comment": "…" }
```

- **Trong lúc chờ, câu tạm chưa thu được** (mục `task_script` chuyển `reported`) và đường
  nộp bản ghi trả `409 script_has_pending_proposal` — người đọc giữ câu từ trước cũng không nộp được
  bản thu nội dung cũ. Không còn hàng đợi ghi âm để rút/trả.
- **Mỗi câu tối đa MỘT đề xuất chờ** — index bộ phận `uq_script_proposal_pending`; gửi đề xuất thứ
  hai trả `409 proposal_pending_exists`.
- **Duyệt (Accepted)** = chốt nội dung mới cho câu: nội dung áp vào `script`, ghi thêm **một lượt
  `Edited`** vào lịch sử câu; đề xuất Report **bắt buộc kèm bản chốt** (duyệt mà không sửa thì câu vẫn
  sai như cũ, trả `422 applied_content_required`). Bản sửa theo đúng luật sửa nội dung — số từ tiếng
  Anh (`en_word_count_locked`) và quan hệ Anh–Việt (`relation_locked`) khoá theo mã câu.
- **Từ chối (Rejected)** bắt buộc ghi lý do (`422 decision_note_required`); câu không đổi gì.
  Khi Reviewer từ chối báo lỗi, Speaker vẫn giữ câu thay thế hoặc chờ Manager bổ sung câu.
- **Chốt rồi** thì không đổi quyết định được nữa (`409 proposal_already_decided`). Câu bị loại khỏi kho
  trong lúc chờ thì đề xuất tự đóng.
- Ba bất biến trên do **trigger database** giữ (`fn_script_proposal_guard` /
  `fn_script_proposal_close_on_script`), không chỉ ở service — đường ghi SQL thẳng cũng phải tuân.

## Nhận dạng video và nhãn tiếng Anh

`POST /api/source-videos/upload` giữ nguyên hợp đồng. `SourceCorpus__RecognitionWindowSeconds`
mặc định 600 giây, giới hạn 30–600. Có thể giảm về 120 trên máy ít RAM. Video ngắn
được nhận dạng một lần. Với video dài, dịch vụ ưu tiên khoảng lặng hoặc cuối câu trong
25 giây cuối mỗi đoạn. Khi lời nói liên tục, dịch vụ thử mốc từ để nhận dạng lại phần
giao nhau. Nếu vẫn phải cắt giữa lời nói, dịch vụ nhận dạng lại một lần với tối đa
10 giây mỗi bên. Nếu không đủ căn cứ để ghép, giữ nguyên kết quả và ghi mốc cần
kiểm tra trong `errorMessage`.

Kết quả `alignment` của từng đoạn video giữ lần xuất hiện đầu tiên của mỗi từ, bỏ khoảng
trắng hai đầu khi so sánh và không phân biệt hoa thường. Câu gốc vẫn giữ các lần lặp.
Có thể lưu nháp khi còn thiếu nghĩa. Trước khi duyệt, mỗi từ tiếng Anh khác nhau
phải có nghĩa riêng, trừ tên riêng giữ nguyên. Một dòng dịch cho cả cụm không thay thế các từ. Khi thiếu nghĩa, API trả 422 kèm từ cần sửa
(`alignment_incomplete` hoặc `source_alignment_incomplete`).
Không chạy cập nhật hàng loạt trên nhãn đã duyệt.

### Cập nhật chỉ tiêu duyệt ghi âm đang thực hiện

Cơ sở dữ liệu mới dùng [lược đồ đầy đủ](../docs/FA26SE303_CodeSwitchLabel.sql).
Với bản cũ, sao lưu rồi áp dụng [V91](../migrations/V91__reviewer_remaining_quota.sql)
để cho phép chỉ tiêu bằng 0. Tiếp theo áp dụng [V92](../migrations/V92__minimum_human_reviews.sql)
trước khi khởi động API mới. V92 đặt cấu hình cũ dưới 2 lượt về mặc định 3,
chặn mức dưới 2 và chỉ cho AI bỏ phiếu sau hai phiếu khác nhau của người duyệt.
Với database ở V92, chạy [V93](../migrations/V93__review_pair_slots.sql) trước khi bật API mới.
Bảng review_pair_slot lưu phần việc theo nhiệm vụ duyệt, người duyệt, người đọc và câu.
Các nhiệm vụ cũ vẫn kiểm tra chỉ tiêu từ phiếu đã lưu. Khi quản lý chia lại, hệ thống
ghi nhận các cặp đang chờ theo phân công mới. Các bản ghi đã chốt giữ nguyên kết quả.
Tạm dừng giao việc và duyệt, kiểm tra chuỗi kết nối
rồi chạy từ thư mục API đã publish. Lưu kết quả xem trước trước khi áp dụng.

```sh
dotnet CodeSwitchLabel.Api.dll --review-quotas=preview > preview.log
dotnet CodeSwitchLabel.Api.dll --review-quotas=apply > apply.log
dotnet CodeSwitchLabel.Api.dll --review-quotas=preview
```

Mỗi dòng thay đổi ghi `TaskId`, `AssignmentId`, `Previous`, `Target`. Mỗi task có
giao dịch riêng. Khi dữ liệu không đổi, lần xem cuối không còn dòng thay đổi.
Task đã đóng và lịch sử giao lại vẫn giữ nguyên. Nếu cần hoàn tác trước khi mở lại,
khôi phục `task_assignment.target_qty` từ bản sao lưu cho đúng các lượt giao đã đổi,
đối chiếu cả hai mã và chỉ khôi phục nếu giá trị hiện tại còn bằng `Target`.
Chỉ khôi phục ràng buộc cũ khi không còn chỉ tiêu bằng 0.

Khi gặp HTTP 429, các tác vụ trong cùng tiến trình dùng chung thời gian chờ theo
endpoint và model. Sau thời gian chờ chỉ một yêu cầu thăm dò được chạy. Kiểm duyệt
ghi âm có thể dùng ASR dự phòng đã cấu hình. Video có mốc thời gian vẫn chỉ dùng
ASR cục bộ. Các tiến trình API khác nhau không chia sẻ bộ đếm này.

### Kiểm tra cửa sổ nhận dạng

Đo một lượt trong container cục bộ giới hạn 2 CPU và 4 GiB, dùng faster-whisper
large-v3-turbo CT2, int8, VAD, beam 1, tiếng Anh và mốc từng từ. Đặt hai câu giọng
tổng hợp có từ “coffee” lặp lại ở giây 117, phần còn lại im lặng. Mẫu 30 giây đặt giọng
ở giây 10. Mỗi cấu hình đều trả đủ hai câu và cả hai lần nói “coffee”.

| Độ dài | ASR với đoạn 120 giây | ASR với đoạn 600 giây |
| --- | ---: | ---: |
| 30 giây | 47,42 giây | Cùng một yêu cầu |
| 19 phút | 93,22 giây | 66,63 giây |
| 30 phút | 110,46 giây | 57,72 giây |

RSS cao nhất của tiến trình nhận dạng là 1,61 GiB. Thời gian chỉ tính nhận dạng trực tiếp
trên mẫu đã giải mã, chưa bao gồm tải lên, hàng chờ và ghi dữ liệu. VAD bỏ qua phần
im lặng nên cần đo lại với hội thoại liên tục trước khi ước tính năng lực máy chủ.
Các ca trong `MeetingRegressionTests` kiểm tra việc nối lại câu và mốc từ bằng ASR giả lập.

## Giao việc

```
Mới tạo ──────────────────────────► InProgress ─ đạt chỉ tiêu ─► Completed
                                           ▲                            │
                                           └── nâng chỉ tiêu ───────────┘
                                           └── bấm tay Completed/InProgress/Cancelled (PATCH, giữ tới khi có việc thật)
```

Task mới tạo ra đã là `InProgress` — không còn `Draft`/`Open` (TEAM_013: hai trạng thái
đó chỉ nói về việc giao chứ không nói về việc làm).

- **Chỉ tiêu task thu âm đếm theo CẶP CÂU.** Một cặp chỉ tính là xong khi **cả hai** bản cs và vi
  đều được duyệt đạt. Chỉ tiêu task duyệt đếm theo số bản ghi.
- **Free Batch giữ nguyên câu gốc**: Admin tạo qua `POST /api/admin/free-batches` từ các script
  cùng chủ đề đã duyệt, chưa từng ghi âm, chưa có đề xuất chờ và chưa thuộc task ghi âm còn chạy.
  Task Manager/Admin xem danh sách tại `GET /api/free-batches`, chi tiết (gồm `scriptId`,
  `createdBy`, `importBatchId`, `contributionTaskId`, `waveId`) tại `GET /api/free-batches/{id}`,
  rồi dùng các mã gốc trong `scriptIds` hoặc `POST /api/tasks/{id}/items`. Câu đang ghi âm hoặc
  đã ghi âm không được thêm vào task ghi âm mới; database tuần tự hoá các lần giữ cùng câu.
  Script còn thành viên Free Batch không thể xoá cứng để giữ lại lịch sử/provenance.
- **Speaker báo lỗi thì tiến độ và chỉ tiêu giữ nguyên.** Task thường và task điều phối đều
  lấy câu dự phòng cho đúng Speaker. Speaker có thể báo lỗi tiếp trên câu thay thế. Khi hết
  câu dự phòng, Speaker tiếp tục làm các câu còn lại. Manager bổ sung câu qua
  `POST /api/tasks/{id}/reserve` để giao lại các vị trí đang thiếu.
- **Chia báo lỗi khi quản lý xác nhận.** Đọc `GET /api/tasks/{rootId}/coordination` để lấy
  `reportReview.reportReviewTaskId`. Xem các câu chưa giao qua
  `GET /api/tasks/{rootId}/reports?status=unassigned&page=1&pageSize=20`.
  Gửi `PUT /api/tasks/{reportReviewTaskId}/assignments` với
  `{"assignments":[{"userId":7}],"proposalIds":[101,103]}` để chỉ chia hai câu.
  Bắt buộc gửi `proposalIds` khi giao hoặc giao lại câu báo lỗi. Danh sách phải có ít nhất một ID và không trùng lặp.
- **Đổi người duyệt.** Lấy `stage`, `version` và `reviewTaskIds` từ API điều phối.
  Ví dụ gửi `PUT /api/tasks/{rootId}/coordination/reviewers` với
  `{"expectedStage":"Retake","version":4,"requestId":"rv-42","scope":"selected","taskIds":[64],"reviewers":[{"userId":7},{"userId":8},{"userId":9}]}`.
  Dùng mã nhiệm vụ duyệt, không dùng mã nhiệm vụ của người đọc.
  Có thể gửi `targetQty` cho từng người. Với 100 cặp, cấu hình 3 vòng cần 200 lượt để đạt đa số.
  Ví dụ `[{"userId":7,"targetQty":80},{"userId":8,"targetQty":70},{"userId":9}]`
  giao 80, 70 và 50 lượt khi chưa có ai duyệt. Chỉ tiêu tính theo cặp, gồm cả phần người đó đã làm.
  Các lượt đã hoàn thành của người rời nhóm vẫn tính vào tổng. API trả 422 nếu chia thiếu, dư
  hoặc giảm chỉ tiêu dưới số cặp đã hoàn thành. Hệ thống giữ chỗ cho từng cặp được giao.
  Sau khi đủ chỉ tiêu, RV vẫn có thể hoàn tất bản thứ hai của cặp đã bắt đầu hoặc phân xử
  khi các phiếu trước bất đồng và bản ghi chưa đạt đa số.
  Khi thay một người và bỏ trống toàn bộ chỉ tiêu, hệ thống giữ phần của các thành viên khác.
  Ví dụ người cũ đã hoàn thành 20/66 cặp thì người mới nhận 46. Một cặp mới duyệt đạt một bản
  vẫn tính là chưa hoàn thành.
  Với `pairedReviewers`, gửi toàn bộ chỉ tiêu bằng số cặp của nhiệm vụ là cách FE cũ yêu cầu chia tự động.
  Để đổi cả bước, dùng `"scope":"stage"` và bỏ `taskIds`. Hệ thống giữ phiếu cũ và tính chỉ tiêu theo từng nhiệm vụ.
- **Chuyển sớm.** Gửi `POST /api/tasks/{rootId}/advance` với
  `{"expectedStage":"Retake","version":5,"requestId":"move-43"}`.
  Mỗi lần chuyển đi một bước theo thứ tự Recording → Review → Retake → Reserve.
  Dùng lại cùng mã khi thử lại đúng yêu cầu. Nếu gặp `stale_stage`, đọc lại trạng thái trước khi thao tác.
  Bản chờ duyệt giữ nguyên mã và phiếu khi chuyển. Khi giao câu mới thu một bản cho người dự phòng,
  hệ thống lưu bản lẻ vào lịch sử và yêu cầu người mới thu đủ hai bản.
- **Duyệt ghi âm và duyệt bù tính theo cặp câu.** Với task gắn qua `recordingTaskId`,
  mỗi Reviewer hoàn thành một câu khi duyệt đạt cả hai bản của cùng Speaker hoặc từ chối
  một bản. Quyết định cá nhân và kết quả biểu quyết chung được tính riêng.
  API `GET /api/reviewer/tasks` trả `taskType = Report` cho task duyệt câu báo lỗi.
  Khi nâng cấp database từ V78, chạy [V79](../migrations/V79__recording_review_pair_quotas.sql)
  để sửa chỉ tiêu gấp đôi của task đang chạy và các lượt giao tương ứng.
- **Một task giao cho NHIỀU người** (TEAM_010): `POST /api/tasks/{id}/assign` nhận
  `{ "userIds": [6, 7] }` và giao **thêm**, không đuổi người đang nhận. Index
  `uq_task_assignment_active_user` chặn giao trùng một người trên cả `active` lẫn `completed`
  (V17); gỡ người ra thì lượt giao chuyển `reassigned`, không bị xoá.
- **Quota nằm trên từng lượt giao** (V12): `task.target_qty` là chỉ tiêu cả nhóm, còn
  `task_assignment.target_qty` là quota riêng của người nhận, tổng phải bằng đúng chỉ tiêu task.
  Giao không kèm quota thì backend chia phần nguyên + dư (100 cho 3 người = 34/33/33);
  `PUT /api/tasks/{id}/assignments` thay cả bảng phân công và đặt quota từng người. Speaker thấy
  `myProgress` tính trên quota của mình, `teamProgress` trên chỉ tiêu task; trang chủ và bảng xếp
  hạng đợt cũng dùng quota cá nhân.
- **Wave không còn chỉ tiêu.** `wave.target_qty` được giữ làm trường legacy để tương thích API
  (giá trị Wave mới là `0`); mọi Task có chỉ tiêu riêng và không bị giới hạn bởi tổng Wave.
- **Lượt giao tự chuyển trạng thái theo quota riêng** (V17): `TaskProgressTracker` chấm lại sau
  mỗi việc thật — `done >= target_qty` → `Completed`, `done < target_qty` → `Active`. Nâng chỉ
  tiêu hoặc bản ghi bị từ chối làm done tụt thì lượt giao tự mở lại. `Completed` **không phải
  trạng thái cuối và không khoá việc**: mọi truy vấn người nhận / quyền làm việc tính cả
  `Active` lẫn `Completed`; chỉ `Reassigned`/`Cancelled` mới là đã rời task. Database cũ áp
  `migrations/V17__assignment_completed_on_quota.sql` (có backfill theo dữ liệu sẵn có).
- **Có thể giao người nhận ngay khi tạo task** (TEAM_021): thêm `assigneeUserIds` vào `POST /api/tasks`.
  Danh sách được loại trùng; người nhận phải đang hoạt động và đúng vai trò (Speaker cho thu âm,
  Reviewer cho duyệt). Quota được chia đều, phần dư ưu tiên người đứng trước. Với task thu âm,
  backend lấy các cặp `Validated` theo chủ đề mà từng Speaker chưa có bản chờ duyệt/đạt, tối đa
  quota, rồi gán từng cặp chưa ghi âm và chưa giữ trong task ghi âm khác (`task_script.assignee_user_id`);
  kho ít hơn chỉ tiêu thì vẫn tạo task và mỗi người nhận tối đa số câu còn thu được. Nhiều Speaker
  có thể nhận cùng một cặp trong cùng task — mỗi người một dòng `task_script` (khoá `task_script_id`)
  và một bản ghi riêng. Bỏ trường hoặc gửi mảng rỗng để tạo task chưa có người nhận như trước.
  Database triển khai cũ cần V14/V15 trước V17 và
  `migrations/V21__multi_speaker_scripts.sql`.
- **Trạng thái task tự tính lại** từ số liệu thật sau mỗi việc xảy ra (đạt chỉ tiêu →
  `Completed`, chưa đạt → `InProgress`); chỉ còn ba giá trị (`InProgress`/`Completed`/`Cancelled`).
  **TEAM_016**: `Completed` KHÔNG khoá công việc — người nhận còn lượt giao `Active` hoặc
  `Completed` vẫn có thể làm tiếp nếu còn quyền. Với nhiệm vụ duyệt ghép cặp, chỉ tiêu cá nhân
  giới hạn số cặp được bắt đầu. `Cancelled` khóa hoàn toàn.
  Task Manager đổi tay được qua `PATCH /api/tasks/{id}` với `status` — `Cancelled` bấm tay
  y hệt nút Huỷ (mọi lượt giao đang chờ `Active` cũng chuyển `cancelled`; lượt đã `Completed`
  giữ nguyên dấu đã đạt quota). Trạng thái đợt thì
  **không bấm tay**: nó là hàm của task (`Open` chưa có nhiệm vụ nào, `InProgress` đang làm,
  `Completed` khi mọi nhiệm vụ xong).
- **Giao việc kiểm tra người nhận có làm được không**: cặp câu người khác đã thu, hay bản ghi do
  chính người đó thu, đều không tính là mục làm được.

## Tài khoản

- **Chỉ Admin tạo tài khoản.** Mật khẩu tạm 12 ký tự do hệ thống sinh (`TemporaryPassword`, bỏ các ký tự dễ đọc nhầm),
  trả về đúng một lần; database chỉ giữ bản băm. Người dùng tự đổi qua `PUT /api/me/password`.
- **Email lưu chữ thường**, đăng nhập không phân biệt hoa thường.
- **Không xoá tài khoản, chỉ khoá** — bản ghi, lượt duyệt và task đều trỏ tới người dùng.
- **Khoá, đổi vai và đổi mật khẩu có hiệu lực ngay.** `AccountStateValidator` đối chiếu token với database ở mỗi
  request, và trả 401 khi: tài khoản bị khoá; vai trong token khác vai trong database; hoặc **dấu mật khẩu** trong
  token không khớp mật khẩu hiện tại. Đánh đổi: thêm một truy vấn theo khoá chính cho mỗi request có token.
- **Dấu mật khẩu** (`PasswordStamp`, claim `pwd_stamp`) là 16 ký tự đầu của SHA-256 tính trên chuỗi bcrypt.
  Đổi hay cấp lại mật khẩu là bản băm đổi, dấu đổi theo, nên mọi token cấp trước đó bị từ chối — không cần thêm cột
  hay danh sách token bị thu hồi. Tự đổi mật khẩu thì API trả token mới để máy đang dùng không bị đăng xuất.
- **Đổi vai bị chặn khi người đó còn task chưa xong** — báo rõ mã task. Khoá thì không chặn, vì khoá là việc khẩn cấp;
  kết quả trả kèm danh sách task cần giao lại.
- Không tự khoá, không tự đổi vai của mình, và không bao giờ để mất Admin cuối cùng đang hoạt động.
- **Người đọc nào cũng có hồ sơ**, kể cả hồ sơ trống: `v_dashboard_summary` đếm số người đọc bằng số hồ sơ.
- **Hồ sơ có `region`** (`North`/`Central`/`South`, nullable) — vùng miền giọng nói, **độc lập với `province`**
  vì province là chữ tự do không gom nhóm được. Nhận trong đăng ký, `PUT /api/me/speaker-profile` và trả ở
  `GET`/chi tiết người dùng của Admin; **không backfill** từ province, hồ sơ cũ để trống.

## Nhật ký và thống kê

- `audit_log` chia mảnh theo tháng, do trigger `fn_audit` tự ghi. Backend đặt biến phiên
  `app.user_id` trước mỗi lần lưu (`AuditUserMiddleware` → `CodeSwitchLabelDbContext`), nên nhật ký
  biết ai làm gì mà tầng nghiệp vụ không phải viết thêm dòng nào.
- Bốn view `v_dashboard_summary`, `v_speaker_performance`, `v_reviewer_performance`,
  `v_rejection_reason_stats` đứng sau nhóm endpoint `/api/admin/statistics/*`.
  **Không tính lại các con số này trong C#** — số trên màn hình và số trong báo cáo SQL phải là một.

## Thử luồng chính

1. Đăng nhập `admin`, `POST /api/scripts/import`, chọn file JSON theo mẫu `docs/Requirement.txt`
   (hoặc file `.txt` mỗi cặp hai dòng kèm `Domain`; có `Llm` thì LLM sinh nghĩa từ, không có thì gán nhãn bằng luật).
   Kết quả trả mã mới dạng `s_211000000016`, trạng thái **PendingValidation**.
2. Đăng nhập `reviewer`, `POST /api/scripts/{id}/review` với `{ "action": "Accepted" }` → **Validated**.
3. Đăng nhập `manager`, tạo task thu âm chỉ tiêu 1, thêm cặp câu và giao cho `speaker`.
   `GET /api/speaker/tasks/{taskId}/scripts` trả gói câu cố định, `variants` của cặp còn trống.
4. `POST /api/recordings` hai lần (kèm `taskId`), `sentenceVariant` lần lượt là `CodeSwitching` và `PureVietnamese`.
5. Đăng nhập `reviewer`, `reviewer2`, mỗi người `POST /api/recordings/{id}/reviews` một lần.
   Lượt thứ hai (đủ 2 phiếu đạt) trả `isFinal = true` kèm trạng thái do trigger chốt;
   `reviewer3` chỉ cần khi hai phiếu đầu lệch nhau.
6. Khi cặp câu đủ hai bản đạt, task tự chuyển **Completed**. Nộp lại một biến thể thì bản cũ thành
   `rejected`, task về **InProgress** và mục câu mở lại `pending`.
7. Đăng nhập `admin`, `GET /api/admin/dashboard` để xem số tổng hợp.

## Chạy test backend

Từ thư mục gốc, chạy `docker info` để kiểm tra Docker đang hoạt động. Test tích hợp tạo PostgreSQL riêng bằng Testcontainers.

```bash
dotnet run --project backend/tests/CodeSwitchLabel.Tests/CodeSwitchLabel.Tests.csproj -c Release
```

Máy chưa cài ffmpeg thì bỏ qua nhóm test cần ffmpeg:

```bash
dotnet run --project backend/tests/CodeSwitchLabel.Tests/CodeSwitchLabel.Tests.csproj -c Release -- --filter-not-trait "Category=RequiresFfmpeg"
```

CI chạy trực tiếp dự án test xUnit v3 bằng `dotnet run`. Kiểm tra số test đã chạy trong phần tổng kết.

Xem nhật ký thao tác gần nhất:

```bash
docker exec csl-postgres psql -U csl -d codeswitchlabel -c "select changed_at, user_id, entity_type, entity_id, action from audit_log order by changed_at desc limit 10;"
```

## Cấu trúc

```
docs/
└── FA26SE303_CodeSwitchLabel.sql                LƯỢC ĐỒ — nguồn sự thật của database
backend/
├── src/
│   ├── CodeSwitchLabel.Api/           controller · Swagger · JWT · xử lý lỗi · nhật ký
│   ├── CodeSwitchLabel.Services/      quy tắc nghiệp vụ · DTO · seed
│   │   ├── Audio/                     gọi ffmpeg và ffprobe
│   │   ├── Reviews/                   bản sao luật duyệt để hiển thị và test
│   │   └── WorkTasks/                 luật trạng thái và tiến độ task
│   └── CodeSwitchLabel.Repositories/  entity · DbContext · truy vấn · kho file
└── tests/
    └── CodeSwitchLabel.Tests/
```

Phụ thuộc đi một chiều: **Api → Services → Repositories**.

## Quy ước

- **Không dùng EF migration.** Lược đồ nguồn sửa trong `docs/FA26SE303_CodeSwitchLabel.sql`; thêm migration SQL tương ứng để nâng cấp database đã chạy.
- **Không tự đặt `recording.status`.** Trigger chốt theo đa số; code chỉ ghi lượt duyệt rồi đọc lại.
- **Không gán trạng thái task ở ngoài `TaskStateMachine`**, trừ Huỷ.
- **Không sửa nội dung cặp câu khi đã có bản ghi âm**, và không đổi số từ tiếng Anh vì nó nằm trong mã câu.
- **Không xoá cứng `rejection_reason` và `script_error_reason`** — chỉ tắt `is_active`.
  **TEAM_016**: 4 mã từ chối bản ghi (`content_mismatch`, `background_noise`, `mispronunciation`, `other`);
  5 mã cũ cùng nhóm bị ẩn (`script_text_error`, `word_skipped_added`, `low_volume`, `clipping_distortion`, `excess_silence`);
  lịch sử được gộp về mã giữ lại qua `migrations/V10__four_rejection_reasons.sql`.
- **Không hard-code ngưỡng.** Mọi con số vào bảng `system_config`.
- **Không đo thời lượng trên file âm thanh gốc.** Chuyển sang WAV trước rồi mới đo.
- **Không dùng tên file client gửi lên làm đường dẫn.** Chỉ lấy phần đuôi.
- **Không truyền file âm thanh qua API.** Người nghe nhận link tạm, tải thẳng từ kho lưu trữ.
- **Không xoá tài khoản.** Chỉ khoá.

## Dataset và xuất dữ liệu

Chạy [V80](../migrations/V80__dataset_release_snapshot.sql) và [V81](../migrations/V81__dataset_pairs_by_speaker.sql) theo thứ tự trước khi nâng cấp API. V81 kiểm tra từng cặp theo cả mã câu và người đọc.
Khi phát hành, API lưu bản chụp nội dung câu, thông tin đợt và đường dẫn audio.
Với dataset đã phát hành hoặc lưu trữ trước V80, bản chụp dùng dữ liệu tại thời điểm nâng cấp.
URL tạm vẫn được cấp mới khi tải không kèm audio.

Khi phát hành, `fileFormat` lưu định dạng metadata ưu tiên (`Json` mặc định hoặc `Csv`). Gói ZIP luôn chứa cả `manifest.json` và `metadata.csv`. Tham số `includeAudio` quyết định có kèm tệp âm thanh hay chỉ có liên kết tạm.

Mỗi dataset và mỗi lần xuất ZIP giới hạn 1.000 bản ghi (500 cặp).
Dataset cũ vượt giới hạn tải qua `GET /api/datasets/{id}/download?part=1`, tăng dần số phần đến khi nhận 404. Mỗi phần chứa tối đa 500 cặp từ bản chụp lúc phát hành. Có thể tạo bản nháp rỗng khi không chọn
phạm vi, nhưng không thể phát hành bản nháp rỗng. Nếu đã chọn phạm vi mà không có bản
ghi đạt, API trả 422.

`dataset` và `dataset_recording` đã có đủ endpoint trong `DatasetsController` (tạo, tìm, chi tiết,
phát hành, lưu trữ, tải ZIP). Ngoài ra `POST /api/datasets/export` xuất ZIP trực tiếp, không cần tạo dataset:
chọn `recordingIds` (ưu tiên, chỉ đúng các bản đã chọn), hoặc `speakerIds`, hoặc `waveId`. ZIP chỉ gồm cặp
đã duyệt đủ cả cs+vi, mỗi cặp một thư mục `speaker_{id}_{ngày Bangkok}` với `text/{scriptId}.json` và
`audio/{scriptId}-cs.wav`, `audio/{scriptId}-vi.wav`.

`DatasetServiceTests` đã ghim ba luật dễ sai ở tầng service: chỉ nhận bản ĐÃ duyệt đạt, phát hành cần đủ
hai bản của cặp câu, tải ZIP chỉ sau khi phát hành. `SpeakerExportTests` phủ thêm export theo `recordingIds`.
Phần còn dở: chưa có test nào gọi **qua HTTP** vào `DatasetsController` — test hiện gọi thẳng service.

`docs/demo-test-api.html` là trang tĩnh, tự viết tay theo lần chạy của `03-demo-scenario` — **không
có script nào sinh ra nó**. Nên khi kịch bản demo đổi (mã câu, mã bản ghi, mã lỗi), phần bảng bên
trong vẫn là số của lần chạy cũ; muốn đúng thì sửa tay.

Giới hạn đã biết:

- **`review.rounds_required` đọc động từ `system_config`** và trigger `trg_review_majority` cũng
  đọc từ đó, nên hai bên không thể lệch nhau. `ReviewRules.DefaultRoundsRequired = 3` chỉ là mặc định
  khi chưa cấu hình; nếu đổi tham số thì mọi chỗ đang giả định "3 = ba người" phải rà lại.
- **Ngưỡng thời lượng bản ghi (1–30 giây) là đề xuất của nhóm backend**, chưa có trong file lược đồ
  chung và chưa được giảng viên duyệt. Lược đồ có sẵn hai tham số khoảng lặng đầu/cuối nhưng
  **hệ thống chưa đo được khoảng lặng**.
- **Import `.txt` không có LLM dùng heuristic.** Backend gán nhãn bằng luật và lấy nghĩa từ bằng các
  từ chung của hai câu (có thể nhiều từ, `email` → `thư điện tử`); đoạn không đối chiếu được lấy theo
  vị trí, hết từ thì để trống cho người duyệt điền. Có LLM thì dùng LLM; LLM lỗi hoặc trả kết quả
  không đọc được thì lùi về luật, chỉ cặp mà luật cũng lỗi mới bị bỏ qua, không rollback cả file.
- **Export ZIP chỉ gồm cặp đã duyệt đủ cả cs và vi.** Chọn `recordingIds` thiếu một bản của cặp thì cặp đó bị bỏ;
  không còn cặp nào thì trả `422 export_no_approved_pairs`.
- **Reviewer xem được danh sách bản ghi trong task của mình** qua
  `GET /api/reviewer/tasks/{id}/recordings` (có phân trang, có bỏ bản đã tự duyệt).
- **Không còn tính năng "bỏ qua" câu.** Thấy câu có vấn đề thì dùng Review Text để sửa hoặc từ chối.
  Một lượt từ chối là câu bị loại với mọi người — chưa có bước xác nhận của Admin.
- **Bảng tổng hợp theo người nhận gom trong bộ nhớ**; nhiều task đang chạy thì nên chuyển xuống `GROUP BY`.
- **Chưa bắt đổi mật khẩu tạm** ở lần đăng nhập đầu; lược đồ không có cột đánh dấu mật khẩu tạm.
- **Số người đọc trên dashboard lệch** vì `v_dashboard_summary` đếm theo số hồ sơ: người đọc đã đổi sang vai khác
  vẫn được đếm (hồ sơ được giữ lại vì gắn với bản ghi cũ). Tài khoản bị khoá cũng được đếm, cả người đọc lẫn người duyệt.

## Chẩn đoán ASR dành cho Admin

Gọi `GET /api/admin/asr/diagnostics` với token Admin sau khi chạy một lượt duyệt AI.
Thao tác chỉ đọc, không gửi audio hay gọi nhà cung cấp.

- `primary` và `fallback` cho biết host, model, tình trạng có khóa (`keyPresent`) và lỗi cấu hình (`configurationIssue`). Có khóa không đảm bảo khóa còn hiệu lực.
- `recent` chứa tối đa 20 lượt vừa kết thúc trên tiến trình API hiện tại, mới nhất trước, mất khi khởi động lại. Mỗi bản sao API có lịch sử riêng.
- Với `workflow=review`, nếu `route=fallback`, xem `fallbackReason` để biết lý do bỏ qua hoặc thất bại ở đường chính. Ví dụ `http_401` là lỗi xác thực, `http_402` liên quan thanh toán, `asr_rate_limited` là giới hạn tần suất hoặc đang chờ thử lại. Với `asr_not_configured`, kiểm tra `primary.configurationIssue`.
- `failure` trống nghĩa là lượt phiên âm thành công. Nếu cả hai đường lỗi, trường này ghi lỗi của đường lui. Video nguồn (`source_video`) chỉ dùng đường chính.
