/**
 * Dữ liệu minh hoạ cho trang mẫu Duyệt hội thoại - KHÔNG gọi API.
 * Mỗi câu (segment) giống dạng GET /api/source-videos/{id}: startSec, endSec, text, taggedText,
 * thêm alignment (cặp nghĩa en -> vi), labelNeedsReview (nhãn tự động chưa chắc chắn),
 * transcriptApproved (đã duyệt câu) và labelApproved (đã duyệt nhãn + nghĩa).
 */

export const MOCK_TASK = {
  name: "Duyệt video hội thoại 6",
  deadline: "2026-12-31",
};

export const MOCK_VIDEO = {
  title: "Sống Xê Dịch - Xu Thế Thời Đại hay Trào Lưu Nhất Thời",
  durationSec: 1326,
};

// Danh sách video của nhiệm vụ (giống GET /api/tasks/{id}/videos, mỗi video = 1 dòng).
// Câu của từng video lấy từ segmentsForVideo() ở cuối file.
export const MOCK_VIDEOS = [
  { id: 1, title: MOCK_VIDEO.title, durationSec: 1326, sentenceCount: 7, transcriptDone: 3, labelDone: 1, status: "InReview" },
  { id: 2, title: "Làm việc remote - Tự do hay áp lực?", durationSec: 954, sentenceCount: 42, transcriptDone: 0, labelDone: 0, status: "Queued" },
  { id: 3, title: "Startup công nghệ ở Việt Nam năm 2026", durationSec: 1810, sentenceCount: 65, transcriptDone: 65, labelDone: 20, status: "InReview" },
  { id: 4, title: "Học tiếng Anh qua podcast mỗi ngày", durationSec: 742, sentenceCount: 28, transcriptDone: 28, labelDone: 28, status: "Reviewed" },
];

// Link YouTube mẫu: chưa có video thật nên trỏ tới trang tìm kiếm YouTube theo tiêu đề
MOCK_VIDEOS.forEach((v) => {
  v.youtubeUrl = `https://www.youtube.com/results?search_query=${encodeURIComponent(v.title)}`;
});

