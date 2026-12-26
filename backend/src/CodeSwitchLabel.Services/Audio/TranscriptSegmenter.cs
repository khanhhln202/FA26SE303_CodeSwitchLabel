using System.Text.RegularExpressions;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Services.Common;

namespace CodeSwitchLabel.Services.Audio;

internal static class TranscriptSegmenter
{
    /// <summary>Dấu kết câu, kèm ngoặc kép/ngoặc đóng dính ngay sau dấu.</summary>
    private static readonly Regex SentenceEnd =
        new(@"[.!?…][""'”’)\]]*$", RegexOptions.Compiled);

    /// <summary>Tách câu trong text ASR khi nhà cung cấp không trả mốc thời gian từng từ.</summary>
    private static readonly Regex SentenceBreak =
        new(@"(?<=[.!?…][""'”’)\]]*)\s+", RegexOptions.Compiled);

    /// <summary>Viết tắt hay gặp trong hội thoại vi/en — dấu chấm ở đây không kết câu.</summary>
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr.", "mrs.", "ms.", "dr.", "prof.", "sr.", "jr.", "st.", "vs.", "etc.",
        "e.g.", "i.e.", "ts.", "ths.", "pgs.", "gs.", "ks.", "tp.", "q."
    };

    internal static List<SourceSegment> BuildSegments(AsrTranscript transcript, decimal duration)
    {
        if (duration <= 0)
        {
            throw new UnprocessableException(
                "source_duration_invalid", "Âm thanh tải về không có thời lượng hợp lệ.");
        }

        var asrSegments = new List<SourceSegment>();

        foreach (var item in transcript.Segments.OrderBy(s => s.StartSec).ThenBy(s => s.EndSec))
        {
            var start = Math.Round(Math.Max(0, item.StartSec), 3);
            var end = Math.Round(Math.Min(item.EndSec, duration), 3);

            if (string.IsNullOrWhiteSpace(item.Text)) continue;
            if (end <= start)
            {
                throw new UnprocessableException(
                    "source_timestamp_invalid", "ASR trả về segment có mốc thời gian không hợp lệ.");
            }

            if (asrSegments.Count > 0 && start < asrSegments[^1].EndSec)
            {
                throw new UnprocessableException(
                    "source_segments_overlap", "ASR trả về các segment bị chồng thời gian.");
            }

            if (asrSegments.Count == 15000)
            {
                throw new UnprocessableException(
                    "source_segments_too_many", "ASR trả về quá 15000 segment cho một video.");
            }

            asrSegments.Add(new SourceSegment
            {
                Position = asrSegments.Count + 1,
                StartSec = start,
                EndSec = end,
                Text = item.Text.Trim()
            });
        }

        if (asrSegments.Count == 0)
        {
            throw new UnprocessableException(
                "source_timed_transcript_missing",
                "ASR không trả về segment có timestamp; không thể gán toàn bộ video thành một câu.");
        }

        var words = transcript.Words ?? [];
        var segments = words.Count > 0 ? FromWords(words, duration) : [];
        // Providers may omit individual words or return unusable times. Compare the
        // usable output with the timed cues before trusting the word-level split.
        if (segments.Count == 0 || !Tokens(segments).SequenceEqual(Tokens(asrSegments), StringComparer.OrdinalIgnoreCase))
            segments = FromAsrSegments(asrSegments);

        // Attach very short fragments only to nearby speech, never across a long silence.
        for (var i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (s.EndSec - s.StartSec >= 1) continue;
            var left = i > 0 && CanJoin(segments[i - 1], s) ? i - 1 : i;
            if (left == i && (i + 1 == segments.Count || !CanJoin(s, segments[i + 1]))) continue;
            segments[left].Text += " " + segments[left + 1].Text;
            segments[left].EndSec = segments[left + 1].EndSec;
            segments.RemoveAt(left + 1);
            i = left - 1;
        }
        SourceCorpusRules.CheckSegmentLimit(segments.Count);
        for (var i = 0; i < segments.Count; i++) segments[i].Position = i + 1;
        return segments;

        static IEnumerable<string> Tokens(IEnumerable<SourceSegment> rows) =>
            rows.SelectMany(s => s.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Select(token => string.Concat(token.Where(c => !char.IsPunctuation(c))))
                .Where(token => token.Length > 0);

        static bool CanJoin(SourceSegment a, SourceSegment b) =>
            b.StartSec - a.EndSec < SilenceSeconds && b.EndSec - a.StartSec <= MaxSegmentSeconds;
    }

    private const decimal SilenceSeconds = 0.5m;
    private const decimal MaxSegmentSeconds = 15m;

    /// <summary>
    /// Mỗi câu một segment. Mốc thời gian lấy từ mốc từng từ của ASR, nên câu có thể
    /// vắt qua nhiều segment ASR mà vẫn cắt đúng chỗ.
    /// </summary>
    private static List<SourceSegment> FromWords(IReadOnlyList<AsrWord> words, decimal duration)
    {
        var ordered = words
            .Select(word => new AsrWord(
                Math.Round(Math.Max(0, word.StartSec), 3),
                Math.Round(Math.Min(word.EndSec, duration), 3),
                word.Text.Trim()))
            .Where(word => word.Text.Length > 0 && word.EndSec > word.StartSec)
            .OrderBy(word => word.StartSec)
            .ThenBy(word => word.EndSec)
            .ToList();

        var segments = new List<SourceSegment>();
        var current = new List<AsrWord>();
        decimal previousEnd = 0;

        foreach (var word in ordered)
        {
            if (current.Count > 0)
            {
                var last = current[^1];
                var elapsed = last.EndSec - current[0].StartSec;
                var naturalBreak = word.StartSec - last.EndSec >= 0.4m ||
                    last.Text.EndsWith(',') || last.Text.EndsWith(';') || last.Text.EndsWith('，');
                if (word.StartSec - last.EndSec >= SilenceSeconds ||
                    word.EndSec - current[0].StartSec > MaxSegmentSeconds ||
                    (elapsed >= 10m && naturalBreak))
                    AddSentence();
            }
            current.Add(word);
            if (EndsSentence(word.Text)) AddSentence();
        }

        if (current.Count > 0) AddSentence();
        return segments;

        void AddSentence()
        {
            var start = Math.Max(current[0].StartSec, previousEnd);
            // An anomalously long single word has no internal timestamp to split on.
            var end = Math.Min(current[^1].EndSec, start + MaxSegmentSeconds);

            if (end <= start)
            {
                end = Math.Min(start + 0.001m, duration);
                if (end <= start)
                {
                    current.Clear();
                    return;
                }
            }

            segments.Add(new SourceSegment
            {
                Position = segments.Count + 1,
                StartSec = start,
                EndSec = end,
                Text = string.Join(" ", current.Select(word => word.Text))
            });
            previousEnd = end;
            current.Clear();
        }
    }

    /// <summary>
    /// Dự phòng khi ASR không trả mốc từng từ: tách text từng segment ASR theo dấu câu,
    /// chia thời lượng theo số ký tự. Mốc là ước lượng, Reviewer chỉnh lại nếu cần.
    /// </summary>
    private static List<SourceSegment> FromAsrSegments(IReadOnlyList<SourceSegment> asrSegments)
    {
        var segments = new List<SourceSegment>();
        var group = new List<SourceSegment>();

        foreach (var asrSegment in asrSegments)
        {
            if (group.Count > 0 && (asrSegment.StartSec - group[^1].EndSec >= SilenceSeconds ||
                                    asrSegment.EndSec - group[0].StartSec > MaxSegmentSeconds))
                AddGroup();
            group.Add(asrSegment);
            var elapsed = group[^1].EndSec - group[0].StartSec;
            if (EndsSentence(group[^1].Text) || elapsed >= MaxSegmentSeconds)
                AddGroup();
        }

        if (group.Count > 0) AddGroup();
        return segments;

        void AddGroup()
        {
            var sentences = SplitSentences(string.Join(" ", group.Select(segment => segment.Text.Trim())));
            var totalChars = sentences.Sum(sentence => sentence.Length);
            var consumed = 0;
            var cursor = group[0].StartSec;

            for (var i = 0; i < sentences.Count; i++)
            {
                consumed += sentences[i].Length;
                var end = i == sentences.Count - 1
                    ? group[^1].EndSec
                    : Math.Round(
                        group[0].StartSec +
                        (group[^1].EndSec - group[0].StartSec) * consumed / totalChars, 3);

                if (end <= cursor) end = Math.Min(cursor + 0.001m, group[^1].EndSec);
                if (end <= cursor) continue;

                if (end - cursor > MaxSegmentSeconds)
                {
                    // Without word timestamps, estimate boundaries within this sentence only.
                    var tokens = sentences[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var step = (end - cursor) / tokens.Length;
                    var estimated = tokens.Select((text, index) => new AsrWord(
                        cursor + index * step, cursor + (index + 1) * step, text)).ToList();
                    segments.AddRange(FromWords(estimated, end));
                    cursor = end;
                    continue;
                }

                segments.Add(new SourceSegment
                {
                    Position = segments.Count + 1,
                    StartSec = cursor,
                    EndSec = end,
                    Text = sentences[i]
                });
                cursor = end;
            }

            group.Clear();
        }
    }

    private static List<string> SplitSentences(string text)
    {
        var parts = SentenceBreak.Split(text)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .ToList();

        // "Mr. Smith" bị regex cắt sau "Mr." — gộp lại khi từ cuối là viết tắt.
        for (var i = parts.Count - 2; i >= 0; i--)
        {
            var lastWord = parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (lastWord is null || !IsAbbreviation(lastWord)) continue;

            parts[i] = parts[i] + " " + parts[i + 1];
            parts.RemoveAt(i + 1);
        }

        return parts;
    }

    private static bool EndsSentence(string text) =>
        SentenceEnd.IsMatch(text) && !IsAbbreviation(text);

    private static bool IsAbbreviation(string text)
    {
        var word = text.Trim().TrimEnd('"', '\'', '”', '’', ')', ']', '}');
        return word.EndsWith('.') && Abbreviations.Contains(word);
    }
}
