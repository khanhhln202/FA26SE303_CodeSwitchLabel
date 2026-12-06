using System.Text;
using System.Text.RegularExpressions;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Common;

/// <summary>
/// Gán nhãn [vi]/[en] bằng luật, không gọi LLM. Từ có ký tự ngoài ASCII là tiếng Việt;
/// từ ASCII là tiếng Việt khi là hư từ quen thuộc, hoặc có trong từ điển âm tiết Việt
/// không dấu và cũng xuất hiện trong câu thuần Việt; ngược lại là tiếng Anh.
///
/// Nghĩa tiếng Việt lấy bằng cách đối chiếu hai câu: từ giống nhau ở cả hai câu là mốc,
/// đoạn chữ Việt giữa hai mốc là nghĩa của đoạn tiếng Anh giữa hai mốc đó. Nhờ vậy một
/// từ tiếng Anh có thể ứng với nhiều từ tiếng Việt (email → "thư điện tử") mà không làm
/// lệch các từ phía sau.
/// </summary>
internal static class RuleBasedLabeler
{
    private static readonly Regex TokenPattern = new(@"\S+", RegexOptions.Compiled);

    // shortcut: mốc là từ trùng sau khi bỏ dấu/không phân biệt hoa thường; đoạn không có mốc thì chia theo
    // tỉ lệ vị trí. Câu Việt đổi cả từ xung quanh từ tiếng Anh vẫn có thể lệch — nâng cấp
    // bằng từ điển/căn chỉnh thật nếu cần độ chính xác cao hơn.

