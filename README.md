# CodeSwitchLabel

Nền tảng web thu thập và kiểm soát chất lượng dữ liệu tiếng nói Việt–Anh code-switching.
Đồ án tốt nghiệp **FA26SE303**.

> Speakers record Vietnamese and code-switched versions of each script. Reviewers assess each recording independently. Two matching votes settle a decision, so only split votes need a third review.

[Frontend](FRONTEND/README.md) · [Backend](backend/README.md) · [Tích hợp API](docs/FE-INTEGRATION.md) · [Điều phối task](docs/task-coordination-api.md) · [Kiểm thử E2E](backend/tests/e2e/README.md) · [Triển khai](deploy/README.md)

## Chọn tài liệu theo công việc

| Công việc | Bắt đầu ở đâu | Cách kiểm tra |
| --- | --- | --- |
| Chạy ứng dụng trên máy cá nhân | [Backend](backend/README.md) và [Frontend](FRONTEND/README.md) | Mở Swagger, gọi GET /ready rồi đăng nhập từ SPA. |
| Tìm API cho một màn hình | [Danh mục theo nghiệp vụ](docs/api-index.md) và [quy ước tích hợp](docs/FE-INTEGRATION.md) | Đối chiếu vai trò, tham số và kiểu dữ liệu với Swagger của máy chủ đang dùng. |
| Điều chỉnh lịch hoặc giao bù | [Điều phối nhiệm vụ](docs/task-coordination-api.md) | Đọc lại tiến độ của nhiệm vụ gốc và kiểm tra ID nhiệm vụ con. |
| Thay đổi dữ liệu hoặc phát hành | [Sơ đồ dữ liệu](docs/logical-erd.md) và [triển khai](deploy/README.md) | Kiểm tra phiên bản lược đồ, sau đó chạy [kiểm thử đầu–cuối](backend/tests/e2e/README.md) trên môi trường thử nghiệm. |

## Tính năng theo vai (Features by role)

| Vai | Việc chính |
|---|---|
| **Speaker** | Review Text (duyệt/sửa câu trước khi thu), Record Speech (thu 2 bản cs + vi, nghe lại/thu lại), Contribute Text (đóng góp câu mới), theo dõi tiến độ/lịch sử |
| **Reviewer** | Nhận task duyệt, nghe và duyệt/từ chối bản ghi (bắt buộc lý do khi từ chối), duyệt câu văn bản trong lô được giao, theo dõi target/deadline/tiến độ |
| **Task Manager** | Tạo/giao task Speaker & Reviewer (một task giao cho **nhiều người**), chia lô câu văn bản, đặt target & deadline, theo dõi tiến độ |
| **Admin** | Import kho câu (`.txt`; API vẫn nhận JSON), quản lý kho câu & **chủ đề động**, quản lý user & vai, quản lý recordings & dataset (xem/lọc/download, xuất ZIP theo bản ghi/Speaker/đợt), dashboard & thống kê, cấu hình hệ thống, chạy **máy duyệt** khi bật |

Luồng dữ liệu cốt lõi:

```
Câu chờ duyệt nội dung → Reviewer duyệt trong lô được giao hoặc hàng đợi chung
  → validated → Task Manager phân gói câu cố định cho từng Speaker
  → Speaker thu hai bản cs và vi cho mỗi cặp trong gói
  → mỗi bản duyệt mù tối đa 3 lượt → chốt ngay khi một bên đủ 2 phiếu → approved | rejected
  → lý do nhóm "content" kéo cặp câu về hàng đợi duyệt văn bản
  → cả cs và vi đạt → cặp câu XONG
```

### Ba nút xử lý một bản ghi

| Nút | Endpoint | Tác dụng |
|---|---|---|
| **Chấp nhận** | `POST /api/recordings/{id}/reviews` | Thông qua cả văn bản và audio |
| **Chỉ xóa audio** | `POST /api/recordings/{id}/reject-audio` | Loại bản ghi lỗi, giữ câu để Speaker thu lại theo phân công |
| **Xóa hoàn toàn** | `POST /api/recordings/{id}/discard-pair` | Loại cả câu lẫn audio khỏi kho (xoá mềm: `script.status = deactivated`) |

Lý do loại **không** ghi vào bảng `review`: hai nút này là quyết định dứt điểm, không
phải phiếu bầu — ghi vào đó sẽ làm lệch bộ đếm 3 lượt. Lưu vào `recording.discard_note`.

## Kiến trúc (Architecture)

```
FRONTEND (React SPA, Vercel)
   │ HTTPS /api
   ▼
Caddy (TLS Let's Encrypt, prod) → API (ASP.NET Core, :5053 dev / :8080 container)
   │                                ├─→ PostgreSQL 16 (lược đồ docs/FA26SE303_CodeSwitchLabel.sql)
   │                                ├─→ MinIO/S3 (file WAV) + ffmpeg (chuẩn hoá & QC)
   │                                ├─→ ASR self-host (timestamp từng từ cho video nguồn; tuỳ chọn máy duyệt bản ghi khi hai phiếu đầu lệch nhau)
   │                                └─→ LLM OpenAI-compatible (tuỳ chọn: gán nhãn/alignment segment video, sinh nghĩa từ khi nhập .txt; không có thì gán nhãn bằng luật)
```

