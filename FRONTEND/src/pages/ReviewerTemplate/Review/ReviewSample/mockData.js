// DỮ LIỆU MINH HOẠ cho 2 trang mẫu của Reviewer: Duyệt ghi âm (mẫu) và Duyệt đề xuất câu (mẫu). Không gọi API, tải lại trang là về ban đầu.
// Tiền tố trong tên nhiệm vụ cho biết loại việc: "(Duyệt lại ghi âm)" và "(Câu báo lỗi)"; không có tiền tố là việc duyệt lần đầu.

// [câu có nhãn, câu tiếng Việt, nghĩa từ]
const LIFE = [
  ["[vi]Cuối tuần này mình đi [en]shopping [vi]rồi ghé quán [en]coffee [vi]nhé", "Cuối tuần này mình đi mua sắm rồi ghé quán cà phê nhé", [["shopping", "mua sắm"], ["coffee", "cà phê"]]],
  ["[vi]Tối qua mình xem [en]livestream [vi]đến tận khuya", "Tối qua mình xem phát trực tiếp đến tận khuya", [["livestream", "phát trực tiếp"]]],
  ["[vi]Mẹ mới [en]order [vi]đồ ăn, chắc [en]shipper [vi]sắp tới rồi", "Mẹ mới đặt đồ ăn, chắc người giao hàng sắp tới rồi", [["order", "đặt"], ["shipper", "người giao hàng"]]],
  ["[vi]Sáng nào anh ấy cũng đi [en]gym [vi]trước khi đi làm", "Sáng nào anh ấy cũng đi tập thể hình trước khi đi làm", [["gym", "tập thể hình"]]],
  ["[vi]Bạn [en]check [vi]giúp mình giờ bay với", "Bạn kiểm tra giúp mình giờ bay với", [["check", "kiểm tra"]]],
  ["[vi]Em đặt [en]appointment [vi]với bác sĩ vào thứ sáu", "Em đặt lịch hẹn với bác sĩ vào thứ sáu", [["appointment", "lịch hẹn"]]],
  ["[vi]Quán này có [en]menu [vi]mới nhìn ngon lắm", "Quán này có thực đơn mới nhìn ngon lắm", [["menu", "thực đơn"]]],
];
export const stripTags = (text) => text.replace(/\[(vi|en)\]/g, "").replace(/\s+/g, " ").trim();
const sentenceOf = ([csContent, viPlain, words]) => ({
  csContent,
  csPlain: stripTags(csContent),
  viContent: `[vi]${viPlain}`,
  viPlain,
  alignment: words.map(([source, target]) => ({ source, target })),
});

/* ---------- Duyệt ghi âm ---------- */
const SPEAKER_IDS = [13, 15, 17];
const pairs = (startId, count, extra = () => ({})) =>
  Array.from({ length: count }, (_, i) => ({ scriptId: startId + i, speakerId: SPEAKER_IDS[i % 3], reviewsDone: i % 3, ...sentenceOf(LIFE[i % LIFE.length]), ...extra(i) }));

