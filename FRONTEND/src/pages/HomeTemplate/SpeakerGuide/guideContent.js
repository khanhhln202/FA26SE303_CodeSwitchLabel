import { SENTENCE_MAX_WORDS, SENTENCE_MIN_WORDS } from "../../../utils/sentenceValidation";
import {
  AcronymScene, ListenScene, MeaningScene, NaturalScene, PlaceScene, ReadScene, ReadingScene,
  RecordScene, ReportScene, SendScene, SilenceScene, SubmitScene, WriteCsScene, WriteViScene,
} from "./GuideScenes";

// Mỗi mục: một tiêu đề, một câu ngắn, một hình. steps = làm lần lượt (đánh số), tips = lưu ý để được duyệt.
export const GUIDES = {
  record: {
    tab: "Ghi âm",
    action: { label: "Bắt đầu ghi âm", to: "/speaker/review-text-sample" },
    steps: [
      { title: "Đọc lướt", text: "Đọc thầm câu một lượt trước khi ghi. Nhãn [vi], [en] không đọc thành tiếng.", Scene: ReadScene },
      { title: "Ghi", text: "Bấm “Sẵn sàng ghi”, rồi “Bắt đầu ghi”. Đọc xong thì bấm “Dừng”.", Scene: RecordScene },
      { title: "Nghe lại", text: "Nếu đọc vấp, sai từ hoặc có tiếng ồn thì bấm “Ghi lại”.", Scene: ListenScene },
      { title: "Gửi", text: "Ghi đủ hai câu thì nút gửi sáng lên.", Scene: SubmitScene },
    ],
    tips: [
      { title: "Cách đọc", text: "Đọc tự nhiên như đang trò chuyện, đúng từng từ, phát âm chuẩn từ tiếng Anh.", Scene: ReadingScene },
      { title: "Khoảng lặng", text: "Chừa 0,5 đến 1 giây ở đầu và cuối câu.", Scene: SilenceScene },
      { title: "Từ viết tắt", text: "Chọn một cách đọc và giữ nguyên cho mọi câu.", Scene: AcronymScene },
      { title: "Nơi ghi", text: "Chọn chỗ yên tĩnh, không vang. Tắt quạt và chuông điện thoại.", Scene: PlaceScene },
      { title: "Câu có lỗi", text: "Đừng tự sửa khi đọc. Bấm “Báo lỗi” để Reviewer kiểm tra.", Scene: ReportScene },
    ],
  },
  contribute: {
    tab: "Đóng góp câu",
    action: { label: "Đóng góp câu", to: "/speaker/contribute" },
    steps: [
      { title: "Viết câu Việt-Anh", text: `Chọn chủ đề, rồi viết câu tiếng Việt có xen từ tiếng Anh, dài ${SENTENCE_MIN_WORDS}–${SENTENCE_MAX_WORDS} từ.`, Scene: WriteCsScene },
      { title: "Viết câu tiếng Việt", text: "Viết lại câu trên hoàn toàn bằng tiếng Việt. Không cần gắn nhãn, hệ thống tự gắn.", Scene: WriteViScene },
      { title: "Gửi để duyệt", text: "Xem kết quả duyệt ở trang “Lịch sử đóng góp”.", Scene: SendScene },
    ],
    tips: [
      { title: "Cùng nghĩa", text: "Hai câu chỉ khác phần tiếng Anh.", Scene: MeaningScene },
      { title: "Tự nhiên", text: "Viết như cách bạn vẫn nói hằng ngày.", Scene: NaturalScene },
    ],
  },
};
