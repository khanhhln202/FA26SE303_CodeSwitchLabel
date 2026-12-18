import {
  DecideScene, EnglishScene, FlowScene, ListenCsScene, ListenViScene, PairScene, QueueScene, RejectScene, SoundScene, WordsScene,
} from "./GuideScenes";
import { REJECT_RULES } from "./rejectRules";

const RULE_SCENES = { words: WordsScene, english: EnglishScene, sound: SoundScene, flow: FlowScene, pair: PairScene };

// Theo tài liệu "Hướng dẫn duyệt câu ghi âm" và mục Duyệt câu của "Hướng dẫn ghi âm dành cho Speaker".
// steps = làm lần lượt (đánh số), tips = các lỗi phải từ chối.
// Câu chữ của tips nằm ở rejectRules.js (dùng chung với bảng "Cách duyệt").
export const GUIDES = {
  review: {
    tab: "Duyệt ghi âm",
    tipsTitle: "Từ chối khi",
    action: { label: "Bắt đầu duyệt", to: "/reviewer/recording" },
    steps: [
      { title: "Chọn cặp câu", text: "Vào “Duyệt ghi âm”, chọn nhiệm vụ rồi bấm một cặp câu trong danh sách bên trái.", Scene: QueueScene },
      { title: "Nghe câu Việt-Anh", text: "Bấm phát bản VI-EN. Dò từng từ người đọc nói với câu chữ trên màn hình.", Scene: ListenCsScene },
      { title: "Nghe câu tiếng Việt", text: "Làm tương tự với bản VI. Nghe hết cả hai bản rồi mới quyết định.", Scene: ListenViScene },
      { title: "Duyệt hoặc từ chối", text: "Cả cặp đều đạt thì bấm “Duyệt”. Chỉ cần một lỗi ở một bản là bấm “Từ chối”.", Scene: DecideScene },
      { title: "Ghi lý do", text: "Chọn lý do từ chối. Ghi thêm từ bị lỗi để người đọc biết cần sửa gì.", Scene: RejectScene },
    ],
    tips: REJECT_RULES.map(({ id, title, text }) => ({ title, text, Scene: RULE_SCENES[id] })),
  },
};
