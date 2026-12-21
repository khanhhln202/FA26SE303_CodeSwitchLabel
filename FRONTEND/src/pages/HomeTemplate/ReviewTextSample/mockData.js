// DỮ LIỆU MINH HOẠ cho trang "Câu chờ ghi âm (mẫu)". Tên trường theo đúng API của trang thật:
// nhiệm vụ = activeTasks của GET speaker progress, câu = GET /api/speaker/scripts/next.
// Riêng danh sách câu kèm status thì API hiện chưa trả: backend chỉ phát từng câu một.

// Hạn chót tính từ hôm nay để trang mẫu không bị quá hạn theo thời gian
const daysFromNow = (days) => {
  const d = new Date();
  d.setDate(d.getDate() + days);
  return d.toISOString();
};

// [câu có nhãn, câu tiếng Việt]
const TECH = [
  ["[vi]Em nhớ [en]upload [vi]tài liệu trước [en]deadline [vi]nhé", "Em nhớ tải tài liệu lên trước hạn chót nhé"],
  ["[vi]Chiều nay [en]team [vi]mình có buổi [en]review code [vi]lúc ba giờ", "Chiều nay nhóm mình có buổi xem lại mã lúc ba giờ"],
  ["[vi]Anh vừa [en]fix [vi]xong cái [en]bug [vi]ở trang đăng nhập", "Anh vừa sửa xong cái lỗi ở trang đăng nhập"],
  ["[vi]Bạn gửi [en]link [vi]tải ứng dụng qua [en]email [vi]giúp mình", "Bạn gửi đường dẫn tải ứng dụng qua thư điện tử giúp mình"],
  [
    "[vi]Sau khi [en]deploy [vi]bản mới thì cả nhóm phải [en]test [vi]lại toàn bộ chức năng thanh toán trước khi thông báo cho khách hàng",
    "Sau khi triển khai bản mới thì cả nhóm phải kiểm tra lại toàn bộ chức năng thanh toán trước khi thông báo cho khách hàng",
  ],
  ["[vi]Nhớ [en]backup [vi]dữ liệu trước khi [en]update [vi]nhé", "Nhớ sao lưu dữ liệu trước khi cập nhật nhé"],
  ["[vi]Máy chủ bị [en]crash [vi]lúc nửa đêm", "Máy chủ bị sập lúc nửa đêm"],
  ["[vi]Mình cần thêm một [en]designer [vi]cho [en]project [vi]này", "Mình cần thêm một nhà thiết kế cho dự án này"],
];
const LIFE = [
  ["[vi]Cuối tuần này mình đi [en]shopping [vi]rồi ghé quán [en]coffee [vi]nhé", "Cuối tuần này mình đi mua sắm rồi ghé quán cà phê nhé"],
  ["[vi]Tối qua mình xem [en]livestream [vi]đến tận khuya", "Tối qua mình xem phát trực tiếp đến tận khuya"],
  ["[vi]Mẹ mới [en]order [vi]đồ ăn, chắc [en]shipper [vi]sắp tới rồi", "Mẹ mới đặt đồ ăn, chắc người giao hàng sắp tới rồi"],
  ["[vi]Sáng nào anh ấy cũng đi [en]gym [vi]trước khi đi làm", "Sáng nào anh ấy cũng đi tập thể hình trước khi đi làm"],
  ["[vi]Bạn [en]check [vi]giúp mình giờ bay với", "Bạn kiểm tra giúp mình giờ bay với"],
];

// status: pending (chưa ghi) | recorded (đã ghi) | reported (đã báo lỗi, chờ reviewer)
const buildScripts = (startId, source, count, recorded, reported = []) =>
  Array.from({ length: count }, (_, i) => {
    const [csContent, viPlain] = source[i % source.length];
    return {
      scriptId: startId + i,
      csContent,
      viPlain,
      viContent: `[vi]${viPlain}`,
      status: reported.includes(i + 1) ? "reported" : recorded.includes(i + 1) ? "recorded" : "pending",
    };
  });

// Các số từ 1 đến n, trừ những số trong except
const upTo = (n, except = []) => Array.from({ length: n }, (_, i) => i + 1).filter((x) => !except.includes(x));

// Nhiệm vụ ghi âm lại (giai đoạn Ghi bù): redo = vì sao phải ghi lại câu này
const REDO = [
  { reason: "Đọc thiếu / Sai văn bản", comment: "Thiếu từ “ghé” ở câu Việt-Anh" },
  { reason: "Tạp âm / Tiếng ồn môi trường", comment: "Có tiếng xe máy ở giây thứ 2" },
  { reason: "Phát âm sai (Code-Switching)", comment: "“shipper” bị nuốt âm cuối" },
  { reason: null }, // chưa từng ghi
  { reason: null },
];
const DAILY_REDO = {
  taskId: 11,
  description: "(Ghi âm lại) Ghi âm hàng ngày",
  deadline: daysFromNow(3),
  scripts: buildScripts(501, LIFE, 5, []).map((s, i) => ({ ...s, redo: REDO[i] })),
};

export const MOCK_TASKS = [
  DAILY_REDO,
  {
    taskId: 10,
    description: "Ghi âm hàng ngày",
    deadline: daysFromNow(9),
    scripts: buildScripts(401, [...LIFE, ...TECH], 20, upTo(9, [4]), [4]),
  },
  {
    // Nhiệm vụ lớn: để xem bảng tất cả câu
    taskId: 4,
    description: "Ghi âm tổng hợp tháng 12",
    deadline: daysFromNow(21),
    scripts: buildScripts(1001, [...TECH, ...LIFE], 150, [...upTo(62, [8, 23, 24, 41, 57]), 70, 71, 72, 95], [23, 88]),
  },
  {
    taskId: 1,
    description: "Ghi âm câu công nghệ tháng 12",
    deadline: daysFromNow(14),
    scripts: buildScripts(101, TECH, 8, [1, 2, 4]),
  },
  {
    taskId: 2,
    description: "Ghi âm câu đời sống",
    deadline: daysFromNow(5),
    scripts: buildScripts(201, LIFE, 60, upTo(16, [8, 11, 13, 14])),
  },
  {
    // Nhiệm vụ đã xong: để xem giao diện lúc ghi hết câu
    taskId: 3,
    description: "Ghi âm câu giáo dục",
    deadline: daysFromNow(2),
    scripts: buildScripts(301, TECH, 6, [1, 2, 3, 4, 5, 6]),
  },
];

export const MOCK_REPORT_REASONS = [
  { reasonCode: "spelling", description: "Sai chính tả" },
  { reasonCode: "meaning", description: "Hai câu không cùng nghĩa" },
  { reasonCode: "label", description: "Gắn nhãn [vi]/[en] chưa đúng" },
  { reasonCode: "other", description: "Lý do khác" },
];
