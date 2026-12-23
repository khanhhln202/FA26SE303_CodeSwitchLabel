import { SENTENCE_MAX_WORDS, SENTENCE_MIN_WORDS } from "../../../utils/sentenceValidation";
import { ACRONYM_READINGS } from "../../../constants/acronymReadings";
import { SCRIPT_EXAMPLES } from "../../../constants/scriptExamples";
import { ListenScene, ReadScene, RecordScene, SendScene, SubmitScene, WriteCsScene, WriteViScene } from "./GuideScenes";

// Nội dung theo tài liệu "Hướng dẫn Speaker - Reviewer", phần A. Cấu trúc xem ở components/Guide/GuideLayout.jsx.

export const RECORD_GUIDE = {
  title: "Ghi âm một cặp câu",
  intro: "Đọc hai câu cùng nghĩa: một câu Việt-Anh và một câu tiếng Việt.",
  action: { label: "Bắt đầu ghi âm", to: "/speaker/review-text" },
  steps: [
    { title: "Đọc thầm câu", text: "Nhãn [vi], [en] chỉ cho biết đoạn nào là tiếng Việt, đoạn nào là tiếng Anh. Câu sai từ hoặc sai nhãn thì bấm “Báo lỗi”, đừng tự sửa khi đọc.", Scene: ReadScene },
    { title: "Ghi câu Việt-Anh", text: "Bấm lần lượt ba nút này. Đọc xong câu mới bấm “Dừng”.", Scene: RecordScene },
    { title: "Nghe lại", text: "Nếu đọc vấp, sai từ hoặc có tiếng ồn thì bấm “Ghi lại”. Xong thì làm tương tự với câu tiếng Việt.", Scene: ListenScene },
    { title: "Gửi khi đủ hai câu", text: "Cả hai câu có dấu tích xanh thì nút gửi sáng lên.", Scene: SubmitScene },
  ],
  sections: [
    {
      title: "Để được duyệt",
      compare: [
        { topic: "Cách đọc", good: { lines: ["Bạn check giúp mình giờ bay với"], note: "Đúng từng từ, liền hơi như đang trò chuyện" }, bad: { lines: ["Bạn… *ừm*… check giúp mình giờ bay với"], note: "Thêm từ đệm, dừng lại trước từ tiếng Anh" } },
        { topic: "Từ ngữ", good: { lines: ["Bạn check giúp mình giờ bay với"], note: "Giữ nguyên từ trên màn hình" }, bad: { lines: ["Bạn *kiểm tra* giúp mình giờ bay với"], note: "Tự đổi từ, dù cùng nghĩa" } },
        { topic: "Khoảng lặng", good: { lines: ["Im lặng 0,5 đến 1 giây ở đầu và cuối câu"], note: "Bấm ghi, chờ một nhịp rồi đọc. Đọc xong chờ một nhịp rồi bấm “Dừng”", wave: { silence: 5, label: "0,5–1 giây" } }, bad: { lines: ["Im lặng quá 1 giây ở đầu hoặc cuối câu"], note: "Bấm ghi quá sớm hoặc dừng quá muộn, nên ghi lại", wave: { silence: 14, label: "Quá 1 giây" } } },
        { topic: "Nơi ghi", good: { lines: ["Chỗ yên tĩnh, không vang"], note: "Micro cách miệng 15–20 cm" }, bad: { lines: ["Có tiếng quạt, chuông điện thoại"], note: "Tiếng ồn lọt vào bản ghi" } },
      ],
    },
    { title: "Từ viết tắt đọc như sau", text: "Từ có nhiều cách đọc thì chọn một cách và giữ nguyên cho mọi câu.", words: ACRONYM_READINGS },
  ],
};

export const CONTRIBUTE_GUIDE = {
  title: "Đóng góp một cặp câu",
  intro: "Viết hai câu cùng nghĩa: một câu có xen từ tiếng Anh và một câu thuần Việt.",
  action: { label: "Đóng góp câu", to: "/speaker/contribute" },
  steps: [
    { title: "Viết câu Việt-Anh", text: `Chọn chủ đề, rồi viết câu tiếng Việt có xen từ tiếng Anh, dài từ ${SENTENCE_MIN_WORDS} đến ${SENTENCE_MAX_WORDS} từ.`, Scene: WriteCsScene },
    { title: "Viết câu tiếng Việt", text: "Viết lại câu trên hoàn toàn bằng tiếng Việt. Không cần gắn nhãn [vi], [en], hệ thống tự gắn.", Scene: WriteViScene },
    { title: "Gửi để duyệt", text: "Xem kết quả ở trang “Lịch sử đóng góp”.", Scene: SendScene },
  ],
  sections: [
    {
      title: "Để được duyệt",
      compare: SCRIPT_EXAMPLES,
    },
    {
      title: "Câu cũng bị từ chối khi",
      text: "Xem lý do của từng câu ở trang “Lịch sử đóng góp”.",
      table: {
        columns: ["Lý do", "Mô tả"],
        rows: [
          ["Câu không có nghĩa", "Câu không có nghĩa rõ ràng, nên bỏ và viết câu khác."],
          ["Trùng câu đã có", "Câu này đã có trong kho dữ liệu, không cần gửi lại."],
          ["Lỗi khác", "Lỗi không thuộc các nhóm trên. Reviewer ghi rõ lỗi ở ô mô tả."],
        ],
      },
    },
  ],
};
