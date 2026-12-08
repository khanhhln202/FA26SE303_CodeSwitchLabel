using System.Text.Json;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Reviews;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Implementations;

public sealed class SourceVideoQualityService(
    CodeSwitchLabelDbContext db,
    ILabelingService labeling) : ISourceVideoQualityService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public SourceVideoQualityChecklistDto GetChecklist() =>
        new(SourceVideoQualityChecklist.CurrentVersion, SourceVideoQualityChecklist.Items);

    public async Task<SourceVideoQualitySummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        var saved = await db.SourceVideos.AsNoTracking()
            .Where(video => video.QualityChecklistVersion == SourceVideoQualityChecklist.CurrentVersion &&
                            video.QualityChecklistResults != null)
            .Select(video => video.QualityChecklistResults!)
            .ToListAsync(ct);

        var parsed = saved.Select(ParseChecklist).Where(result => result is not null).ToArray();
        var criteria = SourceVideoQualityChecklist.Items.Select(item =>
        {
            var answers = parsed
                .Select(result => result!.TryGetValue(item.Id, out var value) ? value : null)
                .ToArray();
            return new SourceVideoQualityCriterionSummaryDto(
                item.Id,
                item.Title,
                answers.Count(value => value == true),
                answers.Count(value => value == false),
                answers.Count(value => value is null));
        }).ToArray();

        return new SourceVideoQualitySummaryDto(SourceVideoQualityChecklist.CurrentVersion, parsed.Length, criteria);
    }

    public async Task<SourceVideoLabelEvaluationDto> EvaluateAsync(
        SourceVideoLabelEvaluationRequest request, CancellationToken ct = default)
    {
        if (request.Examples.Count is < 1 or > 200)
            throw new UnprocessableException("source_label_evaluation_size", "Tập đánh giá cần từ 1 đến 200 câu.");

        var validated = request.Examples.Select(ValidateExample).ToArray();
        var llmTags = await labeling.TagVideoSegmentsAsync(
            request.Examples.Select(example => example.Text).ToArray(), ct);
        var rows = validated.Select((example, index) => example with
        {
            Llm = ParseTagged(request.Examples[index].Text, llmTags[index].Tagged, "llm"),
            Rules = ParseTagged(
                request.Examples[index].Text,
                RuleBasedLabeler.Label(request.Examples[index].Text, string.Empty).CsTagged,
                "rule")
        }).ToArray();

        return new SourceVideoLabelEvaluationDto(
            rows.Length,
            rows.Sum(row => row.Gold.Tokens.Length),
            Kappa(rows),
            Metrics("llm", rows, row => row.Llm),
            Metrics("rule_baseline", rows, row => row.Rules),
            new[] { "vietnamese", "english", "mixed", "ambiguous" }
                .Select(group => Metrics(group, rows.Where(row => Group(row) == group).ToArray(), row => row.Llm))
                .Where(metric => metric.Segments > 0)
                .ToArray());
    }

    private static EvaluationRow ValidateExample(SourceVideoLabelEvaluationExample example)
    {
        if (string.IsNullOrWhiteSpace(example.Text))
            throw new UnprocessableException("source_label_evaluation_text_empty", "Tập đánh giá có câu rỗng.");

        return new EvaluationRow(
            ParseTagged(example.Text, example.GoldTaggedText, "gold"),
            ParseTagged(example.Text, example.SecondReviewerTaggedText, "second_reviewer"),
            example.IsAmbiguous);
    }

    private static TaggedTokens ParseTagged(string source, string tagged, string field)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tagged))
                throw new FormatException("Nhãn không được để trống.");
            if (!string.Equals(CodeSwitchText.Strip(tagged), CollapseSpaces(source), StringComparison.Ordinal))
                throw new FormatException("Văn bản sau khi bỏ nhãn không khớp câu gốc.");

            var tokens = new List<string>();
            var labels = new List<string>();
            foreach (var span in CodeSwitchText.Parse(tagged))
            {
                var language = span.IsEnglish ? "en" : "vi";
                foreach (var token in CodeSwitchText.Tokenize(span.Text))
                {
                    tokens.Add(token);
                    labels.Add(language);
                }
            }

            if (tokens.Count == 0) throw new FormatException("Không có từ được gán nhãn.");
            return new TaggedTokens(tokens.ToArray(), labels.ToArray());
        }
        catch (FormatException ex)
        {
            throw new UnprocessableException(
                "source_label_evaluation_invalid",
                $"Nhãn {field} không hợp lệ: {ex.Message}");
        }
    }

    private static SourceVideoLabelGroupMetric Metrics(
        string group, IReadOnlyList<EvaluationRow> rows, Func<EvaluationRow, TaggedTokens> predicted)
    {
        if (rows.Count == 0)
            return new SourceVideoLabelGroupMetric(group, 0, 0, 0, 0, []);

        var counts = new Dictionary<string, (int Tp, int Fp, int Fn, int Support)>
        {
            ["vi"] = default,
            ["en"] = default
        };
        var exact = 0;
        var tokenCount = 0;

        foreach (var row in rows)
        {
            var expected = row.Gold;
            var actual = predicted(row);
            if (!expected.Tokens.SequenceEqual(actual.Tokens, StringComparer.Ordinal))
                throw new UnprocessableException(
                    "source_label_evaluation_tokens_mismatch",
                    "Mô hình đã làm thay đổi nội dung khi gán nhãn.");

            tokenCount += expected.Tokens.Length;
            if (expected.Labels.SequenceEqual(actual.Labels, StringComparer.Ordinal)) exact++;

            for (var i = 0; i < expected.Labels.Length; i++)
            {
                var gold = counts[expected.Labels[i]];
                counts[expected.Labels[i]] = (gold.Tp, gold.Fp, gold.Fn, gold.Support + 1);

                if (expected.Labels[i] == actual.Labels[i])
                {
                    gold = counts[expected.Labels[i]];
                    counts[expected.Labels[i]] = (gold.Tp + 1, gold.Fp, gold.Fn, gold.Support);
                }
                else
                {
                    var expectedCount = counts[expected.Labels[i]];
                    counts[expected.Labels[i]] = (expectedCount.Tp, expectedCount.Fp, expectedCount.Fn + 1, expectedCount.Support);
                    var actualCount = counts[actual.Labels[i]];
                    counts[actual.Labels[i]] = (actualCount.Tp, actualCount.Fp + 1, actualCount.Fn, actualCount.Support);
                }
            }
        }

        var byLanguage = counts.Select(pair =>
        {
            var precision = Ratio(pair.Value.Tp, pair.Value.Tp + pair.Value.Fp);
            var recall = Ratio(pair.Value.Tp, pair.Value.Tp + pair.Value.Fn);
            var f1 = precision + recall == 0 ? 0 : Round(2 * precision * recall / (precision + recall));
            return new SourceVideoLabelLanguageMetric(pair.Key, pair.Value.Support, precision, recall, f1);
        }).ToArray();

        return new SourceVideoLabelGroupMetric(
            group, rows.Count, tokenCount,
            Round(byLanguage.Average(metric => metric.F1)),
            Round((decimal)exact / rows.Count),
            byLanguage);
    }

    private static decimal Kappa(IReadOnlyList<EvaluationRow> rows)
    {
        var gold = new int[2];
        var second = new int[2];
        var agreed = 0;
        var total = 0;

        foreach (var row in rows)
        {
            if (!row.Gold.Tokens.SequenceEqual(row.Second.Tokens, StringComparer.Ordinal))
                throw new UnprocessableException(
                    "source_label_evaluation_tokens_mismatch",
                    "Hai bộ gán nhãn không có cùng nội dung token hóa.");

            for (var i = 0; i < row.Gold.Labels.Length; i++)
            {
                var goldIndex = row.Gold.Labels[i] == "en" ? 1 : 0;
                var secondIndex = row.Second.Labels[i] == "en" ? 1 : 0;
                gold[goldIndex]++;
                second[secondIndex]++;
                if (goldIndex == secondIndex) agreed++;
                total++;
            }
        }

        if (total == 0) return 0;
        var observed = (decimal)agreed / total;
        var expected = ((decimal)gold[0] * second[0] + (decimal)gold[1] * second[1]) /
                       ((decimal)total * total);
        return expected == 1 ? (observed == 1 ? 1 : 0) : Round((observed - expected) / (1 - expected));
    }

    private static string Group(EvaluationRow row)
    {
        if (row.IsAmbiguous) return "ambiguous";
        var labels = row.Gold.Labels.Distinct(StringComparer.Ordinal).Count();
        if (labels > 1) return "mixed";
        return row.Gold.Labels[0] == "en" ? "english" : "vietnamese";
    }

    private static decimal Ratio(int numerator, int denominator) =>
        denominator == 0 ? 0 : Round((decimal)numerator / denominator);

    private static decimal Round(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    private static string CollapseSpaces(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static Dictionary<string, bool?>? ParseChecklist(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, bool?>>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    private sealed record TaggedTokens(string[] Tokens, string[] Labels);
    private sealed record EvaluationRow(TaggedTokens Gold, TaggedTokens Second, bool IsAmbiguous)
    {
        public TaggedTokens Llm { get; init; } = new([], []);
        public TaggedTokens Rules { get; init; } = new([], []);
    }
}
