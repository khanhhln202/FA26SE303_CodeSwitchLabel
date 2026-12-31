using System.Text;
using System.Text.RegularExpressions;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Common;

/// <summary>Vai trò học được từ nhãn đã được Reviewer duyệt.</summary>
public enum LearnedWordRole { Vietnamese, English, Name }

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

    private static readonly HashSet<string> ClearEnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "deadline", "download", "email", "file", "freelancer", "learning", "lesson", "machine",
        "mindset", "note", "package", "remote", "scan", "software", "standard", "upload", "website"
    };

    internal static bool IsClearEnglishWord(string word) => ClearEnglishWords.Contains(word);

    // Viết tắt tiếng Việt không dấu hay gặp trong chat/transcript. Đây chỉ là hạt giống:
    // learned_word bổ sung dần những từ Reviewer đã duyệt.
    private static readonly HashSet<string> UnaccentedVietnameseAbbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "ko", "k", "hok", "dc", "j", "z", "r", "vs", "ntn", "ib", "rep", "mik", "mk",
        "bn", "ae", "cx", "cug", "trc", "mn", "bth", "thik", "bik", "hoy"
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
    /// Trả câu đã chèn nhãn và một alignment cho mỗi từ tiếng Anh khác nhau. Nghĩa tiếng Việt là đoạn
    /// giữa hai từ chung của hai câu; hết chữ Việt tương ứng thì nghĩa để trống.
    /// <paramref name="learned"/> là vai trò từ LLM đã xác nhận ở các video trước.
    /// </summary>
    public static LabeledPair Label(
        string csRaw, string viRaw,
        IReadOnlyDictionary<string, LearnedWordRole>? learned = null)
    {
        var viWords = CodeSwitchText.Tokenize(viRaw);
        var viFolded = viWords
            .Select(TranscriptComparison.FoldDiacritics)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var csWords = CodeSwitchText.Tokenize(csRaw);

        // LCS tốn O(n*m) bộ nhớ; câu dài bất thường thì bỏ mốc và lùi về cách lấy theo vị trí.
        var anchors = (long)csWords.Length * viWords.Length > 1_000_000
            ? new List<(int Cs, int Vi)>()
            : LongestCommonSubsequence(csWords, viWords);

        var inferredEnglish = InferEnglishFromTranslation(csRaw, csWords, viWords, anchors, learned);
        var tagged = Tag(csRaw, viFolded, learned, inferredEnglish, out var hasUncertainLanguage);
        var englishWords = EnglishWords(tagged);
        var anchorVi = anchors.ToDictionary(a => a.Cs, a => a.Vi);
        var alignment = new List<AlignmentItem>(englishWords.Count);

        foreach (var (index, word) in englishWords.DistinctBy(x => x.Word, StringComparer.OrdinalIgnoreCase))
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
        var csEnd = cs.Length;
        var viEnd = vi.Length;
        // Match the common ending first so a repeated word inside the translation does
        // not pull the anchor away from the unchanged ending of the sentence.
        while (csEnd > 0 && viEnd > 0 &&
            string.Equals(csKeys[csEnd - 1], viKeys[viEnd - 1], StringComparison.OrdinalIgnoreCase))
        {
            csEnd--;
            viEnd--;
        }

        var lengths = new int[csEnd + 1, viEnd + 1];

        for (var i = csEnd - 1; i >= 0; i--)
        {
            for (var j = viEnd - 1; j >= 0; j--)
            {
                lengths[i, j] = string.Equals(csKeys[i], viKeys[j], StringComparison.OrdinalIgnoreCase)
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var anchors = new List<(int, int)>();

        for (int i = 0, j = 0; i < csEnd && j < viEnd;)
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

        for (int i = csEnd, j = viEnd; i < cs.Length; i++, j++)
            anchors.Add((i, j));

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

    private static HashSet<int> InferEnglishFromTranslation(
        string raw, string[] csWords, string[] viWords, List<(int Cs, int Vi)> anchors,
        IReadOnlyDictionary<string, LearnedWordRole>? learned)
    {
        var inferred = new HashSet<int>();
        if (anchors.Count == 0) return inferred;

        var tokens = TokenPattern.Matches(raw).Where(match => CodeSwitchText.Tokenize(match.Value).Length > 0)
            .ToArray();
        // A shared loanword can be part of a translated phrase, as in "do yoga" / "tập yoga".
        var vietnameseAnchors = anchors.Where(anchor =>
        {
            var word = LettersOnly(tokens[anchor.Cs].Value);
            return !word.All(char.IsAsciiLetterLower) || VietnameseSyllables.Contains(word) ||
                VietnameseStopWords.Contains(word) ||
                (learned?.TryGetValue(word, out var role) == true && role == LearnedWordRole.Vietnamese);
        }).ToArray();
        if (vietnameseAnchors.Length == 0) return inferred;

        var previousCs = -1;
        var previousVi = -1;
        foreach (var (nextCs, nextVi) in vietnameseAnchors.Append((csWords.Length, viWords.Length)))
        {
            var csStart = previousCs + 1;
            var viStart = previousVi + 1;
            previousCs = nextCs;
            previousVi = nextVi;
            if (csStart == nextCs || viStart == nextVi) continue;

            // A translated span needs evidence beyond unaccented spelling. Short English
            // words in that span can also spell Vietnamese syllables.
            if (!viWords[viStart..nextVi].Any(word => word.Any(ch => char.IsLetter(ch) && ch > 127)) ||
                !csWords[csStart..nextCs].Any(word => !VietnameseSyllables.Contains(word)))
                continue;

            var original = tokens[csStart..nextCs];
            if (original.All(match =>
            {
                var word = LettersOnly(match.Value);
                return word.Length > 0 && word.All(char.IsAsciiLetterLower) &&
                    !match.Value.Any(char.IsDigit) &&
                    !VietnameseStopWords.Contains(word) &&
                    !UnaccentedVietnameseAbbreviations.Contains(word) &&
                    (learned?.TryGetValue(word, out var role) != true || role == LearnedWordRole.English);
            }))
            {
                foreach (var match in original)
                    inferred.Add(match.Index);
            }
        }

        return inferred;
    }

    private static string Tag(
        string raw, HashSet<string> viFolded,
        IReadOnlyDictionary<string, LearnedWordRole>? learned, HashSet<int> inferredEnglish,
        out bool hasUncertainLanguage)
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
        var hasVietnameseLetters = raw.Any(ch => char.IsLetter(ch) && ch > 127);

        foreach (Match match in TokenPattern.Matches(raw))
        {
            builder.Append(raw, last, match.Index - last);

            var tokenLanguage = IsEnglishToken(match.Value, viFolded, learned, firstToken);
            if (inferredEnglish.Contains(match.Index))
                tokenLanguage = true;
            hasUncertainLanguage |= IsUncertainToken(
                match.Value, viFolded, learned, firstToken, hasVietnameseLetters);
            var isEnglish = tokenLanguage ?? (!match.Value.Any(char.IsLetter) && currentIsEnglish == true);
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

    private static bool IsUncertainToken(
        string token, HashSet<string> viFolded,
        IReadOnlyDictionary<string, LearnedWordRole>? learned,
        bool isSentenceStarter, bool hasVietnameseLetters)
    {
        var letters = new string(token.Where(char.IsLetter).ToArray());
        if (letters.Length == 0 || letters.Any(ch => ch > 127)) return false;
        if (learned?.ContainsKey(letters) == true) return false;
        if (UnaccentedVietnameseAbbreviations.Contains(letters)) return true;

        var isNameOrCode = IsNameOrCode(token, letters);
        if (isNameOrCode && viFolded.Contains(letters)) return false;

        // Câu tiếng Anh thuần bắt đầu bằng "The/This..." không cần LLM. Nhưng khi câu có
        // chữ Việt, một từ viết hoa như "My" có thể là tên riêng nên phải đưa ra kiểm tra.
        if (isSentenceStarter && EnglishSentenceStarters.Contains(letters) && !viFolded.Contains(letters))
            return hasVietnameseLetters && char.IsUpper(letters[0]);

        return !ClearEnglishWords.Contains(letters) && (isNameOrCode ||
            (!VietnameseStopWords.Contains(letters) &&
             !(VietnameseSyllables.Contains(letters) && viFolded.Contains(letters))));
    }

    /// <summary>null = dấu câu/số, giữ nguyên ngôn ngữ của đoạn đang chạy.</summary>
    private static bool? IsEnglishToken(
        string token, HashSet<string> viFolded,
        IReadOnlyDictionary<string, LearnedWordRole>? learned,
        bool isSentenceStarter)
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

        if (learned?.TryGetValue(word, out var learnedRole) == true)
        {
            return learnedRole switch
            {
                LearnedWordRole.English => true,
                LearnedWordRole.Vietnamese => false,
                _ => null
            };
        }

        // Viết tắt Việt không dấu: để nó theo ngôn ngữ xung quanh thay vì mặc định tiếng Anh.
        if (UnaccentedVietnameseAbbreviations.Contains(word)) return null;

        // Latin spelling alone is not evidence of English. Names, acronyms, IDs and
        // Vietnamese homographs stay uncertain until a model or reviewer resolves them.
        var isNameOrCode = IsNameOrCode(token, word);
        if (isNameOrCode && viFolded.Contains(word)) return false;
        if (isSentenceStarter && EnglishSentenceStarters.Contains(word) && !viFolded.Contains(word)) return true;

        if (isNameOrCode ||
            (VietnameseSyllables.Contains(word) && !viFolded.Contains(word)))
        {
            return null;
        }

        if (VietnameseStopWords.Contains(word) || (VietnameseSyllables.Contains(word) && viFolded.Contains(word)))
            return false;

        return ClearEnglishWords.Contains(word) ? true : null;
    }

    /// <summary>
    /// Rút lá phiếu từ kết quả LLM cho một segment: mỗi từ chỉ một phiếu, bỏ qua tên mã,
    /// từ điển và trường hợp LLM tự mâu thuẫn. Alignment chỉ là tín hiệu phụ — sai thì
    /// bỏ qua chứ không làm hỏng lần duyệt.
    /// </summary>
    public static IReadOnlyList<(string Word, LearnedWordRole Role)> LlmWordVotes(
        string raw, string tagged, IReadOnlyList<AlignmentItem> alignment)
    {
        var rawTokens = TokenPattern.Matches(raw).Select(match => match.Value).ToArray();
        var taggedTokens = ParseTagged(tagged)
            .SelectMany(span => TokenPattern.Matches(span.Text)
                .Select(match => (Word: match.Value, span.IsEnglish)))
            .ToArray();
        if (rawTokens.Length != taggedTokens.Length) return [];

        var tags = new Dictionary<string, (bool HasEn, bool HasVi)>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        for (var index = 0; index < rawTokens.Length; index++)
        {
            var word = LettersOnly(rawTokens[index]);
            if (word.Length is 0 or > 64) continue;
            if (rawTokens[index].Any(char.IsDigit) || word.Any(ch => ch > 127)) continue;

            if (!tags.TryGetValue(word, out var seen))
            {
                tags[word] = (taggedTokens[index].IsEnglish, !taggedTokens[index].IsEnglish);
                order.Add(word);
            }
            else
            {
                tags[word] = (seen.HasEn || taggedTokens[index].IsEnglish,
                    seen.HasVi || !taggedTokens[index].IsEnglish);
            }
        }

        var relations = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in alignment)
        {
            if (item is null || (item.Source?.Any(char.IsDigit) ?? false)) continue;
            var word = LettersOnly(item.Source ?? string.Empty);
            if (word.Length is 0 or > 64 || word.Any(ch => ch > 127)) continue;
            if (!relations.TryGetValue(word, out var set))
                relations[word] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(item.Relation ?? string.Empty);
        }

        var votes = new List<(string, LearnedWordRole)>(order.Count);
        foreach (var word in order)
        {
            var (hasEn, hasVi) = tags[word];
            relations.TryGetValue(word, out var wordRelations);

            if (wordRelations is { Count: 1 } && wordRelations.Contains("proper_noun"))
            {
                votes.Add((word, LearnedWordRole.Name));
                continue;
            }

            if (wordRelations is { Count: 1 } && wordRelations.Contains("semantic_equivalent"))
            {
                if (hasEn && !hasVi && !IsKnownWord(word))
                    votes.Add((word, LearnedWordRole.English));
                continue;
            }

            if (wordRelations is null && hasVi && !hasEn && !IsKnownWord(word))
                votes.Add((word, LearnedWordRole.Vietnamese));
        }

        return votes;
    }

    private static string LettersOnly(string value) =>
        new(value.Where(char.IsLetter).ToArray());

    private static bool IsKnownWord(string word) =>
        VietnameseStopWords.Contains(word)
        || VietnameseSyllables.Contains(word)
        || EnglishSentenceStarters.Contains(word);

    public static bool LlmRespectsLanguagePolicy(string csRaw, string viRaw, string csTagged,
        IReadOnlyDictionary<string, LearnedWordRole>? learned = null, IReadOnlySet<int>? disputed = null)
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
            var wordRoles = disputed?.Contains(index) == true ? null : learned;
            if (wordRoles?.TryGetValue(input[index], out var role) == true &&
                (role == LearnedWordRole.English && !labeled[index].IsEnglish ||
                 role == LearnedWordRole.Vietnamese && labeled[index].IsEnglish))
                return false;
            if (labeled[index].IsEnglish &&
                IsEnglishToken(input[index], viFolded, wordRoles, index == 0) == false)
                return false;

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

        var viFolded = CodeSwitchText.Tokenize(viRaw)
            .Select(TranscriptComparison.FoldDiacritics)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < actual.Count; index++)
        {
            var letters = new string(actual[index].Word.Where(char.IsLetter).ToArray());
            if (letters.Length > 0 && letters.All(ch => ch <= 127) &&
                (IsNameOrCode(actual[index].Word, letters) ||
                 (VietnameseSyllables.Contains(letters) && !viFolded.Contains(letters))))
            {
                if (actual[index].IsEnglish) return false;
                continue;
            }

            var knownLanguage = IsEnglishToken(actual[index].Word, viFolded, learned: null, isSentenceStarter: index == 0);
            if (knownLanguage is not null && actual[index].IsEnglish != knownLanguage) return false;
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
