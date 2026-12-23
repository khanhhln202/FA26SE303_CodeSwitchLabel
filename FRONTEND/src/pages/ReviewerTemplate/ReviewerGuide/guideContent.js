import { ACRONYM_READINGS } from "../../../constants/acronymReadings";
import { SCRIPT_EXAMPLES } from "../../../constants/scriptExamples";
import { DecideScene, ListenScene, QueueScene, RejectScene } from "./GuideScenes";
import { CheckScene, DecideScriptScene, RejectScriptScene, ScriptQueueScene } from "./ContributionScenes";

// Cấu trúc xem ở components/Guide/GuideLayout.jsx.

// Tên lý do trong ô "Lý do từ chối" của trang Duyệt ghi âm
const TEXT_ERROR = "Đọc thiếu / Sai văn bản";
const OTHER = "Lỗi khác";

// Theo tài liệu "Hướng dẫn Speaker - Reviewer", phần B
export const RECORDING_GUIDE = {
  title: "Duyệt một cặp bản ghi",
  intro: "Mỗi cặp có hai bản: VI-EN là câu Việt-Anh, VI là câu tiếng Việt. Nghe cả hai rồi duyệt hoặc từ chối cả cặp.",
  action: { label: "Bắt đầu duyệt", to: "/reviewer/recording" },
  steps: [
    { title: "Chọn cặp câu", text: "Vào “Duyệt ghi âm”, chọn nhiệm vụ rồi bấm một cặp câu trong danh sách.", Scene: QueueScene },
    { title: "Nghe cả hai bản", text: "Bấm phát từng bản, dò từng từ người đọc nói với câu chữ. Nghe hết cả hai rồi mới quyết định.", Scene: ListenScene },
    { title: "Duyệt hoặc từ chối", text: "Chỉ cần một bản có lỗi là từ chối cả cặp, kể cả khi bản còn lại đọc tốt.", Scene: DecideScene },
    { title: "Ghi lý do nếu từ chối", text: "Chọn lý do và ghi từ bị lỗi để người đọc biết cần sửa gì.", Scene: RejectScene },
  ],
  sections: [
    {
      title: "Từ chối khi gặp một trong các lỗi này",
      text: "Chọn “Lỗi khác” thì bắt buộc ghi rõ lỗi ở ô “Mô tả chi tiết”.",
      table: {
        columns: ["Lỗi", "Ví dụ", "Chọn lý do"],
        rows: [
          ["Dư từ", "Em nhớ upload tài liệu trước *hạn* deadline nhé", TEXT_ERROR],
          ["Thiếu từ", "Em nhớ upload tài liệu deadline nhé (thiếu “trước”)", TEXT_ERROR],
          ["Đổi từ, dù cùng nghĩa", "Em nhớ *gửi* tài liệu trước deadline nhé", TEXT_ERROR],
          ["Đọc thành tiếng nhãn", "*vi* Em nhớ *en* upload…", TEXT_ERROR],
          ["Đọc vấp, thêm từ đệm", "Nói lắp, đọc lại giữa câu, thêm “ừm”, “à”", TEXT_ERROR],
          ["Phát âm tiếng Anh sai", "deploy đọc thành *“đê-ploi”*", "Phát âm sai (Code-Switching)"],
          ["Có tiếng ồn", "Quạt, điều hoà, xe cộ, chuông điện thoại, tiếng vang", "Tạp âm / Tiếng ồn môi trường"],
          ["Khoảng lặng quá dài", "Im lặng đầu câu khoảng 3 giây, dừng lâu giữa câu", OTHER],
          ["Bản ghi bị cắt", "Mất chữ “nhé” ở cuối câu", OTHER],
          ["Ghi nhầm câu", "Bản VI-EN đang đọc câu tiếng Việt", OTHER],
          ["Nhiều người nói", "Có giọng người khác ở giữa câu", OTHER],
          ["Tốc độ bất thường", "Đọc quá nhanh, khó nghe rõ từng từ", OTHER],
          ["Quá nhỏ hoặc vỡ tiếng", "Phải tăng âm lượng mới nghe được, tiếng bị rè", OTHER],
          ["Không có tiếng", "File trống hoặc bấm phát không chạy", OTHER],
        ],
      },
    },
    {
      title: "Sóng âm cũng cho thấy lỗi",
      text: "Dùng để biết chỗ cần nghe kỹ, không thay cho việc nghe. Bản nói quá nhỏ nhìn vẫn như bình thường.",
      waves: [
        { title: "Bản ghi đạt", text: "Im lặng ngắn ở hai đầu, giọng đọc liền mạch.", good: true, quiet: [[0, 5], [39, 44]] },
        { title: "Khoảng lặng quá dài", text: "Im lặng hơn 1 giây ở đầu hoặc cuối.", quiet: [[0, 14], [30, 44]] },
        { title: "Dừng lâu giữa câu", text: "Giọng đọc bị tách làm hai đoạn.", quiet: [[0, 5], [16, 28], [39, 44]], marks: [[16, 28]] },
        { title: "Bản ghi bị cắt", text: "Giọng đọc còn to ở sát mép, mất chữ cuối.", quiet: [[0, 5]], marks: [[40, 44]] },
        { title: "Có tiếng ồn nền", text: "Chỗ không đọc vẫn có sóng.", quiet: [[0, 8], [18, 22], [36, 44]], noisy: true },
        { title: "Không có tiếng", text: "Cả bản là một đường thẳng.", quiet: [[0, 44]] },
      ],
    },
    { title: "Đọc như thế này vẫn duyệt", text: "Từ tiếng Anh đọc theo cách phổ biến là được. Có nhiều cách đọc phổ biến thì cách nào cũng được.", words: ACRONYM_READINGS },
  ],
};

