import { Info, Languages, Pause, Type, VolumeX } from "lucide-react";

// Danh sách "Từ chối khi" dùng chung cho bảng "Cách duyệt" ở trang Duyệt ghi âm và trang Hướng dẫn.
export const REJECT_RULES = [
  { id: "words", Icon: Type, title: "Sai, thiếu, dư từ", text: "Chỉ cần một từ khác câu chữ, kể cả đọc thành tiếng nhãn [vi], [en]." },
  { id: "english", Icon: Languages, title: "Phát âm tiếng Anh sai", text: "Từ tiếng Anh đọc theo cách phổ biến là được." },
  { id: "sound", Icon: VolumeX, title: "Âm thanh kém", text: "Nói nhỏ, có tiếng ồn, rè hoặc có từ nghe không rõ." },
  { id: "flow", Icon: Pause, title: "Vấp, ngắt quãng", text: "Câu phải đọc liền mạch, tự nhiên, không thêm từ đệm." },
  { id: "pair", Icon: Info, title: "Một bản có lỗi", text: "Từ chối cả cặp, kể cả khi bản còn lại đọc tốt.", color: "#B7791F" },
];