Phụ thuộc backend đi một chiều: **Api → Services → Repositories**.

### Bản đồ repo (Repo map)

```
FA26SE303_CodeSwitchLabel/
├── docker-compose.yml            # dev: postgres + minio (+ api profile cho FE)
├── docker-compose.local.yml      # bản đè image MinIO, dùng cho e2e 03 (tắt bật lại hệ thống) — chỉ có trên máy cá nhân, .gitignore loại ra
├── backend/
│   ├── CodeSwitchLabel.sln
│   ├── Dockerfile                # build SDK 10 + runtime aspnet 10 + ffmpeg
│   ├── README.md                 # tài liệu backend chi tiết (tiếng Việt)
│   ├── src/CodeSwitchLabel.Api/          # Program.cs, Controllers/*, appsettings*.json
│   ├── src/CodeSwitchLabel.Services/     # nghiệp vụ, DTO, Audio, Reviews, WorkTasks, Seeding, Labeling (LLM)
│   ├── src/CodeSwitchLabel.Repositories/ # entity, DbContext, Storage/S3
│   └── tests/
│       ├── CodeSwitchLabel.Tests/ # xunit.v3 unit + integration (Testcontainers): Api/, Integration/, Infrastructure/, Services/
│       └── e2e/*.e2e.mjs          # 01-core, 02-users, 03-demo, 04-import-task-record, 05-proposals (+ README)
├── FRONTEND/                     # Vite SPA (React 19), deploy Vercel
│   ├── src/ App.jsx, main.jsx, routes/, pages/*, components/*, services/*, hooks/*, lib/*, utils/*
│   └── README.md
├── docs/
│   ├── FA26SE303_CodeSwitchLabel.sql       # LƯỢC ĐỒ — nguồn sự thật duy nhất, không dùng EF migration
│   ├── FE-INTEGRATION.md         # hợp đồng API cho frontend
│   ├── Requirement.txt           # yêu cầu 4 actor + mẫu input_text.json
│   ├── diagrams/                 # sơ đồ kiến trúc, ERD, trạng thái, luồng nghiệp vụ (Mermaid)
│   └── demo-test-api.html
├── migrations/                   # Nâng cấp database hiện có theo thứ tự phiên bản
├── deploy/                       # prod: docker-compose.prod.yml, Caddyfile, deploy.sh, .env.example, README.md
├── demo/                         # input_text_demo.json + wav/m4a mẫu + test-them/; demo-live-import.json (7 câu, 3 câu lỗi cố ý) do kịch bản demo tự sinh, .gitignore loại ra
└── .github/workflows/            # backend.yml (CI), deploy.yml (triển khai)
```

Tài liệu chi tiết:

- Backend: [`backend/README.md`](backend/README.md) — vòng đời, luật duyệt tối đa 3 phiếu, giao việc, tài khoản, lệnh hay dùng
- Deploy prod (Azure + Caddy + HTTPS): [`deploy/README.md`](deploy/README.md)
- Kiểm thử đầu–cuối: [`backend/tests/e2e/README.md`](backend/tests/e2e/README.md)
- Hợp đồng API cho FE: [`docs/FE-INTEGRATION.md`](docs/FE-INTEGRATION.md)
- ERD logic của cơ sở dữ liệu: [`docs/logical-erd.md`](docs/logical-erd.md), [sơ đồ Mermaid rút gọn](docs/diagrams/Logical%20ERD.mmd) và [đặc tả sơ đồ](docs/logical-erd.spec.json)

## Tech stack

| Lớp | Công nghệ |
|---|---|
| Backend | .NET 10 LTS (`net10.0`), ASP.NET Core Web API, EF Core + Npgsql, JWT Bearer, Swashbuckle, BCrypt.Net-Next, AWSSDK.S3 |
| DB / Storage | PostgreSQL 16-alpine (schema SQL thuần, không migration), MinIO (S3-compatible), ffmpeg/ffprobe (chuẩn hoá WAV 16 kHz mono + QC) |
| Infra | Docker + Docker Compose, Caddy 2 (auto HTTPS), Azure (trial), GitHub Actions |
| Frontend | React 19 + Vite 8, react-router-dom 7, TanStack Query 5, axios, TailwindCSS 4 + shadcn, lucide-react, sonner, wavesurfer.js, formik + yup, Vercel |
| Test | xunit.v3 + Moq + Testcontainers.PostgreSql + coverlet, E2E Node 18+ (`fetch`/`FormData`, không cần cài gói) |
| AI (tuỳ chọn) | LLM OpenAI-compatible (`/chat/completions`) để gán nhãn `[vi]`/`[en]`, alignment từ-với-nghĩa cho segment video và sinh nghĩa từ khi nhập `.txt`; ASR Whisper self-host (`/v1/audio/transcriptions`) cung cấp timestamp từng từ cho video và có thể làm máy duyệt bản ghi (WER) |