export const MOCK_SEGMENTS = [
  {
    id: 1,
    startSec: 0.42,
    endSec: 24.21,
    text: "Thế hệ Millennial là thế hệ sinh vào những năm 8X hay 9X về sau, họ có một niềm yêu thích với chủ nghĩa xê dịch.",
    taggedText: "[vi]Thế hệ [en]Millennial [vi]là thế hệ sinh vào những năm 8X hay 9X về sau, họ có một niềm yêu thích với chủ nghĩa xê dịch.",
    alignment: [{ source: "Millennial", target: "thế hệ thiên niên kỷ", relation: "semantic_equivalent" }],
    labelNeedsReview: false,
    transcriptApproved: true,
    labelApproved: true,
  },
  {
    id: 2,
    startSec: 31.23,
    endSec: 63.75,
    text: "Chào mừng các bạn đến với kênh ZioLab, mình là Lê Diệp Kiều Trang, là doanh nhân khởi nghiệp và nhà đầu tư.",
    taggedText: "[vi]Chào mừng các bạn đến với kênh [en]ZioLab[vi], mình là Lê Diệp Kiều Trang, là doanh nhân khởi nghiệp và nhà đầu tư.",
    alignment: [],
    labelNeedsReview: true,
    note: "Tên kênh ZioLab là tên riêng - kiểm tra lại có nên gắn [en] không.",
    transcriptApproved: false,
    labelApproved: false,
  },
  {
    id: 3,
    startSec: 63.75,
    endSec: 88.1,
    text: "Lối sống này giúp tăng khả năng mobility của từng người và từng gia đình.",
    taggedText: "[vi]Lối sống này giúp tăng khả năng [en]mobility [vi]của từng người và từng gia đình.",
    alignment: [{ source: "mobility", target: "khả năng di chuyển", relation: "semantic_equivalent" }],
    labelNeedsReview: false,
    transcriptApproved: true,
    labelApproved: false,
  },
  {
    id: 4,
    startSec: 88.1,
    endSec: 112.6,
    text: "Mình đã đi qua hơn 50 nước và làm việc remote ở Việt Nam, ở Mỹ.",
    taggedText: "[vi]Mình đã đi qua hơn 50 nước và làm việc remote ở Việt Nam, ở Mỹ.",
    alignment: [],
    labelNeedsReview: true,
    note: "Có thể bỏ sót nhãn: \"remote\" đang nằm trong [vi].",
    transcriptApproved: false,
    labelApproved: false,
  },
  {
    id: 5,
    startSec: 112.6,
    endSec: 140.2,
    text: "Nhiều bạn trẻ chọn làm freelancer để có thể vừa đi du lịch vừa kiếm tiền.",
    taggedText: "[vi]Nhiều bạn trẻ chọn làm [en]freelancer [vi]để có thể vừa đi du lịch vừa kiếm tiền.",
    alignment: [{ source: "freelancer", target: "người làm tự do", relation: "semantic_equivalent" }],
    labelNeedsReview: false,
    transcriptApproved: false,
    labelApproved: false,
  },
  {
    id: 6,
    startSec: 140.2,
    endSec: 166.9,
    text: "Điều quan trọng nhất là bạn phải có một cái mindset cởi mở với sự thay đổi.",
    taggedText: "[vi]Điều quan trọng nhất là bạn phải có một cái [en]mindset [vi]cởi mở với sự thay đổi.",
    alignment: [{ source: "mindset", target: "tư duy", relation: "semantic_equivalent" }],
    labelNeedsReview: false,
    transcriptApproved: false,
    labelApproved: false,
  },
  // Câu nhiều từ tiếng Anh (9 cụm) để xem alignment hiển thị thế nào khi dài
  {
    id: 7,
    startSec: 167.1,
    endSec: 189.4,
    text: "Mình làm remote cho một startup về fintech, mỗi sáng đều có daily meeting, sau đó check email, update task trên Jira rồi review code cho team.",
    taggedText:
      "[vi]Mình làm [en]remote [vi]cho một [en]startup [vi]về [en]fintech[vi], mỗi sáng đều có [en]daily meeting[vi], sau đó [en]check email[vi], [en]update task [vi]trên [en]Jira [vi]rồi [en]review code [vi]cho [en]team.",
    alignment: [
      { source: "remote", target: "từ xa", relation: "semantic_equivalent" },
      { source: "startup", target: "công ty khởi nghiệp", relation: "semantic_equivalent" },
      { source: "fintech", target: "công nghệ tài chính", relation: "semantic_equivalent" },
      { source: "daily meeting", target: "cuộc họp hằng ngày", relation: "semantic_equivalent" },
      { source: "check email", target: "kiểm tra thư", relation: "semantic_equivalent" },
      { source: "update task", target: "cập nhật công việc", relation: "semantic_equivalent" },
      { source: "Jira", target: "Jira", relation: "proper_noun" },
      { source: "review code", target: "xem lại mã", relation: "semantic_equivalent" },
      { source: "team", target: "nhóm", relation: "semantic_equivalent" },
    ],
    labelNeedsReview: false,
    transcriptApproved: true,
    labelApproved: false,
  },
];

/**
 * Câu mẫu cho từng video trong MOCK_VIDEOS.
 * Video 1 dùng đúng 7 câu ở trên. Video khác lấy lần lượt nội dung 7 câu đó cho đủ số câu,
 * giờ bắt đầu - kết thúc nối tiếp nhau, và trạng thái khớp với tiến độ ở danh sách video
 * (labelDone câu đầu đã duyệt xong, tới transcriptDone câu đã duyệt câu, còn lại chưa duyệt).
 */
export function segmentsForVideo(video) {
  if (!video || video.id === 1) return MOCK_SEGMENTS;
  let cursor = 0.4;
  return Array.from({ length: video.sentenceCount }, (_, i) => {
    const base = MOCK_SEGMENTS[i % MOCK_SEGMENTS.length];
    const length = base.endSec - base.startSec;
    const startSec = cursor;
    cursor += length + 1.2;
    const transcriptApproved = i < video.transcriptDone;
    const labelApproved = i < video.labelDone;
    // Câu đã duyệt nhãn thì cụm [en] nào cũng phải có nghĩa (tên riêng giữ nguyên chữ)
    const alignment = [...(base.alignment || [])];
    if (labelApproved) {
      for (const m of base.taggedText.matchAll(/\[en\]([^[]+)/g)) {
        const source = m[1].trim().replace(/[^\p{L}\p{N}\s]+$/u, "");
        if (source && !alignment.some((a) => a.source.toLowerCase() === source.toLowerCase())) {
          alignment.push({ source, target: source, relation: "proper_noun" });
        }
      }
    }
    return {
      ...base,
      alignment,
      id: i + 1,
      startSec,
      endSec: startSec + length,
      transcriptApproved,
      labelApproved,
      labelNeedsReview: labelApproved ? false : base.labelNeedsReview,
    };
  });
}