// previous = lý do bản ghi lần trước bị từ chối; null = lần trước speaker chưa ghi kịp
const PREVIOUS = [
  { reason: "Đọc thiếu / Sai văn bản", comment: "Thiếu từ “ghé” ở bản VI-EN" },
  { reason: "Tạp âm / Tiếng ồn môi trường", comment: "Có tiếng xe máy ở giây thứ 2" },
  { reason: "Phát âm sai (Code-Switching)", comment: "“shipper” bị nuốt âm cuối" },
  null,
];
export const RECORDING_TASKS = [
  { taskId: 21, kind: "redo", description: "(Duyệt lại ghi âm) Ghi âm hàng ngày", done: 2, targetQty: 6, items: pairs(501, 4, (i) => ({ reviewsDone: 0, previous: PREVIOUS[i] })) },
  { taskId: 20, kind: "first", description: "Ghi âm hàng ngày", done: 26, targetQty: 40, items: pairs(401, 14) },
];
export const REJECT_REASONS = [
  { code: "content_mismatch", title: "Đọc thiếu / Sai văn bản", hint: "Thiếu, dư hoặc đổi từ; đọc thành tiếng nhãn [vi], [en].", example: "Ví dụ: Thiếu từ “trước” ở bản VI-EN" },
  { code: "background_noise", title: "Tạp âm / Tiếng ồn môi trường", hint: "Quạt, xe, chuông điện thoại lẫn vào bản ghi.", example: "Ví dụ: Tiếng xe máy ở giây thứ 2" },
  { code: "mispronunciation", title: "Phát âm sai (Code-Switching)", hint: "Từ tiếng Anh đọc chưa chuẩn.", example: "Ví dụ: “deadline” bị nuốt âm cuối" },
  { code: "other", title: "Lỗi khác", hint: "Nói nhỏ, rè, vấp, ngắt quãng… Ghi rõ ở ô mô tả.", example: "Ghi rõ lỗi gì, ví dụ: Đọc vấp ở giữa câu", needsComment: true },
];

/* ---------- Duyệt đề xuất câu ---------- */
// comment chỉ có khi speaker chọn "Lỗi khác"; các lý do còn lại đã đủ rõ nên không có ghi chú
const report = (scriptId, personName, reason, comment, sentence) => ({ scriptId, type: "report", personName, reason, comment, ...sentenceOf(sentence) });
const contribution = (scriptId, personName, sentence) => ({ scriptId, type: "contribution", personName, ...sentenceOf(sentence) });
export const PROPOSAL_TASKS = [
  {
    taskId: 31, kind: "report", description: "(Câu báo lỗi) Ghi âm hàng ngày", done: 1, targetQty: 6,
    items: [
      report(601, "Phạm Quốc Huy", "Lỗi chính tả", null, ["[vi]Cuối tuần này mình đi [en]shopping [vi]rồi ghế quán [en]coffee [vi]nhé", "Cuối tuần này mình đi mua sắm rồi ghé quán cà phê nhé", LIFE[0][2]]),
      report(602, "Võ Thành Đạt", "Hai câu không cùng nghĩa", null, ["[vi]Tối qua mình xem [en]livestream [vi]đến tận khuya", "Sáng nay mình xem phát trực tiếp đến tận khuya", LIFE[1][2]]),
      report(603, "Phạm Quốc Huy", "Câu không tự nhiên", null, LIFE[4]),
      report(604, "Bùi Gia Bảo", "Câu không có nghĩa", null, ["[vi]Cái bàn hôm qua [en]download [vi]con mèo đi học", "Cái bàn hôm qua tải xuống con mèo đi học", [["download", "tải xuống"]]]),
      report(605, "Võ Thành Đạt", "Lỗi khác", "Câu dài quá, đọc một hơi không kịp", ["[vi]Hôm qua mình [en]order [vi]đồ ăn rồi ngồi chờ [en]shipper [vi]mãi mà không thấy ai gọi nên mình phải tự chạy ra đầu ngõ tìm", "Hôm qua mình đặt đồ ăn rồi ngồi chờ người giao hàng mãi mà không thấy ai gọi nên mình phải tự chạy ra đầu ngõ tìm", LIFE[2][2]]),
    ],
  },
  {
    taskId: 32, kind: "contribution", description: "Câu về đời sống văn phòng", done: 12, targetQty: 15,
    items: [contribution(701, "Lê Thảo Vy", LIFE[5]), contribution(702, "Đỗ Ngọc Anh", LIFE[6]), contribution(703, "Lê Thảo Vy", LIFE[3])],
  },
];
export const SENTENCE_REASONS = ["Hai câu không cùng nghĩa", "Chuyển ngữ không tự nhiên", "Lỗi chính tả", "Lỗi ngữ pháp", "Câu không có nghĩa", "Trùng câu đã có", "Lỗi khác"];
