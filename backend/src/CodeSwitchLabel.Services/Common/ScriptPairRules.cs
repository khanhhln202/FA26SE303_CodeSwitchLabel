using System.Text;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Common;

/// <summary>
/// luật của một CẶP CÂU (nội dung + lời giải Anh–Việt) tách khỏi ScriptService
/// để hai luồng cùng dùng mà không chép luật: duyệt nội dung một lượt, và xử lý đề xuất
/// câu của Reviewer — lượt duyệt thứ hai cũng ghi thẳng vào cặp câu. Chép luật ra hai chỗ
/// thì sớm muộn hai đường ghi cũng chấp nhận hai bộ nội dung khác nhau.
///
/// Đây là code chuyển nguyên vẹn từ ScriptService, không đổi hành vi.
/// </summary>
internal static class ScriptPairRules
{
    /// <summary>
    /// Nhãn ngôn ngữ phải dính sát từ đầu tiên: `[vi] Sáng` → `[vi]Sáng`.
    /// Chỉ bỏ khoảng trắng NGAY SAU nhãn; khoảng trắng trước nhãn vẫn là dấu ngăn từ.
    /// </summary>
    private static string AttachTagsToNextWord(string value)
    {
        var sb = new System.Text.StringBuilder(value.Length);

        for (var i = 0; i < value.Length;)
        {
            var tagLength = value.AsSpan(i).StartsWith(CodeSwitchText.ViTag) ||
                            value.AsSpan(i).StartsWith(CodeSwitchText.EnTag)
                ? CodeSwitchText.ViTag.Length
                : 0;

            if (tagLength == 0)
            {
                sb.Append(value[i++]);
                continue;
            }

            sb.Append(value, i, tagLength);
            i += tagLength;

            while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Chuẩn hóa dấu câu của một câu: bỏ hết `,` `!` `?`, gộp khoảng trắng, và để
    /// đúng một dấu `.` ở cuối. Giữ nguyên nhãn [vi]/[en] và chữ trong câu; không
    /// đụng dấu chấm ở giữa (câu đơn, tránh cắt nhầm chữ viết tắt).
    /// </summary>
    public static string NormalizePunctuation(string value)
    {
        value = AttachTagsToNextWord(value);

        var sb = new System.Text.StringBuilder(value.Length);
        var pendingSpace = false;

        foreach (var c in value)
        {
            if (c is ',' or '!' or '?') continue;

            if (char.IsWhiteSpace(c))
            {
                pendingSpace = true;
                continue;
            }

            if (pendingSpace && sb.Length > 0) sb.Append(' ');
            pendingSpace = false;
            sb.Append(c);
        }

        return sb.ToString().TrimEnd('.', ' ') + ".";
    }

    /// <summary>
    /// Kiểm tra một cặp câu. Trả về tổng số từ của câu chen tiếng Anh và số từ tiếng Anh trong đó.
    /// </summary>
    public static (int WordCount, int EnWordCount) ValidatePair(
        string cs, string ve, int maxEnglishWords)
    {
        int wordCount, enWordCount, veEnglish;

        try
        {
            wordCount = CodeSwitchText.CountWords(cs);
            enWordCount = CodeSwitchText.CountEnglishWords(cs);
            veEnglish = CodeSwitchText.CountEnglishWords(ve);
        }
        catch (FormatException ex)
        {
            throw new UnprocessableException("invalid_language_tags", $"Nhãn ngôn ngữ sai: {ex.Message}");
        }

        // Chữ số đầu của script_id chính là số từ tiếng Anh, nên chỉ chứa được một chữ số.
        if (enWordCount is < 1 or > 9)
        {
            throw new UnprocessableException(
                "en_word_count_out_of_range",
                $"Câu phải có từ 1 đến 9 từ tiếng Anh, hiện có {enWordCount}. " +
                "Con số này nằm trong mã script nên không thể lớn hơn một chữ số.");
        }

        if (enWordCount > maxEnglishWords)
        {
            throw new UnprocessableException(
                "en_word_count_exceeds_limit",
                $"Câu chỉ được có tối đa {maxEnglishWords} từ tiếng Anh, hiện có {enWordCount}.");
        }

        if (veEnglish > 0)
        {
            throw new UnprocessableException(
                "ve_not_pure_vietnamese",
                $"Câu tương đương phải thuần Việt, nhưng đang có {veEnglish} từ gắn nhãn [en].");
        }

        return (wordCount, enWordCount);
    }

    /// <summary>Có một từ là danh từ riêng thì cả câu mang mã quan hệ 2 (ProperNoun).</summary>
    public static ScriptRelation RelationOf(List<ScriptWord> words) =>
        words.Any(w => w.Relation == ScriptWordRelation.ProperNoun)
            ? ScriptRelation.ProperNoun
            : ScriptRelation.DirectTranslation;

    /// <summary>
    /// Quan hệ ghi trong mã câu: chữ số thứ ba (vị trí 5) là 2 khi câu có danh từ riêng.
    /// </summary>
    public static ScriptRelation RelationDigitOf(string scriptId) =>
        scriptId.Length >= 5 && scriptId[4] == '2'
            ? ScriptRelation.ProperNoun
            : ScriptRelation.DirectTranslation;

    private static bool IsProperNoun(string? relation) =>
        relation?.Trim().ToLowerInvariant() is "proper_noun" or "propernoun" or "proper";

    internal static void RequireTranslations(string tagged, IEnumerable<AlignmentItem> entries,
        string item, string code = "alignment_incomplete")
    {
        var translated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var spans = CodeSwitchText.Parse(tagged).Where(span => span.IsEnglish)
            .Select(span => CodeSwitchText.Tokenize(span.Text)).ToArray();
        foreach (var entry in entries.Where(e => !string.IsNullOrWhiteSpace(e?.Source))
                     .DistinctBy(e => e.Source.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(entry.Target) &&
                !IsProperNoun(entry.Relation)) continue;
            if (CodeSwitchText.Tokenize(entry.Source) is [var word])
                translated.Add(word);
        }
        var missing = spans.SelectMany(span => span).Except(translated, StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0)
            throw new UnprocessableException(code, $"{item} còn thiếu nghĩa cho {string.Join(", ", missing)}.");
    }

    /// <summary>Lưu một dòng cho mỗi lần xuất hiện, dùng nghĩa đầu tiên nếu từ lặp lại.</summary>
    public static List<ScriptWord> BuildWords(
        List<AlignmentItem> alignment, string cs, bool allowEmptyTargets = false)
    {
        var english = CodeSwitchText.Parse(cs).Where(span => span.IsEnglish)
            .SelectMany(span => CodeSwitchText.Tokenize(span.Text)).ToArray();
        // Accept older clients that send one entry per occurrence, but persist the first.
        var unique = english.Select((word, index) => (word, index))
            .DistinctBy(x => x.word, StringComparer.OrdinalIgnoreCase).ToArray();
        var expanded = alignment.Count == english.Length;
        var enWordCount = expanded ? english.Length : unique.Length;
        if (alignment.Count != enWordCount)
        {
            throw new UnprocessableException(
                "alignment_incomplete",
                $"Câu có {enWordCount} từ tiếng Anh nhưng alignment có {alignment.Count} mục. " +
                "Mỗi từ tiếng Anh khác nhau cần một mục alignment từ [en] sang nghĩa tiếng Việt.");
        }

        var meanings = new Dictionary<string, (string Source, string Target, ScriptWordRelation Relation)>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < alignment.Count; i++)
        {
            var item = alignment[i] ?? throw new UnprocessableException(
                "alignment_word_missing", $"Mục alignment thứ {i + 1} bị trống.");
            var en = (item.Source ?? string.Empty).Trim();

            if (en.Length == 0)
            {
                throw new UnprocessableException(
                    "alignment_word_missing", $"Mục alignment thứ {i + 1} thiếu từ tiếng Anh.");
            }

            var isProper = IsProperNoun(item.Relation);

            // Danh từ riêng giữ nguyên, không dịch: lược đồ bắt buộc vi_word = en_word.
            var vi = isProper ? en : (item.Target ?? string.Empty).Trim();

            if (vi.Length == 0 && !allowEmptyTargets)
            {
                throw new UnprocessableException(
                    "alignment_word_missing", $"Mục alignment thứ {i + 1} thiếu nghĩa tiếng Việt cho {en}.");
            }

            if (en.EnumerateRunes().Count() > 100 || vi.EnumerateRunes().Count() > 100)
                throw new UnprocessableException("alignment_word_too_long",
                    $"Từ trong mục alignment thứ {i + 1} không được vượt quá 100 ký tự.");

            if (CodeSwitchText.Tokenize(en) is not [var token] || !StringComparer.OrdinalIgnoreCase.Equals(token, expanded ? english[i] : unique[i].word))
                throw new UnprocessableException("alignment_source_mismatch",
                    $"Từ tiếng Anh trong mục alignment thứ {i + 1} không khớp với câu.");

            meanings.TryAdd(token, (en, vi, isProper ? ScriptWordRelation.ProperNoun : ScriptWordRelation.SemanticEquivalent));
        }

        // The deferred consistency trigger requires a row per occurrence, including repeats.
        return english.Select((token, index) =>
        {
            var meaning = meanings[token];
            return new ScriptWord
            {
                WordPosition = (short)(index + 1),
                EnWord = meaning.Source,
                ViWord = meaning.Target,
                Relation = meaning.Relation
            };
        }).ToList();
    }

    /// <summary>Đổi các dòng script_word thành alignment trả cho client, đúng thứ tự vị trí.</summary>
    public static IReadOnlyList<AlignmentItem> ToAlignment(IEnumerable<ScriptWord> words) =>
        [.. words
            .OrderBy(w => w.WordPosition)
            .DistinctBy(w => w.EnWord, StringComparer.OrdinalIgnoreCase)
            .Select(w => new AlignmentItem
            {
                Source = w.EnWord,
                Target = w.ViWord,
                Relation = SnakeCaseNaming.ToSnakeCase(w.Relation.ToString())
            })];

    /// <summary>Dữ liệu cũ hoặc dữ liệu ghi thẳng bằng SQL có thể thiếu nhãn — không vì thế mà vỡ API.</summary>
    public static string SafeStrip(string content)
    {
        try { return CodeSwitchText.Strip(content); }
        catch (FormatException) { return content; }
    }

    /// <summary>
    /// Kiểm tra bản sửa trước khi lượt duyệt được ghi, và tính sẵn những thứ
    /// <see cref="ApplyEdit"/> cần để không phải đếm lại lần nữa.
    /// Tách khỏi ApplyEdit vì cả hai luồng (duyệt nội dung, xử lý đề xuất) phải chạy hết
    /// kiểm tra này TRƯỚC khi ghi — nếu không, một bản sửa sai sẽ để lại lượt duyệt mồ côi.
    /// </summary>
    public static async Task<EditPlan> ValidateEditContentAsync(
        IScriptRepository repository, Script script, string cs, string ve,
        List<AlignmentItem>? alignment, CancellationToken ct, bool allowRecorded = false,
        bool allowEmptyTargets = false)
    {
        if (!allowRecorded && await repository.HasRecordingsAsync(script.ScriptId, ct))
        {
            throw new ConflictException(
                "script_already_recorded",
                $"Cặp câu {script.ScriptId} đã có bản ghi âm nên không sửa nội dung được. " +
                "Sửa sẽ làm transcript của bản ghi cũ không còn khớp với âm thanh.");
        }

        cs = NormalizePunctuation(cs);
        ve = NormalizePunctuation(ve);

        // Câu cũ có thể có tới 9 từ; bản sửa phải giữ nguyên số từ nên không áp giới hạn cấu hình.
        var (wordCount, enWordCount) = ValidatePair(cs, ve, 9);

        if (enWordCount != script.EnWordCount)
        {
            throw new UnprocessableException(
                "en_word_count_locked",
                $"Bản sửa có {enWordCount} từ tiếng Anh, khác {script.EnWordCount} từ ghi trong mã {script.ScriptId}. " +
                "Muốn đổi số từ tiếng Anh thì phải tạo cặp câu mới.");
        }

        // Sửa cả alignment thì thay cả bộ dòng script_word của câu. Số từ tiếng Anh phải giữ nguyên,
        // và quan hệ Anh–Việt cũng không đổi được vì nó là chữ số trong mã câu.
        List<ScriptWord>? words = null;

        if (alignment is { Count: > 0 } edited)
        {
            words = BuildWords(edited, cs, allowEmptyTargets);

            if (RelationOf(words) != RelationDigitOf(script.ScriptId))
            {
                throw new UnprocessableException(
                    "relation_locked",
                    $"Bản sửa đổi quan hệ Anh–Việt, nhưng quan hệ đã nằm trong mã {script.ScriptId} nên không đổi được.");
            }
        }

        return new EditPlan(wordCount, words, cs, ve);
    }

    /// <summary>
    /// Ghi nội dung mới đè lên cặp câu. Lược đồ không lưu phiên bản cũ, nên chỉ cho sửa khi
    /// chưa có bản ghi âm nào. Số từ tiếng Anh cũng không được đổi: nó nằm trong mã script.
    /// </summary>
    public static void ApplyEdit(IScriptRepository repository, Script script, EditPlan plan)
    {
        if (plan.Words is not null)
        {
            repository.RemoveWords(script.Words);
            foreach (var word in plan.Words) word.ScriptId = script.ScriptId;
            repository.AddWords(plan.Words);
        }

        script.CsContent = plan.Cs;
        script.ViContent = plan.Vi;
        script.WordCount = plan.WordCount;
        script.SemanticWarning = null;
    }
}

/// <summary>Kết quả kiểm tra bản sửa, tính một lần rồi đưa sang <see cref="ScriptPairRules.ApplyEdit"/> dùng lại.</summary>
internal record EditPlan(int WordCount, List<ScriptWord>? Words, string Cs, string Vi);
