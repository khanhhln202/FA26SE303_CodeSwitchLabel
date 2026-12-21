// Luật bản nháp khi sửa câu báo lỗi, chép từ trang Duyệt đề xuất câu thật (ReviewContribution).

const toPairs = (alignment = []) => alignment.map(({ source, target }) => ({ source, target }));

// Bản sẽ lưu điền sẵn từ một câu của API ({ csContent, viContent, alignment })
// csPlain / viPlain giữ chữ đang gõ ở ô câu thường (không suy lại từ câu gắn nhãn để gõ dấu cách không bị mất)
export const draftOf = (sentence) => ({
  cs: sentence?.csContent ?? '',
  vi: sentence?.viContent ?? '',
  csPlain: sentence?.csPlain ?? plainOf(sentence?.csContent ?? ''),
  viPlain: sentence?.viPlain ?? plainOf(sentence?.viContent ?? ''),
  pairs: toPairs(sentence?.alignment),
});

// Kiểm tra bản sẽ lưu: đủ thẻ và các ô đã nhập - reviewer toàn quyền sửa nội dung
export function fixChecks(draft) {
  const cs = draft.cs.trim();
  const vi = draft.vi.trim();
  return [
    { ok: /^\[(vi|en)\]/.test(cs) && cs.includes('[vi]') && cs.includes('[en]'), label: 'Câu Việt-Anh bắt đầu bằng thẻ và có đủ [vi], [en]' },
    { ok: vi.startsWith('[vi]') && !vi.includes('[en]'), label: 'Câu tiếng Việt bắt đầu bằng [vi] và không có [en]' },
    { ok: draft.pairs.length > 0 && draft.pairs.every((p) => p.source.trim() && p.target.trim()), label: 'Mỗi dòng nghĩa từ có đủ từ tiếng Anh và nghĩa tiếng Việt' },
  ];
}

// Câu thường suy ra từ câu gắn nhãn: bỏ thẻ [vi]/[en] và gộp khoảng trắng
export const plainOf = (tagged) => tagged.replace(/\[(vi|en)\]/g, ' ').replace(/\s+/g, ' ').trim();

// Gắn lại thẻ cho câu Việt-Anh thường: cụm từ trùng với từ tiếng Anh trong Nghĩa từ -> [en], còn lại -> [vi].
// API chốt đề xuất chỉ nhận câu gắn nhãn nên sửa câu thường phải đổi được ngược ra câu gắn nhãn.
const wordKey = (w) => w.toLowerCase().replace(/^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$/gu, '');
export function retagCs(plain, pairs) {
  const words = plain.trim().split(/\s+/).filter(Boolean);
  const sources = pairs.map((p) => p.source.trim().split(/\s+/).map(wordKey)).filter((ws) => ws[0]).sort((a, b) => b.length - a.length);
  const segments = []; // [{ lang, words }]
  const push = (lang, ws) => {
    const last = segments[segments.length - 1];
    if (last?.lang === lang) last.words.push(...ws);
    else segments.push({ lang, words: [...ws] });
  };
  for (let i = 0; i < words.length;) {
    const hit = sources.find((src) => src.every((w, k) => wordKey(words[i + k] ?? '') === w));
    if (hit) { push('en', words.slice(i, i + hit.length)); i += hit.length; }
    else { push('vi', [words[i]]); i += 1; }
  }
  return segments.map((seg) => `[${seg.lang}]${seg.words.join(' ')}`).join(' ');
}
export const retagVi = (plain) => (plain.trim() ? `[vi]${plain.trim()}` : '');

// Đánh dấu từ khác bản gốc (so khớp theo từ bằng dãy con chung dài nhất) -> tô nền chỗ vừa thay đổi
export function diffWords(before, after) {
  const a = before.split(/\s+/).filter(Boolean);
  const b = after.split(/\s+/).filter(Boolean);
  const dp = Array.from({ length: a.length + 1 }, () => new Array(b.length + 1).fill(0));
  for (let i = a.length - 1; i >= 0; i -= 1) {
    for (let j = b.length - 1; j >= 0; j -= 1) dp[i][j] = a[i] === b[j] ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
  }
  const out = [];
  for (let i = 0, j = 0; j < b.length;) {
    if (i < a.length && a[i] === b[j]) { out.push({ word: b[j], changed: false }); i += 1; j += 1; }
    else if (i < a.length && dp[i + 1][j] >= dp[i][j + 1]) i += 1;
    else { out.push({ word: b[j], changed: true }); j += 1; }
  }
  return out;
}
