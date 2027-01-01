using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Implementations;

// Conservative fallback for copied English terms. Never replace an actual
// translation, infer that a name is English, or edit a stored transcript.
internal static class VideoTranslations
{
    private static readonly Dictionary<string, string> Glossary = new(StringComparer.Ordinal)
    {
        ["relax"] = "thư giãn", ["chill"] = "thư thái", ["review"] = "đánh giá",
        ["travel"] = "đi du lịch", ["planning"] = "lập kế hoạch", ["gender"] = "giới tính",
        ["agenda"] = "lịch trình", ["tour"] = "chuyến tham quan", ["summer"] = "mùa hè",
        ["camp"] = "trại", ["summer camp"] = "trại hè", ["travel light"] = "đi du lịch gọn nhẹ",
        ["zip line"] = "đu dây cáp", ["check in"] = "làm thủ tục",
        ["upload"] = "tải lên", ["download"] = "tải xuống", ["deadline"] = "hạn chót",
        ["email"] = "thư điện tử", ["file"] = "tệp", ["software"] = "phần mềm",
        ["website"] = "trang web", ["feedback"] = "phản hồi", ["meeting"] = "cuộc họp"
    };

    internal static TranslationSuggestion[] Suggest(string text, IReadOnlyList<AlignmentItem>? alignment)
    {
        if (alignment is not { Count: > 0 }) return [];
        var context = " " + LabelingPipeline.Normalize(text).ToLowerInvariant() + " ";
        var suggestions = new List<TranslationSuggestion>();
        foreach (var item in alignment.DistinctBy(a => a.Source, StringComparer.OrdinalIgnoreCase))
        {
            var source = item.Source.Trim();
            if (!source.Equals(item.Target?.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            // "ở gender" can be a split recognition of "agenda". Require
            // itinerary context and ask the reviewer to check the audio.
            if (source == "gender" && context.Contains(" hành trình ở gender ", StringComparison.Ordinal))
            {
                suggestions.Add(new(source, "lịch trình", "ở gender", "agenda"));
                continue;
            }
            var target = source switch
            {
                "light" when context.Contains(" travel light ", StringComparison.Ordinal) => "gọn nhẹ",
                "planning" when context.Contains(" quy hoạch ", StringComparison.Ordinal) => "quy hoạch",
                "review" when context.Contains(" đọc review ", StringComparison.Ordinal) => "bài đánh giá",
                _ => Glossary.GetValueOrDefault(source)
            };
            if (target is not null) suggestions.Add(new(source, target));
        }
        return suggestions.ToArray();
    }

    internal static AlignmentItem[] Apply(IReadOnlyList<AlignmentItem> alignment, TranslationSuggestion[] suggestions)
    {
        var bySource = suggestions.ToDictionary(x => x.Source, StringComparer.Ordinal);
        return alignment.Select(item => bySource.TryGetValue(item.Source, out var hint) &&
            item.Source.Equals(item.Target, StringComparison.OrdinalIgnoreCase)
            ? item with { Source = hint.Replacement ?? item.Source, Target = hint.Target, Relation = "semantic_equivalent" }
            : item).ToArray();
    }
}
