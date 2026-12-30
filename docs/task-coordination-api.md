# API điều phối Recording và Contribution

Từ V88, chạy lần lượt [V89](../migrations/V89__assignment_first_completion.sql) và
[V90](../migrations/V90__source_video_processing.sql) trước khi nâng cấp API.
Database mới dùng schema hợp nhất V90. `assignments[].firstCompletedAt` ghi lần đầu Speaker
đạt chỉ tiêu nộp đủ hai bản. Khi mở lại nhiệm vụ, mốc này giữ nguyên. Giá trị null nghĩa là
chưa có mốc đáng tin cậy. Có thể quay lại API cũ mà vẫn giữ cột mới.

## Theo dõi đóng góp

`GET /api/tasks/{id}/coordination` trả số liệu tại `reviewers[]` của từng nhiệm vụ.
`GET /api/reviewer/tasks/{taskId}` trả số liệu của người gọi tại `summary.assignees[]`.
Các trường mới chỉ áp dụng cho duyệt bản ghi ghép với nhiệm vụ thu âm.

| Trường | Ý nghĩa |
| --- | --- |
| `comparisonStart` | Thời điểm Reviewer được giao việc. |
| `completedReviews` | Số cặp câu đã xử lý trong khoảng so sánh. |
| `suggestedMinimum` | 60% trung bình của các Reviewer người trong cùng khoảng, kể cả người chưa duyệt. |
| `belowMinimum` | Chỉ đúng khi số đã xử lý thấp hơn mức gợi ý. Không khóa thao tác. |

Mỗi người được tính một lần cho mỗi tổ hợp nhiệm vụ, Speaker và câu khi đã duyệt đủ hai
bản hoặc từ chối hay loại trực tiếp một bản. Không tính AI. Nếu từ lúc người thứ ba vào,
ba người xử lý 12, 10 và 2 cặp thì mức gợi ý của người thứ ba là 4,8. Người đó được đánh
dấu dưới mức gợi ý. Lượt trước đó của hai người còn lại vẫn nằm trong lịch sử.
Khi gộp các nhiệm vụ ghi lại, `done` vẫn giới hạn theo từng nhiệm vụ con, còn
`completedReviews` giữ số thực tế. Không dùng mức gợi ý để quyết định đóng nhiệm vụ.

## Luồng ghi âm

```mermaid
flowchart TD
    R[Giao câu cố định cho Speaker] --> A[Ghi âm hai bản]
    A -->|Báo lỗi câu| P[Duyệt đề xuất sửa câu]
    A -->|Báo lỗi câu| B[Cấp câu thay thế nếu còn]
    B --> A
    A --> Q[Duyệt ghi âm ngẫu nhiên]
    Q -->|Đạt| D[Hoàn tất cặp]
    Q -->|Từ chối| T[Giao lại Speaker cũ kèm lý do]
    R -->|Chưa nộp khi sang Retake| T
    T --> M[Nhóm Reviewer cũ duyệt lại]
    M -->|Đạt| D
    M -->|Còn thiếu khi sang Reserve| S[Giao Speaker khác]
    S --> V[Duyệt ghi âm dự phòng]
    V -->|Đạt| D
```

Chuyển giai đoạn sớm giữ nguyên các hạn sau. Duyệt báo lỗi câu độc lập với duyệt audio.

Cơ sở dữ liệu mới dùng `docs/FA26SE303_CodeSwitchLabel.sql`. Với PostgreSQL đang ở V76, chạy một lần `migrations/V77__task_coordination.sql` trong một giao dịch trước khi chạy backend mới. Không áp dụng lại V77 trên schema đã tích hợp. Nhiệm vụ cũ chưa có lịch điều phối giữ nguyên hành vi cũ.

## Tạo nhiệm vụ và đặt lịch

Task Manager quản lý nhiệm vụ hoặc Admin gọi các API dưới đây với Bearer token. Mọi mốc là thời điểm có múi giờ. Ví dụ dùng UTC+7. GET cùng URL trước khi sửa để lấy version. Chỉ gia hạn mốc chưa hết, giữ thứ tự mốc tăng dần.

- `POST /api/tasks/recording-review` giữ hai đối tượng recording và review. Thêm schedule như mẫu bên dưới. Nếu muốn giữ câu dự phòng, truyền recording.scriptIds đủ targetQty và reserveScriptIds riêng, hoặc truyền toàn bộ trong recording.scriptIds với phần dư đặt cuối.
- `POST /api/tasks/contribution-review` giữ contribution và review, thêm schedule có writeUntil và reviewUntil.
- Có thể đặt lịch sau khi tạo. Lịch ghi âm bốn mốc tiếp tục dùng cơ chế cũ. Để bật điều phối, cần thêm reserveUntil.

Khi tạo cặp nhiệm vụ theo Sample, gửi `days` ở cấp ngoài cùng thay cho `schedule`. Gửi `"days": {}` để dùng mặc định hoặc chỉ ghi các trường cần đổi. Mỗi số ngày phải là số nguyên dương.

| API | Giá trị mặc định của `days` |
| --- | --- |
| recording-review | `{"record":7,"review":7,"redo":4,"redoReview":3,"reserve":7}` |
| contribution-review | `{"write":7,"review":4}` |

Ngày `startDate` của recording hoặc contribution là ngày thứ nhất theo giờ Việt Nam. Ví dụ bắt đầu 01/05/2030, ngày ghi âm cuối là 07/05, hạn nộp là 00:00 ngày 08/05. Hai đối tượng vẫn cần `deadline` theo schema tạo task. Khi có `days`, API tính lại hạn của nhiệm vụ nguồn theo mốc cuối. Gửi hạn của review tương ứng với kế hoạch duyệt.