    // shortcut: đại từ/hư từ hay bị đổi khi viết lại (Em → Mình) nên danh sách này giữ
    // chúng là tiếng Việt dù câu thuần Việt không dùng lại đúng từ đó.
    private static readonly HashSet<string> VietnameseStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "la", "cho", "co", "hay", "ho", "ma", "voi", "nay", "ngay", "hai", "tu", "khac",
        "loi", "truy", "goc", "gop", "truoc", "sau", "duong", "dan", "hop", "giao", "dien",
        "dung", "dang", "phien", "ban", "chua", "cai", "dat", "phan", "mem", "chia", "se",
        "man", "hinh", "nen", "em", "anh", "chi", "toi", "minh", "cua", "trong", "duoc",
        "khong", "mot", "nhu", "thi", "ra", "vao", "len", "xuong", "di", "den", "roi",
        "cung", "rat", "tai", "lieu", "nao", "sao", "gi", "nua", "kia", "qua", "khi", "tan", "nha"
    };

    private static readonly HashSet<string> EnglishSentenceStarters = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "but", "can", "do", "for", "from", "how",
        "i", "if", "in", "is", "it", "my", "no", "not", "of", "on", "or", "our", "so",
        "hello", "the", "this", "to", "we", "what", "when", "where", "who", "will", "you"
    };

    // Từ không dấu trong từ điển chỉ được nhận khi câu thuần Việt cũng dùng đúng âm tiết
    // đó (có dấu hay không đều được); câu Việt đổi hẳn từ đồng nghĩa vẫn có thể bị gắn [en].
    private static readonly HashSet<string> VietnameseSyllables = LoadSyllables();

    /// <summary>Danh sách âm tiết Việt không dấu sinh từ vi-DauMoi.dic (hunspell-vi).</summary>
    private static HashSet<string> LoadSyllables()
    {
        const string resource = "CodeSwitchLabel.Services.Common.vi-syllables.txt";
        using var stream = typeof(RuleBasedLabeler).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Thiếu resource {resource}.");
        using var reader = new StreamReader(stream);

        var syllables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0) syllables.Add(line);
        }

        return syllables;
    }

    /// <summary>
    /// Trả câu đã chèn nhãn và một alignment cho mỗi từ tiếng Anh. Nghĩa tiếng Việt là đoạn
    /// giữa hai từ chung của hai câu; hết chữ Việt tương ứng thì nghĩa để trống.
    /// </summary>
    public static LabeledPair Label(string csRaw, string viRaw)
    {
        var viWords = CodeSwitchText.Tokenize(viRaw);
        var viFolded = viWords
            .Select(TranscriptComparison.FoldDiacritics)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tagged = Tag(csRaw, viFolded, out var hasUncertainLanguage);
        var englishWords = EnglishWords(tagged);
        var csWords = CodeSwitchText.Tokenize(csRaw);

        // LCS tốn O(n*m) bộ nhớ; câu dài bất thường thì bỏ mốc và lùi về cách lấy theo vị trí.
        var anchors = (long)csWords.Length * viWords.Length > 1_000_000
            ? new List<(int Cs, int Vi)>()
            : LongestCommonSubsequence(csWords, viWords);

        var anchorVi = anchors.ToDictionary(a => a.Cs, a => a.Vi);
        var alignment = new List<AlignmentItem>(englishWords.Count);

        foreach (var (index, word) in englishWords)
        {
            alignment.Add(new AlignmentItem
            {
                Source = word,
                Target = TargetFor(index, csWords.Length, viWords, anchors, anchorVi)
            });
        }

        return new LabeledPair(tagged, alignment, MismatchWarning(tagged, viWords), hasUncertainLanguage);
    }

    // shortcut: chỉ kiểm tra từ [vi] của câu trộn có mặt đúng thứ tự trong câu thuần Việt;
    // không kiểm tra thừa từ hay nghĩa. Đủ để bắt lệch từ; nâng cấp bằng so khớp đầy đủ nếu cần.
    private static string? MismatchWarning(string tagged, string[] viWords)
    {
        var viFolded = viWords.Select(TranscriptComparison.FoldDiacritics).ToArray();
        var missing = new List<string>();
        var viIndex = 0;

        foreach (var span in ParseTagged(tagged))
        {
            if (span.IsEnglish) continue;

            foreach (var word in CodeSwitchText.Tokenize(span.Text))
            {
                var folded = TranscriptComparison.FoldDiacritics(word);
                var match = viIndex < viFolded.Length
                    ? Array.IndexOf(viFolded, folded, viIndex)
                    : -1;

                if (match < 0) missing.Add(word);
                else viIndex = match + 1;
            }
        }

        if (missing.Count == 0) return null;

        var words = string.Join(", ", missing.Distinct(StringComparer.Ordinal));
        var warning = $"Từ [vi] trong câu trộn không khớp câu thuần Việt: {words}.";

        // shortcut: cắt 500 ký tự như cảnh báo của LLM; đủ để chỉ chỗ lệch, không cần liệt kê hết.
        return warning.Length <= 500 ? warning : warning[..500];
    }

    /// <summary>Các từ [en] kèm vị trí của chúng trong câu đã bỏ nhãn.</summary>
    private static List<(int Index, string Word)> EnglishWords(string tagged)
    {
        var words = new List<(int, string)>();
        var index = 0;

        foreach (var span in ParseTagged(tagged))
        {
            foreach (var word in CodeSwitchText.Tokenize(span.Text))
            {
                if (span.IsEnglish) words.Add((index, word));
                index++;
            }
        }

        return words;
    }

    /// <summary>Mốc căn chỉnh: các cặp từ giống nhau ở cả hai câu, giữ đúng thứ tự.</summary>
    private static List<(int Cs, int Vi)> LongestCommonSubsequence(string[] cs, string[] vi)
    {
        var csKeys = cs.Select(TranscriptComparison.FoldDiacritics).ToArray();
        var viKeys = vi.Select(TranscriptComparison.FoldDiacritics).ToArray();
        var lengths = new int[cs.Length + 1, vi.Length + 1];

        for (var i = cs.Length - 1; i >= 0; i--)
        {
            for (var j = vi.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = string.Equals(csKeys[i], viKeys[j], StringComparison.OrdinalIgnoreCase)
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var anchors = new List<(int, int)>();

        for (int i = 0, j = 0; i < cs.Length && j < vi.Length;)
        {
            if (string.Equals(csKeys[i], viKeys[j], StringComparison.OrdinalIgnoreCase))
            {
                anchors.Add((i, j));
                i++;
                j++;
            }
            else if (lengths[i + 1, j] >= lengths[i, j + 1]) i++;
            else j++;
        }

        return anchors;
    }

    /// <summary>
    /// Nghĩa của từ [en] ở vị trí <paramref name="csIndex"/>: trùng mốc thì lấy đúng từ đó;
    /// nằm giữa hai mốc thì lấy đoạn chữ Việt giữa hai mốc, chia theo tỉ lệ khi đoạn có nhiều
    /// từ tiếng Anh. Hết chữ Việt tương ứng thì trả chuỗi rỗng.
    /// </summary>
    private static string TargetFor(
        int csIndex, int csCount, string[] viWords,
        List<(int Cs, int Vi)> anchors, Dictionary<int, int> anchorVi)
    {
        if (anchorVi.TryGetValue(csIndex, out var viIndex)) return viWords[viIndex];

        // Hai câu không có từ chung thì không có mốc; giữ cách lấy theo vị trí cũ.
        if (anchors.Count == 0) return csIndex < viWords.Length ? viWords[csIndex] : string.Empty;

        var prevCs = -1;
        var prevVi = -1;
        var nextCs = csCount;
        var nextVi = viWords.Length;

        foreach (var (anchorCs, anchorPosition) in anchors)
        {
            if (anchorCs < csIndex)
            {
                prevCs = anchorCs;
                prevVi = anchorPosition;
            }
            else
            {
                nextCs = anchorCs;
                nextVi = anchorPosition;
                break;
            }
        }

        var csGapStart = prevCs + 1;
        var viGapStart = prevVi + 1;
        var csGapCount = nextCs - csGapStart;
        var viGapCount = nextVi - viGapStart;
        var local = csIndex - csGapStart;
        var start = viGapStart + (int)Math.Round(
            local * (double)viGapCount / csGapCount, MidpointRounding.AwayFromZero);
        var end = viGapStart + (int)Math.Round(
            (local + 1) * (double)viGapCount / csGapCount, MidpointRounding.AwayFromZero);

        if (end <= start) return string.Empty;

        var target = string.Join(' ', viWords[start..end]);

        // shortcut: vi_word tối đa 100 ký tự; đoạn quá dài thì để trống thay vì làm hỏng lần nhập.
        return target.Length <= 100 ? target : string.Empty;
    }

    // Câu thô có thể chứa "[" (Parse coi là nhãn lạ) hoặc chỉ toàn dấu câu; đổi lỗi định
    // dạng thành lỗi nghiệp vụ để cả file không bị 500.
    private static IReadOnlyList<LanguageSpan> ParseTagged(string tagged)
    {
        try
        {
            return CodeSwitchText.Parse(tagged);
        }
        catch (FormatException ex)
        {
            throw new UnprocessableException("invalid_text_format", $"Câu trộn không gán nhãn được: {ex.Message}");
        }
    }

    private static string Tag(string raw, HashSet<string> viFolded, out bool hasUncertainLanguage)
    {
        if (raw.Contains(CodeSwitchText.ViTag) || raw.Contains(CodeSwitchText.EnTag))
        {
            throw new UnprocessableException(
                "invalid_text_format",
                "File .txt là câu thô, không kèm nhãn [vi]/[en]. Bỏ nhãn rồi nhập lại.");
        }

        var builder = new StringBuilder(raw.Length + 16);
        var last = 0;
        bool? currentIsEnglish = null;
        hasUncertainLanguage = false;
        var firstToken = true;

        foreach (Match match in TokenPattern.Matches(raw))
        {
            builder.Append(raw, last, match.Index - last);

            var tokenLanguage = IsEnglishToken(match.Value, viFolded, firstToken);
            hasUncertainLanguage |= IsUncertainToken(match.Value, viFolded, firstToken);
            var isEnglish = tokenLanguage ?? currentIsEnglish ?? false;
            firstToken = false;

            if (currentIsEnglish != isEnglish)
            {
                builder.Append(isEnglish ? CodeSwitchText.EnTag : CodeSwitchText.ViTag);
                currentIsEnglish = isEnglish;
            }

            builder.Append(match.Value);
            last = match.Index + match.Length;
        }

        builder.Append(raw, last, raw.Length - last);

        return builder.ToString().Trim();
    }

    private static bool IsUncertainToken(string token, HashSet<string> viFolded, bool isSentenceStarter)
    {
        var letters = new string(token.Where(char.IsLetter).ToArray());
        if (letters.Length == 0 || letters.Any(ch => ch > 127)) return false;
        var isNameOrCode = IsNameOrCode(token, letters);
        if ((isNameOrCode && viFolded.Contains(letters)) ||
            (isSentenceStarter && EnglishSentenceStarters.Contains(letters) && !viFolded.Contains(letters))) return false;

        return isNameOrCode
            || (VietnameseSyllables.Contains(letters) && !viFolded.Contains(letters));
    }

    /// <summary>null = dấu câu/số, giữ nguyên ngôn ngữ của đoạn đang chạy.</summary>
    private static bool? IsEnglishToken(string token, HashSet<string> viFolded, bool isSentenceStarter)
    {
        var letters = new StringBuilder(token.Length);

        foreach (var ch in token)
        {
            if (char.IsLetter(ch)) letters.Append(ch);
        }

        if (letters.Length == 0) return null;

        var word = letters.ToString();

        foreach (var ch in word)
        {
            if (ch > 127) return false;
        }

        // Latin spelling alone is not evidence of English. Names, acronyms, IDs and
        // Vietnamese homographs inherit the current span and stay visible for review.
        var isNameOrCode = IsNameOrCode(token, word);
        if (isNameOrCode && viFolded.Contains(word)) return false;
        if (isSentenceStarter && EnglishSentenceStarters.Contains(word) && !viFolded.Contains(word)) return true;

        if (isNameOrCode ||
            (VietnameseSyllables.Contains(word) && !viFolded.Contains(word)))
        {
            return null;
        }

        return !(VietnameseStopWords.Contains(word)
            || (VietnameseSyllables.Contains(word) && viFolded.Contains(word)));
    }

    public static bool LlmRespectsLanguagePolicy(string csRaw, string viRaw, string csTagged)
    {
        var viFolded = CodeSwitchText.Tokenize(viRaw)
            .Select(TranscriptComparison.FoldDiacritics)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var input = CodeSwitchText.Tokenize(csRaw);
        var labeled = ParseTagged(csTagged)
            .SelectMany(span => CodeSwitchText.Tokenize(span.Text).Select(word => (Word: word, span.IsEnglish)))
            .ToArray();

        if (input.Length != labeled.Length) return false;

        for (var index = 0; index < input.Length; index++)
        {
            if (!string.Equals(input[index], labeled[index].Word, StringComparison.Ordinal)) return false;
            var letters = new string(input[index].Where(char.IsLetter).ToArray());
            if (letters.Length > 0 && letters.All(ch => ch <= 127) &&
                (IsNameOrCode(input[index], letters) ||
                 (VietnameseSyllables.Contains(letters) && !viFolded.Contains(letters))) &&
                labeled[index].IsEnglish)
            {
                return false;
            }
        }

        return true;
    }

    public static bool LanguageTagsMatch(string csTagged, string viTagged, bool isCodeSwitching)
    {
        var viRaw = TranscriptComparison.StripLanguageTags(viTagged).Trim();
        var actual = GetTaggedWords(isCodeSwitching ? csTagged : viTagged);
        if (!isCodeSwitching) return actual.All(word => !word.IsEnglish);

        var csRaw = TranscriptComparison.StripLanguageTags(csTagged).Trim();
        var expected = Label(csRaw, viRaw);
        var expectedWords = GetTaggedWords(expected.CsTagged);
        if (actual.Count != expectedWords.Count) return false;

        var viFolded = CodeSwitchText.Tokenize(viRaw)
            .Select(TranscriptComparison.FoldDiacritics)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < actual.Count; index++)
        {
            if (!string.Equals(actual[index].Word, expectedWords[index].Word, StringComparison.Ordinal)) return false;

            var letters = new string(actual[index].Word.Where(char.IsLetter).ToArray());
            if (letters.Length > 0 && letters.All(ch => ch <= 127) &&
                (IsNameOrCode(actual[index].Word, letters) ||
                 (VietnameseSyllables.Contains(letters) && !viFolded.Contains(letters))))
            {
                if (actual[index].IsEnglish) return false;
                continue;
            }

            if (actual[index].IsEnglish != expectedWords[index].IsEnglish) return false;
        }

        return true;
    }

    private static List<(string Word, bool IsEnglish)> GetTaggedWords(string tagged) =>
        ParseTagged(tagged)
            .SelectMany(span => CodeSwitchText.Tokenize(span.Text)
                .Select(word => (word, span.IsEnglish)))
            .ToList();

    private static bool IsNameOrCode(string token, string letters)
    {
        if (token.Any(char.IsDigit) || token.Any(ch => ch == '_' || ch == '-')) return true;
        if (letters.Length > 1 && letters.All(char.IsUpper)) return true;

        var isTitleCase = char.IsUpper(letters[0]) && letters.Skip(1).All(char.IsLower);
        return isTitleCase && !EnglishSentenceStarters.Contains(letters);
    }
}
