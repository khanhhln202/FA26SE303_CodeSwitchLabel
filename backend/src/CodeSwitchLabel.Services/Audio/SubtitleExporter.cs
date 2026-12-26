using System.Globalization;
using CodeSwitchLabel.Repositories.Entities;

namespace CodeSwitchLabel.Services.Audio;

internal static class SubtitleExporter
{
    internal static string Format(IReadOnlyList<SourceSegment> segments, bool vtt)
    {
        var lines = new List<string>();
        if (vtt) lines.AddRange(["WEBVTT", string.Empty]);
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (!vtt) lines.Add((i + 1).ToString(CultureInfo.InvariantCulture));
            lines.Add($"{FormatTimestamp(segment.StartSec, vtt)} --> {FormatTimestamp(segment.EndSec, vtt)}");
            lines.Add(segment.Text);
            lines.Add(string.Empty);
        }
        return string.Join("\n", lines);
    }

    private static string FormatTimestamp(decimal seconds, bool vtt)
    {
        var milliseconds = decimal.ToInt64(decimal.Round(seconds * 1000, 0));
        var hours = milliseconds / 3_600_000;
        var minutes = milliseconds / 60_000 % 60;
        var remainder = milliseconds % 60_000;
        var separator = vtt ? '.' : ',';
        return $"{hours:00}:{minutes:00}:{remainder / 1000:00}{separator}{remainder % 1000:000}";
    }
}
