import { stripTags } from './codeSwitch';

/**
 * Kiểm tra cặp câu code-switch ở phía FE - báo lỗi ngay khi gõ, trước khi gửi lên backend.
 * Mỗi hàm trả về danh sách tiêu chí { ok, label } để giao diện hiện ✓ / ✗ từng dòng.
 * Câu có nhãn ngôn ngữ, dạng "[vi]Em nên [en]scan [vi]tài liệu này."
 */

// Câu Việt-Anh: bắt đầu bằng nhãn và có đủ cả [vi] lẫn [en]
const isMixedTagged = (text) => /^\[(vi|en)\]/.test(text) && text.includes('[vi]') && text.includes('[en]');

// Câu tiếng Việt: bắt đầu bằng [vi] và không có [en]
const isVietnameseTagged = (text) => text.startsWith('[vi]') && !text.includes('[en]');

// Mỗi dòng nghĩa từ có đủ từ tiếng Anh và nghĩa tiếng Việt
const pairsFilled = (pairs) => pairs.every((p) => p.source.trim() && p.target.trim());

// Giới hạn độ dài 1 câu ở trang Đóng góp văn bản
export const SENTENCE_MIN_WORDS = 5;
export const SENTENCE_MAX_WORDS = 25;

/**
 * Một câu thường (không nhãn) ở trang Đóng góp văn bản: độ dài 5-25 từ (không bắt buộc dấu câu cuối).
 * Backend tự gắn nhãn [vi]/[en] cho cặp câu thô (csRaw / viRaw).
 * Trả về { empty, words, rules } - `words` để hiện bộ đếm "x/25 từ".
 */
export function evaluateSentence(text) {
  const trimmed = stripTags(text.trim()).trim();
  const words = trimmed ? trimmed.split(/\s+/).length : 0;
  return {
    empty: !trimmed,
    words,
    rules: [
      { ok: words >= SENTENCE_MIN_WORDS && words <= SENTENCE_MAX_WORDS, label: `${SENTENCE_MIN_WORDS}-${SENTENCE_MAX_WORDS} từ` },
    ],
  };
}

/**
 * Cặp câu sửa trong popup "Chỉnh sửa câu" (trang Câu chờ ghi âm) - cùng tiêu chuẩn với trang duyệt câu của Reviewer.
 * Nút Lưu chỉ bấm được khi mọi tiêu chí đều ok.
 */
export function editChecks(cs, vi, pairs) {
  const c = cs.trim();
  const v = vi.trim();
  return [
    { ok: isMixedTagged(c), label: 'Câu Việt-Anh bắt đầu bằng thẻ và có đủ [vi], [en]' },
    { ok: isVietnameseTagged(v), label: 'Câu tiếng Việt bắt đầu bằng [vi] và không có [en]' },
    { ok: /[.?!]$/.test(c) && /[.?!]$/.test(v), label: 'Hai câu kết thúc bằng dấu . ! ?' },
    { ok: pairs.length > 0 && pairsFilled(pairs), label: 'Mỗi dòng nghĩa từ có đủ từ tiếng Anh và nghĩa tiếng Việt' },
  ];
}