**API quản lý LLM** chỉ dành cho Admin. Dùng `GET /api/llm/configs` để đọc cấu hình và `PUT /api/llm/configs` để lưu toàn bộ `{ version, items }` theo thứ tự ưu tiên trong từng nhóm. Bỏ qua `apiKey` để giữ khóa đã lưu, gửi chuỗi rỗng để xóa. Dùng `POST /api/llm/models` và `POST /api/llm/test` với một cấu hình, `POST /api/llm/test-all` với mảng cấu hình và `GET /api/llm/usage` để xem hạn mức.

Với DB đã có dữ liệu, chỉ chạy các migration còn thiếu theo thứ tự phiên bản trước khi cập nhật API. Từ V73, thứ tự là [V74](migrations/V74__llm_configurations.sql) → [V75](migrations/V75__recording_schedule.sql) → [V76](migrations/V76__llm_label_retry.sql) → [V77](migrations/V77__task_coordination.sql) → [V78](migrations/V78__report_review.sql) → [V79](migrations/V79__recording_review_pair_quotas.sql) → [V80](migrations/V80__dataset_release_snapshot.sql) → [V81](migrations/V81__dataset_pairs_by_speaker.sql) → [V82](migrations/V82__background_jobs_and_interactive_indexes.sql) → [V83](migrations/V83__recording_pair_index.sql) → [V84](migrations/V84__script_lookup.sql) → [V85](migrations/V85__interactive_lookups.sql). Chạy mỗi migration trong một giao dịch. DB mới dùng [schema đầy đủ](docs/FA26SE303_CodeSwitchLabel.sql), đã bao gồm V85. Xem [quy trình nâng cấp, kiểm tra và khôi phục](docs/database-v82.md).