Khi chuyển sang Retake, nhiệm vụ của Speaker có tên `(Ghi âm lại) {tên nhiệm vụ gốc}` và hạn `retakeUntil`. Reviewer cũ có hạn `finalReviewUntil`; nhiệm vụ duyệt lại có tên `(Duyệt lại ghi âm) {tên nhiệm vụ gốc}`. Nhiệm vụ câu báo lỗi có tên `(Câu báo lỗi) {tên nhiệm vụ gốc}`. Chỉ giao cho Speaker khác khi nhiệm vụ gốc đã sang Reserve; nhiệm vụ ghi dự phòng cũng dùng tiền tố `(Ghi âm lại)`, nhiệm vụ duyệt đi kèm dùng `(Duyệt lại ghi âm)`. Đóng góp bổ sung dùng `(Đóng góp bổ sung) {tên nhiệm vụ gốc}` và nhiệm vụ duyệt đi kèm dùng `(Duyệt đóng góp bổ sung) {tên nhiệm vụ gốc}`.

`PUT /api/tasks/101/recording-schedule`

```json
{
  "recordingUntil":"2030-05-08T00:00:00+07:00",
  "reviewUntil":"2030-05-15T00:00:00+07:00",
  "retakeUntil":"2030-05-19T00:00:00+07:00",
  "finalReviewUntil":"2030-05-22T00:00:00+07:00",
  "reserveUntil":"2030-05-29T00:00:00+07:00"
}
```

`PUT /api/tasks/102/contribution-schedule`

```json
{"writeUntil":"2030-05-08T00:00:00+07:00","reviewUntil":"2030-05-12T00:00:00+07:00"}
```

Recording đi qua Recording, Review, Retake (ghi và duyệt bù), Reserve. Contribution đi qua Contribution và Review. Finished chỉ xuất hiện khi đủ điều kiện. Tiến trình nền kiểm tra lịch mỗi 30 giây. Quyền nộp được kiểm tra theo thời điểm yêu cầu. Reviewer vẫn duyệt được sau hạn. Quá hạn cuối không tự sinh kết quả.

## Đọc và chuyển bước

`GET /api/tasks/101/coordination?page=1&pageSize=50` trả stage, version, overdue, lịch, progress, speakers, reviewers, children và items. Có thể lọc userId, status, stage. pageSize tối đa 200. Tổng tiến độ tính trên toàn nhiệm vụ. taskScriptId ở đây là phần việc gốc, dùng để giao lại, kể cả sau khi thay câu. Khi báo lỗi dùng mã dòng đang được giao trong gói câu Speaker.

`POST /api/tasks/101/advance`

```json
{"expectedStage":"Review","version":2,"requestId":"advance-101-2"}
```

Đọc lại trạng thái khi gặp 409. Gửi lại cùng requestId và nội dung khi không chắc đã nhận phản hồi. Đổi requestId cho yêu cầu mới. Áp dụng tương tự với children, reserve và báo lỗi có taskId. Phản hồi điều phối có progress, childTaskIds, assignedQty và child khi chỉ tạo một nhiệm vụ con.

## Báo lỗi và cấp bù

`POST /api/speaker/scripts/submit` với mã lý do đang hoạt động.

```json
{"type":"report","taskId":101,"scriptId":"s_211000001","taskScriptId":81,"errorReasonCode":"spelling","requestId":"report-81"}
```

API trả replacementTaskScriptId khi cấp ngay được câu, reserveRemaining và missingQty. Nếu hết kho, vẫn nhận báo lỗi và giữ chỉ tiêu. Manager bổ sung qua `POST /api/tasks/101/reserve`.

```json
{"scriptIds":["s_211000002"],"requestId":"refill-101-1"}
```

## Giao lại và kiểm duyệt

`POST /api/tasks/101/children` trả 201. Thứ tự taskScriptIds ứng với từng nhóm assignments theo targetQty. Retake giao Speaker cũ, Reserve giao người khác. Khi vào Retake hệ thống tự giao câu chưa ghi và bị từ chối cho người cũ nếu còn hạn.

```json
{"kind":"Reserve","fromUserId":7,"taskScriptIds":[81,82],"assignments":[{"userId":9,"targetQty":2}],"deadline":"2030-05-28T18:00:00+07:00","requestId":"reserve-101-2"}
```

`POST /api/tasks/102/children` khi chỉ nộp 80/100 câu.

```json
{"kind":"Supplement","assignments":[{"userId":9,"targetQty":20}],"deadline":"2030-05-11T18:00:00+07:00","requestId":"supplement-102-1"}
```

Đọc child.taskId để nộp vào nhiệm vụ con. Dùng child.reviewTaskId để cập nhật Reviewer qua `PUT /api/tasks/{reviewTaskId}/assignments` với danh sách assignments. Có thể dùng pairedReviewers trên nhiệm vụ nguồn. Không sửa kết quả đã duyệt. Thu hồi công việc chưa bắt đầu bằng `POST /api/tasks/{childId}/cancel`.

Recording tính một cặp khi đủ cả hai biến thể đạt. Contribution tính số câu đã nộp và yêu cầu duyệt hết, chỉ câu đạt vào kho. Ví dụ 90 đạt và 10 bị loại trên 100 câu đã nộp vẫn hoàn thành. View task_reserve_script đọc các dòng Buffer trong task_script. Kho dự phòng khác với bước Reserve dành cho phân công lại.

Lỗi 403 khi không có quyền, 404 khi không tìm thấy, 409 khi xung đột trạng thái hoặc yêu cầu lặp khác nội dung, 422 khi lịch hay phân bổ không hợp lệ.
