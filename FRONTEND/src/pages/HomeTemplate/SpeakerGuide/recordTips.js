import { Flag, MessageCircle, Pause, Type, VolumeX } from "lucide-react";
import { DANGER } from "../../../constants/theme";

// Danh sách "Để được duyệt" dùng chung cho bảng "Cách ghi" ở trang Câu chờ ghi âm và trang Hướng dẫn.
export const RECORD_TIPS = [
  { id: "reading", Icon: MessageCircle, title: "Cách đọc", text: "Đọc tự nhiên như đang trò chuyện, đúng từng từ, phát âm chuẩn từ tiếng Anh." },
  { id: "silence", Icon: Pause, title: "Khoảng lặng", text: "Chừa 0,5 đến 1 giây ở đầu và cuối câu." },
  { id: "acronym", Icon: Type, title: "Từ viết tắt", text: "Chọn một cách đọc và giữ nguyên cho mọi câu." },
  { id: "place", Icon: VolumeX, title: "Nơi ghi", text: "Chọn chỗ yên tĩnh, không vang. Tắt quạt và chuông điện thoại." },
  { id: "report", Icon: Flag, title: "Câu có lỗi", text: "Câu sai từ hoặc sai nhãn thì đừng tự sửa khi đọc. Bấm “Báo lỗi” để Reviewer kiểm tra.", color: DANGER },
];