// Các bước theo trang "Duyệt đề xuất câu"; lý do từ chối theo phần A2 của tài liệu
export const CONTRIBUTION_GUIDE = {
  title: "Duyệt một câu đóng góp",
  intro: "Mỗi lượt có hai câu cùng nghĩa: VI-EN là câu Việt-Anh, VI là câu tiếng Việt. Đọc cả hai rồi duyệt hoặc từ chối.",
  action: { label: "Bắt đầu duyệt", to: "/reviewer/contribution" },
  steps: [
    { title: "Chọn câu", text: "Vào “Duyệt đề xuất câu”, chọn nhiệm vụ rồi bấm một câu có nhãn “Đóng góp”.", Scene: ScriptQueueScene },
    { title: "Kiểm tra câu", text: "Hai câu phải cùng nghĩa. Nhãn [en] đứng trước đúng phần tiếng Anh. “Nghĩa từ” khớp với câu tiếng Việt.", Scene: CheckScene },
    { title: "Duyệt hoặc từ chối", text: "Câu đóng góp chỉ xem, không sửa được. Có một lỗi là từ chối.", Scene: DecideScriptScene },
    { title: "Ghi lý do nếu từ chối", text: "Chọn một lý do và ghi chỗ bị lỗi để người viết biết cần sửa gì.", Scene: RejectScriptScene },
  ],
  sections: [
    {
      title: "Từ chối khi gặp một trong các lỗi này",
      text: "Tên lỗi bên trái cũng là lý do cần chọn. “Không cùng nghĩa” dùng cả khi phần tiếng Anh không dịch được sang tiếng Việt.",
      compare: SCRIPT_EXAMPLES.map(({ reason, good, bad }) => ({ topic: reason, good, bad })),
    },
    {
      title: "Ba lý do còn lại",
      table: {
        columns: ["Chọn lý do", "Khi nào", "Ví dụ"],
        rows: [
          ["Câu không có nghĩa", "Từng từ đều đúng nhưng cả câu không có nghĩa.", "Cái meeting uống tài liệu vào sáng mai"],
          ["Trùng câu đã có", "Câu này đã có trong kho dữ liệu.", "Giống hệt một câu trong kho"],
          ["Lỗi khác", "Lỗi không thuộc các nhóm trên. Ghi rõ lỗi ở ô mô tả.", "Từ “check-in” chưa gắn nhãn [en]"],
        ],
      },
    },
    {
      title: "Khi gặp câu có nhãn “Báo lỗi”",
      text: "Đây là câu trong kho bị người dùng báo sai, nằm ở chế độ “Duyệt tự do”. Đọc lý do báo lỗi trước, rồi chọn một trong ba cách.",
      table: {
        columns: ["Bấm nút", "Khi nào"],
        rows: [
          ["Duyệt", "Câu có lỗi và sửa được. Bấm vào câu để sửa trước, rồi bấm “Duyệt” để lưu bản đã sửa."],
          ["Từ chối", "Câu không có lỗi. Câu được giữ nguyên, bắt buộc ghi lý do."],
          ["Xoá câu", "Câu hỏng, không sửa được. Câu bị gỡ khỏi kho và không hoàn tác được."],
        ],
      },
    },
  ],
};