- Trước lần lưu đầu tiên, API dùng cấu hình môi trường. Lần lưu đầu tiên chuyển cả hai nhóm sang PostgreSQL, kể cả khi danh sách trống. Thay đổi có hiệu lực từ tác vụ mới.
- Khi `LLM_ENCRYPTION_KEY` trống, API dùng HKDF-SHA256 để dẫn xuất khóa mã hóa từ `Jwt:Key`. Giữ cùng khóa ký trên mọi instance. Đổi hoặc mất khóa ký sẽ khiến các API key lưu theo cách này cần được nhập lại.
- Để tách riêng khóa mã hóa, tạo `LLM_ENCRYPTION_KEY` một lần bằng `openssl rand -base64 32` và đặt trong môi trường của API. Lưu lại danh sách cấu hình LLM khi khóa ký cũ còn hiệu lực để chuyển sang khóa riêng. Sao lưu khóa riêng để giải mã sau khi phục hồi DB.
- Nếu mất khóa mã hóa, Admin vẫn đọc được thông tin cấu hình. Khôi phục khóa cũ hoặc nhập lại, xóa (chuỗi rỗng) hay loại bỏ từng cấu hình có khóa không giải mã được trước khi lưu. Khóa mới không giải mã được dữ liệu cũ.
- Nhập endpoint HTTPS gốc, kể cả khi dùng biến môi trường. Chỉ thêm host nội bộ tin cậy vào `LLM_INTERNAL_HOSTS` (tên host cách nhau bằng dấu phẩy, không kèm port). Các host này có thể dùng HTTP. API không theo redirect.
- Chọn model hỗ trợ Chat Completions. Với [OpenCode Zen](https://opencode.ai/docs/console/models/), kiểm tra đường dẫn của model trước khi chọn. Test gửi yêu cầu thật, có thể tính phí. Mỗi instance lưu tối đa 4096 mục trong bộ nhớ cho kết quả test, lỗi và hạn mức. Mục không được truy cập trong 24 giờ sẽ hết hạn.

Video nguồn và gán nhãn script tự động dùng model `Llm` để gợi ý nhãn và model `LlmCrossCheck` để kiểm tra chéo sau bước áp dụng luật. Trong Docker Compose, khai báo `LLM_CROSS_CHECK_ENDPOINT`, `LLM_CROSS_CHECK_MODEL`, `LLM_CROSS_CHECK_API_KEY` (nếu cần) và `LLM_CROSS_CHECK_TIMEOUT_SECONDS` (mặc định 60). Endpoint là URL gốc của API OpenAI-compatible. LLM trả nhãn và alignment trong cùng một phản hồi. Lượt Đối chiếu nhận cả hai để kiểm tra. Trong danh sách Đối chiếu, hệ thống ưu tiên model khác với model đã gán nhãn từng câu, giữ thứ tự cấu hình trong mỗi nhóm. Nếu các model khác không trả kết quả hợp lệ, hệ thống có thể dùng lại cùng model và cùng khóa. Nếu chưa cấu hình Đối chiếu riêng, hệ thống gọi lại mô hình gán nhãn cho bước kiểm tra. Nếu nhãn hoặc nghĩa trong alignment khác nhau, mô hình gán nhãn nhận cả hai phương án để sửa một lần. Hệ thống đối chiếu lại bản sửa và chuyển cho người duyệt nếu vẫn chưa thống nhất. Nếu nhãn cần kiểm tra thủ công, video nguồn có cờ `labelNeedsReview` và API chi tiết script trả cảnh báo trong `semanticWarning`.

Quản trị viên gọi `POST /api/scripts/audit-labels?page=1` để rà soát từng nhóm 6 câu. Chỉ câu `Validated` có lượt duyệt `Accepted` hoặc `Edited` được gửi đến mô hình Đối chiếu. Mỗi lượt dùng hạn mức API. API trả về các khác biệt và trạng thái kiểm tra từng câu, không sửa nhãn hoặc lịch sử duyệt.

Quy ước API: JSON `camelCase` (trừ `alignment` giữ `snake_case`), enum dạng string, thời gian UTC ISO8601, phân trang `?page&pageSize` (max 100) kèm sắp xếp `?sort=<cột>&dir=asc|desc` (bỏ `sort` là thứ tự mặc định của endpoint, sai tên cột cũng vậy), `204` = hết việc, lỗi nghiệp vụ trả `code + title + traceId`.

## Chạy nhanh (Quickstart)

### Yêu cầu

| Thứ | Kiểm tra |
|---|---|
| .NET SDK **10.0** | `dotnet --version` |
| Docker Desktop đang chạy | `docker info` |
| ffmpeg trong PATH | `ffmpeg -version` |
| Node 20.19+ (20.x), 22.13+ (22.x), hoặc 24+ cho frontend. Node 18+ cho E2E. | `node --version` |

```bash
winget install --id Microsoft.DotNet.SDK.10 -e
winget install --id Gyan.FFmpeg -e   # xong mở terminal mới
```

### 1) Backend dev (khuyên dùng khi sửa API)

```bash
docker compose up -d postgres minio
dotnet run --project backend/src/CodeSwitchLabel.Api
```

- API + Swagger: **http://localhost:5053**
- MinIO console: **http://localhost:9090** (không phải 9001 — Windows giữ cổng 9001)

### 2) Full stack bằng Docker (dành cho đội frontend — không cần .NET/ffmpeg)

```bash
docker compose --profile api up -d --build
docker compose --profile api down
```

Nếu YouTube yêu cầu đăng nhập khi nhập video, lưu cookie định dạng Netscape vào
`deploy/secrets/youtube-cookies.txt` theo [hướng dẫn xuất cookie](deploy/README.md#tải-video-youtube-khi-máy-chủ-bị-chặn-tuỳ-chọn).
Chạy `docker compose --profile api up -d --no-deps api` rồi bấm **Thử lại** cho video bị lỗi.

API vẫn ở **http://localhost:5053** nên frontend không phải đổi cấu hình.

Xoá sạch và dựng lại lược đồ từ `docs/FA26SE303_CodeSwitchLabel.sql`:

```bash
docker compose down -v; docker compose up -d postgres minio
```

Database local đang có sẵn lược đồ mới nhất (Postgres chạy file .sql lúc tạo volume rỗng), nên **máy dev không cần chạy migration tay**. File trong `migrations/` là để **máy deploy** nâng cấp database đang chạy; `deploy/deploy.sh` tự chạy mọi file chưa có trong sổ `schema_migration`.

### 3) Frontend

```bash
cd FRONTEND
cp .env.example .env.local   # sửa VITE_API_BASE_URL=http://localhost:5053
npm ci
npm run dev      # Vite, /api được proxy sang backend để tránh CORS
npm run build
npm run preview  # dùng URL lúc build, không dùng proxy dev
npm run lint
```

Chi tiết: [`FRONTEND/README.md`](FRONTEND/README.md).

## Tài khoản demo & luồng thử

Mật khẩu dev ở `backend/src/CodeSwitchLabel.Api/appsettings.Development.json` (`Seed:DefaultPassword`). Đăng nhập `POST /api/auth/login` → copy `accessToken` → Swagger bấm **Authorize** → dán vào (không gõ `Bearer`).

| Tài khoản | Vai | user_id khi seed từ đầu |
|---|---|---|
| `admin@codeswitchlabel.local` | Admin | 1 |
| `manager@codeswitchlabel.local` | Task Manager | 2 |
| `reviewer@codeswitchlabel.local` | Reviewer | 3 |
| `reviewer2@codeswitchlabel.local` | Reviewer | 4 |
| `reviewer3@codeswitchlabel.local` | Reviewer | 5 |
| `speaker1@codeswitchlabel.local` | Speaker | 6 |
| `speaker2@codeswitchlabel.local` | Speaker | 7 |

Cần 3 reviewer vì **mỗi bản ghi cần tối đa 3 lượt duyệt của 3 người khác nhau** — chốt ngay khi một bên đủ 2 phiếu, nên lượt thứ ba chỉ cần khi hai phiếu đầu lệch nhau. Khi bật máy duyệt (`ai_review.enabled` + cấu hình `Asr:*`), máy làm **phiếu thứ ba** thay cho `reviewer3`. Để tiến trình nền tự xử lý hàng đợi, bật thêm `ai_review.auto_enabled`. Xem [hướng dẫn tích hợp](docs/FE-INTEGRATION.md).

Luồng chính (7 bước):

1. `admin`: `POST /api/scripts/import` file JSON theo mẫu `docs/Requirement.txt` (hoặc file `.txt` mỗi cặp hai dòng kèm trường `Domain`; có `Llm` thì LLM sinh nghĩa từ, không có thì gán nhãn bằng luật) → mã mới dạng `s_211000000016`, trạng thái `PendingValidation`
2. `reviewer`: `POST /api/scripts/{id}/review` `{ "action": "Accepted" }` → `Validated`
3. `GET /api/speaker/scripts/next` → cặp câu kèm cả 2 biến thể
4. `POST /api/recordings` 2 lần (`CodeSwitching` rồi `PureVietnamese`)
5. `reviewer`, `reviewer2` mỗi người `POST /api/recordings/{id}/reviews` 1 lần — lượt thứ 2 (đủ 2 phiếu đạt) trả `isFinal = true` và chốt luôn; `reviewer3` (hoặc máy, nếu bật) chỉ cần khi hai phiếu đầu lệch nhau
6. `manager`: tạo task thu âm target 1, tự lấp mục, giao cho `speaker2` → đủ 2 bản đạt thì task tự `Completed`
7. `admin`: `GET /api/admin/dashboard` xem tổng hợp

## Khái niệm cốt lõi (Core concepts)

- **Một `script` là một CẶP CÂU**: `cs_content` (giữ nhãn `[vi]/[en]`) + `vi_content` + `alignment` JSON (`scan → quét`).
- **Duyệt văn bản** dùng `script_queue` theo thứ tự `enqueued_at`. **Ghi âm** dùng `task_script` để xác định câu của từng Speaker trong task.
  - **Giữ chỗ bằng `fn_queue_claim_next`** — đọc hàng và ghi chủ nằm trong cùng một transaction, dùng `FOR UPDATE SKIP LOCKED` để hai người không cùng giữ một hàng. Task thu âm giao thẳng qua `task_script` nên nhiều Speaker vẫn nhận cùng câu, mỗi người một dòng.
  - Claim có hạn (`queue.claim_ttl_minutes`, mặc định 30). Người mở câu rồi đóng tab không giữ câu vĩnh viễn.
- **Duyệt văn bản chỉ MỘT lượt mỗi vòng.** Câu đã chia lô (`text_review.batch_size`, mặc định 100 câu/người) thì chỉ người nhận lô đó được duyệt; câu còn trong hàng đợi chung thì Reviewer đủ chủ đề nào cũng duyệt được. Câu bị đa số từ chối bản ghi vì lý do nội dung quay về chờ duyệt là một **vòng mới**: lượt duyệt cũ không còn tính và câu duyệt lại được.
- **Mã câu có nghĩa** do DB sinh (`fn_generate_script_id`): `s_211000000001` = 3 chữ số nghĩa (số từ EN + chữ số chủ đề 1–9 lấy từ bảng `domain` + quan hệ Anh–Việt) + 9 chữ số thứ tự. Trigger database kiểm tra mã khớp số từ, chữ số chủ đề và quan hệ, nên không ghi được mã sai ý nghĩa kể cả bằng SQL tay. ID cũ 9 chữ số (`s_211000001`) vẫn hợp lệ; frontend coi ID là chuỗi mờ, đừng cắt theo độ dài.
- **Mỗi cặp cần 2 bản ghi âm cho mỗi Speaker**: `r_cs_…_u<speakerId>` + `r_vi_…_u<speakerId>` (`_tN` khi thu lại). Nhiều Speaker được đọc cùng một cặp; mỗi người chỉ có tối đa một bản `pending_review`/`approved` cho mỗi cặp + biến thể (`uq_recording_active_variant`), bản của người khác không chặn.
- **Duyệt mù tối đa 3 lượt của 3 người khác nhau, chốt ngay khi một bên đủ 2 phiếu** bởi trigger `trg_review_majority`. Lượt thứ ba chỉ cần khi hai phiếu đầu lệch nhau; hoà ở số vòng chẵn thì tính là trượt. Từ chối bắt buộc ≥1 lý do; lý do nhóm `content` kéo cặp câu về `pending_validation`. **Trạng thái do DATABASE chốt, code chỉ ghi lượt rồi đọc lại.** Auto-QC chỉ chạy lúc nộp bản ghi. Trong vòng duyệt, máy chỉ tham gia khi bật `ai_review.enabled`: lúc đó máy là **phiếu thứ ba** nếu hai phiếu đầu lệch nhau, không phải lượt kiểm tra luôn chạy.
- **Đề xuất câu** áp dụng cho câu đã duyệt nội dung và chưa có bản ghi. Speaker có thể báo lỗi hoặc gửi bản sửa. Mỗi câu chỉ có một đề xuất đang chờ. Trong thời gian đó, hệ thống chặn nộp bản ghi để tránh thu nội dung cũ.
- **Task**: `InProgress → Completed (+Cancelled)`, tự tính lại từ số liệu thật. Task thu âm đếm theo cặp (cả cs+vi đạt mới tính), task duyệt đếm theo bản ghi. Khi tạo cặp Recording + Review, bản ghi **chờ duyệt** chỉ vào hàng chờ Review được liên kết với task Recording đó (kể cả task đã đủ chỉ tiêu). Task cũ chưa liên kết vẫn dùng định tuyến theo đợt.
- **Một task giao cho NHIỀU người.** `task.target_qty` là chỉ tiêu của **cả nhóm**, không nhân theo số người; mỗi lượt giao giữ **quota riêng** trong `task_assignment.target_qty`, tổng quota bằng đúng chỉ tiêu task. Giao không kèm quota thì backend chia phần nguyên + dư (100 cho 3 người = 34/33/33); sửa cả bảng phân công bằng `PUT /api/tasks/{id}/assignments`. Mỗi người thấy **tiến độ của chính mình** (`myProgress`, tính trên quota của mình) lẫn của cả nhóm (`teamProgress`). Ràng buộc còn lại: cùng một người không được nhận trùng một task.
- **Lượt giao tự chuyển `Completed` khi đạt quota riêng** (V17): `done >= task_assignment.target_qty` → `Completed`, tụt xuống dưới (bản ghi bị từ chối, nâng chỉ tiêu) → `Active`. `Completed` **vẫn là người nhận** — không khoá việc, mọi truy vấn "còn trong task" tính cả `Active` lẫn `Completed`; chỉ `Reassigned`/`Cancelled` mới rời task.
- **Có thể giao người nhận ngay khi tạo task** bằng `assigneeUserIds` trong `POST /api/tasks`. Với task thu âm, backend lấy các cặp câu `Validated` theo chủ đề mà từng Speaker chưa có bản chờ duyệt/đạt, tối đa quota; kho ít hơn chỉ tiêu thì vẫn tạo task, mỗi người nhận tối đa số câu còn thu được. Nhiều Speaker có thể nhận cùng một cặp (mỗi người một dòng `task_script` và một bản ghi riêng); một Speaker không nhận trùng cặp trong cùng task. Task duyệt chỉ tạo phân công Reviewer.
- **Chỉ tiêu trên trang chủ Speaker là của riêng người đọc.** `target` của `GET /api/speaker/rounds/current` và `targetQty` trong bảng xếp hạng là tổng quota các lượt giao trong đợt, **không phải** `wave.target_qty`; số đã nộp vẫn là số thật và có thể vượt mốc.
- **Chỉ tiêu tụt thì task tự mở lại.** Bản ghi bị từ chối → mục câu lùi `Completed → Pending`, mục duyệt `Reviewed → Skipped`; `TaskStateMachine` tính lại và kéo task rời `Completed`. Trước đây chỉ tiêu không bao giờ tụt nên task treo ở "Hoàn thành" dù người nhận chưa làm đủ.
- **Thay đổi schema** cần cập nhật [SQL khởi tạo](docs/FA26SE303_CodeSwitchLabel.sql), ánh xạ EF Core trong `CodeSwitchLabelDbContext` và thêm [migration SQL](migrations/) cho DB hiện có. Dự án không dùng EF migrations.

## Cấu hình (Configuration)

| File | Dùng cho |
|---|---|
| `backend/src/CodeSwitchLabel.Api/appsettings.json` + `appsettings.Development.json` | connection string, JWT (480 phút dev), CORS (5173, 3000), `Seed:DefaultPassword` |
| `Llm` (cùng file appsettings hoặc biến môi trường `Llm__*`) | `Endpoint`, `ApiKey`, `Model`, `TimeoutSeconds` cho bước gán nhãn `.txt`; để trống `Endpoint`/`Model` thì API vẫn chạy và import `.txt` chuyển sang gán nhãn bằng luật |
| `FRONTEND/.env.example` → `.env.local` | `VITE_API_BASE_URL` |
| `deploy/.env.example` → `deploy/.env` | `API_DOMAIN`, `FILES_DOMAIN`, `CADDYFILE`, `FE_ORIGIN`, `FE_ORIGIN_PREVIEW`, `FE_ORIGIN_LOCAL`, `POSTGRES_PASSWORD`, `MINIO_*`, `JWT_KEY` (base64 48), `JWT_EXPIRY_MINUTES`, `SWAGGER_ENABLED`, `SEED_PASSWORD`, `LLM_*` (tuỳ chọn), `ASR_*` (tuỳ chọn) |

Lưu ý `ObjectStorage:ServiceUrl` (API gọi MinIO trong mạng Docker, `http://minio:9000`) vs `PublicUrl` (trình duyệt mở, `http://localhost:9000` dev / `https://files.*` prod) — link nghe tạm 15 phút phải ký đúng địa chỉ trình duyệt dùng.

## Kiểm thử (Testing)

| Loại | Lệnh |
|---|---|
| Backend unit + integration | `dotnet run --project backend/tests/CodeSwitchLabel.Tests/CodeSwitchLabel.Tests.csproj -c Release` (lệnh CI, cần Docker cho Testcontainers) |
| Bỏ qua nhóm cần ffmpeg | thêm `-- --filter-not-trait "Category=RequiresFfmpeg"` vào lệnh trên |
| E2E (cần hệ thống chạy + DB mới) | `docker compose --profile api down -v; docker compose --profile api up -d --build` rồi `node backend/tests/e2e/01-core-flows.e2e.mjs`, `node backend/tests/e2e/02-users.e2e.mjs`, `node backend/tests/e2e/03-demo-scenario.e2e.mjs`, `node backend/tests/e2e/04-import-task-record.e2e.mjs`, `node backend/tests/e2e/05-proposals.e2e.mjs` (mặc định `BASE=http://localhost:5053`; riêng bộ 04 và 05 tự sinh dữ liệu riêng nên chạy lại không cần dựng lại DB) |
| Nghiệm thu prod | `PASSWORD='<SEED_PASSWORD>' BASE=https://api.<domain> node backend/tests/e2e/01-core-flows.e2e.mjs` |

File mẫu cho test nằm ở `demo/`: `input_text_demo.json`, `*.wav/*.m4a`, `test-them/` (JSON lỗi, file rỗng/giả, bản 35s).

Nhật ký thao tác gần nhất:

```bash
docker exec csl-postgres psql -U csl -d codeswitchlabel -c "select changed_at, user_id, entity_type, entity_id, action from audit_log order by changed_at desc limit 10;"
```

## API

- [Danh mục API](docs/api-index.md) liệt kê từng thao tác theo nhóm Swagger, kèm quyền, tham số truy vấn và định dạng thân yêu cầu.
- [Hướng dẫn tích hợp](docs/FE-INTEGRATION.md) mô tả đăng nhập, định dạng lỗi và luồng thu âm, duyệt, giao việc.
- [Swagger cục bộ](http://localhost:5053) hiển thị hợp đồng của bản đang chạy khi bật Swagger. Xem [cách cập nhật danh mục](backend/README.md#duy-trì-hợp-đồng-api) sau khi sửa [controller](backend/src/CodeSwitchLabel.Api/Controllers).

## Deploy

Xem [`deploy/README.md`](deploy/README.md): Docker prod + Caddy tự xin Let's Encrypt, chế độ 2-domain vs 1-host (Azure free domain), checklist nghiệm thu bằng E2E và lưu ý credit Azure trial (~3 tháng với máy B2s).

Push code backend lên `main` thì workflow `.github/workflows/deploy.yml` tự chạy `deploy/deploy.sh` trên máy chủ (chỉ chạy sau khi CI build + test xanh). Lệnh dưới đây là **đường chạy tay**, dùng khi workflow hỏng hoặc deploy thử:

```bash
docker compose -f deploy/docker-compose.prod.yml --env-file deploy/.env up -d --build
docker compose -f deploy/docker-compose.prod.yml logs -f api
```

## Giới hạn đã biết (Known limitations)

- **Mặc định ba lượt duyệt là của người**, chốt ngay khi một bên đủ đa số (2/3). Khi bật **máy duyệt** (`ai_review.enabled` + `Asr:*`), máy làm **phiếu thứ ba** nếu hai phiếu đầu lệch nhau: chấm WER giữa bản ghi và câu phải đọc, chỉ kết luận `approved`/`rejected` và chỉ nêu được lý do `content_mismatch`. Auto-QC vẫn chạy lúc nộp; bản trượt `qc_failed` không tới vòng duyệt. `review.rounds_required` giữ bằng **3**.
- **Ngưỡng thời lượng 1–30s là đề xuất của nhóm backend**, chưa được duyệt chính thức; hệ thống chưa đo khoảng lặng đầu/cuối.
- **Nhập `.txt` không có LLM thì nghĩa từ là heuristic.** Backend gán nhãn `[vi]`/`[en]` bằng luật (từ ASCII là tiếng Việt khi là hư từ quen thuộc hoặc có trong từ điển âm tiết Việt không dấu và cũng xuất hiện trong câu thuần Việt), rồi đối chiếu các từ chung của hai câu để lấy đoạn nghĩa tương ứng — có thể nhiều từ (`email` → `thư điện tử`) và không làm lệch các từ phía sau. Đoạn không đối chiếu được thì lấy theo vị trí; hết từ thì nghĩa để trống cho người duyệt điền. Luật cũng đặt `semanticWarning` khi từ `[vi]` trong câu trộn không khớp câu thuần Việt. Vai trò từ đã học từ alignment video được dùng thêm khi gán nhãn. Có `Llm` thì luật chạy trước, chỉ gọi LLM cho cặp mà luật để trống nghĩa hoặc báo lệch nghĩa; LLM lỗi hoặc trả kết quả không đọc được thì giữ kết quả luật. Chỉ cặp mà luật cũng lỗi mới bị bỏ qua kèm mã `invalid_text_format`/`invalid_language_tags`.
- **Xuất ZIP trực tiếp chỉ gồm cặp đã duyệt đủ cả cs và vi.** Chọn `recordingIds` mà thiếu một bản của cặp thì cặp đó bị bỏ; không còn cặp nào thì trả `422 export_no_approved_pairs`.
- **Chưa có hệ thống nhắc nhở tự động** (ghi là "yêu cầu 3.3" nhưng `docs/Requirement.txt` không có mục này) — không có bảng `notification`, không có background service. Mọi số liệu để nhắc (`deadline`, `hoursRemaining`, `isOverdue`, `overdueTasks`) backend đã trả sẵn, nên khi nào thật sự cần thì làm bằng một endpoint + một con badge là đủ, không cần bảng riêng.
- **Trạng thái task: máy tính, người chốt.** Trạng thái tự tính lại từ số liệu thật sau mỗi việc xảy ra (đạt chỉ tiêu → `Completed`, chưa đạt → `InProgress`), chỉ còn ba giá trị (`InProgress`/`Completed`/`Cancelled`). Task Manager đổi tay được qua `PATCH /api/tasks/{id}` với `status` — `InProgress` mở lại task đã xong, `Completed` chốt sớm, `Cancelled` dừng hẳn (y hệt nút Huỷ) — và giá trị bấm tay được giữ tới khi có việc thật (đổi chỉ tiêu, nộp bản ghi, duyệt). Trạng thái đợt thì **không bấm tay**: nó là hàm của task (`Open`/`InProgress`/`Completed`). Ghi là "yêu cầu 4.1" ở `README.md` cũ nhưng `Requirement.txt` cũng không có.
- **Xoá task** qua `DELETE /api/tasks/{id}` (xoá cứng được task đã gỡ khỏi đợt và chưa có dữ liệu nộp thật — lượt giao và hàng chờ xoá theo task; trả 409 `task_in_wave` / `task_has_work` nếu còn trong đợt hoặc đã có bản ghi nộp/lượt duyệt).
- **Không xoá tài khoản** (chỉ khoá), không xoá cứng `rejection_reason` (chỉ tắt `is_active`), không tự đặt `recording.status` / trạng thái task ngoài `TaskStateMachine`. Câu **chờ duyệt** xoá cứng được qua `DELETE /api/scripts/{id}` (chặn nếu đã có bản ghi âm). Cặp câu đã thu dùng **xoá mềm** (`script.status = 'deactivated'`) — dữ liệu vẫn còn để truy vết.

### Việc chưa làm ở frontend

Ba lỗi cũ đã sửa: giao task giờ gửi `{ userIds: [...] }` và hiện lỗi thật, dashboard đọc `assignees[]` khi đếm "Đã phân công", màn Thu âm đọc `myProgress`. Màn Reviewer dùng API thật qua `services/reviewerApi.js`; chỉ `Profile` còn đọc mock trong `FRONTEND/src/mocks/reviewer/`.

**Ba nút xử lý của yêu cầu 2.4 vẫn chưa có giao diện** (API đã có: `/reviews`, `/reject-audio`, `/discard-pair`) — đây là phần còn thiếu chính; mock `Profile` không liên quan. Màn Admin TextData đã nhập `.txt` kèm chọn chủ đề động, lọc theo chủ đề và sửa cặp câu; Admin Topic Config gọi API tạo/đổi tên/xóa chủ đề; Admin Recordings đã lọc theo người đọc/thời gian và xuất ZIP theo `recordingIds`. Còn thiếu: ô `region` trong hồ sơ, hiển thị `semanticWarning`, và giao diện chạy máy duyệt. Chi tiết hợp đồng: [`docs/FE-INTEGRATION.md`](docs/FE-INTEGRATION.md).

## Đóng góp (Contributing)

Nhánh `dev` → PR vào `main`. CI (`.github/workflows/backend.yml`) chạy `build -warnaserror` + test trên `ubuntu-latest` khi đổi `backend/`/`docs/*.sql`. Frontend lint bằng `npm run lint`.
