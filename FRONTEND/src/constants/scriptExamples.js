// Ví dụ đạt / không đạt của câu đóng góp, dùng chung cho hướng dẫn của Speaker và Reviewer.
// topic = cách gọi cho người viết, reason = tên lý do Reviewer chọn khi từ chối.
export const SCRIPT_EXAMPLES = [
  {
    topic: "Cùng nghĩa",
    reason: "Không cùng nghĩa",
    good: { lines: ["[vi]Mình cần [en]review [vi]tài liệu này", "Mình cần xem lại tài liệu này"], note: "Chỉ khác nhau ở phần tiếng Anh", pairs: { label: "Nghĩa từ", items: [["review", "xem lại"]] } },
    bad: { lines: ["[vi]Mình cần [en]review [vi]tài liệu này", "Mình cần *gửi* tài liệu này"], note: "Câu tiếng Việt đã đổi nghĩa", pairs: { label: "Nghĩa từ", items: [["review", "gửi"]] } },
  },
  {
    topic: "Tự nhiên",
    reason: "Chuyển ngữ không tự nhiên",
    good: { lines: ["[vi]Chiều nay [en]team [vi]mình có [en]meeting [vi]nhé"], note: "Từ tiếng Anh hay dùng khi nói chuyện", pairs: { label: "Nghĩa từ", items: [["team", "nhóm"], ["meeting", "buổi họp"]] } },
    bad: { lines: ["[vi]Tôi [en]very [vi]thích [en]eat [vi]phở buổi sáng"], note: "Chêm tiếng Anh gượng, không ai nói như vậy", pairs: { label: "Nên viết bằng tiếng Việt", items: [["very", "rất"], ["eat", "ăn"]] } },
  },
  {
    topic: "Chính tả",
    reason: "Lỗi chính tả",
    good: { lines: ["Mình cần review tài liệu này"], note: "Đúng cả tiếng Việt và tiếng Anh" },
    bad: { lines: ["Mình cần *reveiw* *tài liêu* này"], note: "Viết sai cả từ tiếng Anh và tiếng Việt", pairs: { label: "Viết đúng là", items: [["reveiw", "review"], ["tài liêu", "tài liệu"]] } },
  },
  {
    topic: "Ngữ pháp",
    reason: "Lỗi ngữ pháp",
    good: { lines: ["Mình đã gửi file cho bạn rồi"], note: "Đúng trật tự từ" },
    bad: { lines: ["Mình *gửi đã* file *bạn cho* rồi"], note: "Sai trật tự từ", pairs: { label: "Viết đúng là", items: [["gửi đã", "đã gửi"], ["bạn cho", "cho bạn"]] } },
  },
];
