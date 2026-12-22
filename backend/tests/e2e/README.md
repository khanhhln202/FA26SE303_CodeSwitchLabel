# Kiểm thử đầu–cuối bằng API thật

Đối chiếu [danh mục API](../../../docs/api-index.md) với phiên bản máy chủ thử nghiệm. Khi một bước lỗi, ghi lại phương thức, đường dẫn, vai trò, mã HTTP và traceId nếu có. Không đưa JWT hoặc tệp thu âm cá nhân vào báo cáo. Trước khi chạy lại bước tạo dữ liệu sau timeout, kiểm tra xem tài nguyên đã được tạo chưa để tránh tạo trùng.

Năm kịch bản gọi thẳng API đang chạy, không giả lập gì cả: mỗi bước gửi một request thật, so mã HTTP và
các trường trong kết quả với kỳ vọng, rồi in PASS/FAIL. Dùng để kiểm tra nhanh sau khi sửa code, và làm
bằng chứng kiểm thử khi viết báo cáo.

Dùng môi trường thử nghiệm riêng vì các kịch bản tạo và sửa dữ liệu qua API thật.
Bộ [test backend](../../README.md) chạy riêng. Các test tích hợp trong đó dùng Testcontainers để khởi tạo PostgreSQL qua Docker.

| File | Nội dung | Số bước |
|---|---|---|
| `01-core-flows.e2e.mjs` | Luồng chính: nhập kho câu, duyệt câu, thu âm hai biến thể, duyệt mù tới khi đủ đa số (tối đa ba lượt), giao việc, chặn ID rỗng và phân trang theo cặp | 95 |
| `02-users.e2e.mjs` | Quản lý người dùng: mật khẩu tạm, đổi mật khẩu, khoá và đổi vai có hiệu lực ngay | 47 |
| `03-demo-scenario.e2e.mjs` | Đúng kịch bản trong `docs/demo-test-api.html`, kèm câu truy vấn kiểm tra dữ liệu đã lưu và các trường hợp file lỗi | 56 |
| `04-import-task-record.e2e.mjs` | Kịch bản trình bày: nhập câu → duyệt → phân task → kiểm tra quyền điều phối → ghi âm. Tự tạo dữ liệu riêng nên **chạy lại bao nhiêu lần cũng được** | 13 |
| `05-proposals.e2e.mjs` | Tạo câu riêng, gửi báo lỗi và bản sửa, kiểm tra chặn nộp khi đang chờ và chặn lưu nội dung không đổi, nộp lại sau khi Reviewer xử lý | 16 |

Số bước là con số **in ra ở lần chạy gần nhất**, nên lệch khi kịch bản được thêm bước mới — lấy lại từ
dòng cuối mà script in (`95/95 bước đúng kỳ vọng`) hoặc từ `last-run.json`. Không phải hợp đồng: script
tự đếm, chạy xong thấy `KẾT QUẢ: x/y bước đúng` là biết.

**Nhập `.txt` không có trong E2E** vì cần dịch vụ LLM thật. Phần này được phủ ở unit test:
`RawScriptTextParserTests` (định dạng hai dòng, dấu chấm, nhận file lớn hơn 100 cặp), `LabelingServiceTests`
(gọi LLM và mã lỗi) và `ScriptRawImportTests` (ghép cặp, bỏ qua cặp lỗi). E2E chỉ kiểm tra nhánh từ chối
file `.txt` sai định dạng/thiếu `Domain`.

## Cần có trước khi chạy

- **Node 18 trở lên** — script dùng `fetch` và `FormData` có sẵn, không cài thêm gói nào.
- **Cả hệ thống đang chạy**, ở thư mục gốc của repo:

  ```bash
  docker compose --profile api up -d --build
  ```

- **Database vừa được xoá**, vì dữ liệu của lần chạy trước còn nằm trong bảng và kịch bản tạo
  dữ liệu trùng với nó — `02-users` và `03-demo-scenario` cùng tạo tài khoản
  `speaker3@codeswitchlabel.local`, nên chạy `03` ngay sau `02` sẽ dính `409 email_already_exists`.
  Chạy lại từ đầu bằng:

  ```bash
  docker compose --profile api down -v && docker compose --profile api up -d
  ```

  Riêng `04-import-task-record.e2e.mjs` và `05-proposals.e2e.mjs` không cần xoá: chúng tự sinh câu, chiến dịch và task riêng.

- Riêng `03-demo-scenario.e2e.mjs` còn cần **ffmpeg** trên máy (để `ffprobe` kiểm tra file đã chuyển
  sang WAV 16 kHz mono) và quyền chạy `docker` (để thử tắt bật lại hệ thống ở phần cuối).

## Chạy

Mỗi kịch bản cần một database vừa xoá, nên chạy lần lượt, xoá dữ liệu giữa hai lần:

```bash
node backend/tests/e2e/01-core-flows.e2e.mjs
```

Đổi địa chỉ API bằng biến môi trường `BASE` nếu không chạy ở cổng mặc định:

```bash
BASE=http://localhost:5053 node backend/tests/e2e/02-users.e2e.mjs
```

Nghiệm thu bản deploy thì trỏ vào máy chủ, và truyền mật khẩu của tài khoản mẫu trên máy chủ đó
(`SEED_PASSWORD` trong `deploy/.env`) qua biến `PASSWORD`:

```bash
PASSWORD='...' BASE=https://api.<tên-miền> node backend/tests/e2e/01-core-flows.e2e.mjs
```

Hai kịch bản đầu không cần `psql` hay `ffmpeg` nên chạy được từ máy cá nhân trỏ vào máy chủ.
Riêng `03-demo-scenario.e2e.mjs` chỉ chạy tại chỗ, vì nó gọi `psql` và `docker` của máy đang chạy hệ thống.

Kết thúc, script in số bước đúng kỳ vọng và trả mã thoát khác 0 nếu có bước sai, nên cắm vào CI được.
File `last-run.json` và `last-run-demo.json` là kết quả lần chạy gần nhất, không đưa vào git.

## File mẫu dùng để test

Nằm trong thư mục `demo/` ở gốc repo, script tự tìm theo đường dẫn tương đối:

- `input_text_demo.json` — 7 câu theo định dạng `input_text.json`, trong đó 3 câu cố ý sai (kịch bản 03).
- `demo-live-import.json` — file câu riêng cho kịch bản 04, không chứa lỗi cố ý.
- `demo-proposals-import.json` — file câu riêng cho kịch bản 05, sinh lại mỗi lần chạy.
- `giong-4s.m4a`, `giong-3s.wav`, `qua-ngan.wav` — file âm thanh đạt và không đạt kiểm tra thời lượng.
- `test-them/` — các trường hợp lỗi: JSON sai cú pháp, mảng rỗng, file `.txt` sai định dạng/thiếu `Domain`,
  file âm thanh rỗng, file giả đặt đuôi `.m4a`, bản ghi dài 35 giây.
