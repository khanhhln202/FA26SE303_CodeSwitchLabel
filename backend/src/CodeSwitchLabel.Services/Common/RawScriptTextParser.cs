using System.Text;

namespace CodeSwitchLabel.Services.Common;

/// <summary>Một cặp câu thô: dòng câu trộn Việt–Anh, rồi dòng câu thuần Việt tương đương.</summary>
internal record RawScriptPair(string Cs, string Vi);

/// <summary>
/// Đọc file .txt: mỗi cặp đúng hai dòng không rỗng, dòng chẵn là câu trộn, dòng lẻ là câu thuần Việt.
/// Dòng trống bị bỏ qua. Mỗi câu phải kết thúc bằng dấu chấm, chấm than hoặc dấu hỏi
/// để phát hiện file bị cắt giữa câu.
/// </summary>
internal static class RawScriptTextParser
{
    public static async Task<List<RawScriptPair>> ParseAsync(Stream file, CancellationToken ct, int cap = int.MaxValue)
    {
        using var reader = new StreamReader(
            file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var lines = new List<(int Number, string Text)>();
        for (var number = 1; await reader.ReadLineAsync(ct) is { } rawLine; number++)
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (line.Length < 2 || line[^1] is not ('.' or '!' or '?'))
            {
                throw new UnprocessableException(
                    "invalid_text_format",
                    $"Dòng {number} phải là một câu hoàn chỉnh kết thúc bằng dấu chấm, chấm than hoặc dấu hỏi.");
            }

            lines.Add((number, line));
            if (lines.Count / 2 > cap)
                throw new UnprocessableException(
                    "import_too_large", $"File có hơn {cap} câu, vượt giới hạn {cap} câu mỗi lần nhập.");
        }

        if (lines.Count == 0)
        {
            throw new UnprocessableException("empty_file", "File không có câu nào để nhập.");
        }

        if (lines.Count % 2 != 0)
        {
            throw new UnprocessableException(
                "invalid_text_format",
                $"Dòng {lines[^1].Number} thiếu câu thuần Việt đi kèm; mỗi cặp gồm hai dòng liên tiếp.");
        }

        var pairCount = lines.Count / 2;
        var pairs = new List<RawScriptPair>(pairCount);

        for (var i = 0; i < lines.Count; i += 2)
        {
            pairs.Add(new RawScriptPair(lines[i].Text, lines[i + 1].Text));
        }

        return pairs;
    }
}
