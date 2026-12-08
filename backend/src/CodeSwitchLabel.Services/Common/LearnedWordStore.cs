using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Common;

/// <summary>
/// Đọc vai trò đã học và ghi phiếu LLM được Reviewer xác nhận vào <c>learned_word</c>.
/// Mỗi video chỉ ghi tối đa một phiếu cho mỗi từ.
/// </summary>
internal static class LearnedWordStore
{
    public static async Task<IReadOnlyDictionary<string, LearnedWordRole>> LoadDictionaryAsync(
        CodeSwitchLabelDbContext db, CancellationToken ct)
    {
        var rows = await db.LearnedWords.AsNoTracking()
            .Where(word => word.ViVotes >= 2 || word.EnVotes >= 2 || word.NameVotes >= 2)
            .ToListAsync(ct);

        var learned = new Dictionary<string, LearnedWordRole>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var total = row.ViVotes + row.EnVotes + row.NameVotes;
            if (row.ViVotes >= 2 && row.ViVotes * 2 > total)
                learned[row.Word] = LearnedWordRole.Vietnamese;
            else if (row.EnVotes >= 2 && row.EnVotes * 2 > total)
                learned[row.Word] = LearnedWordRole.English;
            else if (row.NameVotes >= 2 && row.NameVotes * 2 > total)
                learned[row.Word] = LearnedWordRole.Name;
        }

        return learned;
    }

    public static async Task RecordAsync(
        CodeSwitchLabelDbContext db,
        IReadOnlyList<(string Word, LearnedWordRole Role)> votes,
        CancellationToken ct)
    {
        if (votes.Count == 0) return;

        // Mỗi video chỉ đáng một phiếu mỗi từ. Vai trò mâu thuẫn trong cùng video thì
        // bỏ phiếu đó, tránh một lần gán nhãn sai tự đạt đủ hai phiếu học.
        var votesByWord = votes
            .GroupBy(vote => vote.Word, StringComparer.OrdinalIgnoreCase)
            .Select(group => (
                Word: group.Key.ToLowerInvariant(),
                Roles: group.Select(vote => vote.Role).Distinct().ToArray()))
            .Where(item => item.Roles.Length == 1)
            .ToArray();

        var words = votesByWord.Select(item => item.Word).ToArray();
        var viVotes = votesByWord
            .Select(item => item.Roles[0] == LearnedWordRole.Vietnamese ? 1 : 0).ToArray();
        var enVotes = votesByWord
            .Select(item => item.Roles[0] == LearnedWordRole.English ? 1 : 0).ToArray();
        var nameVotes = votesByWord
            .Select(item => item.Roles[0] == LearnedWordRole.Name ? 1 : 0).ToArray();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO learned_word (word, vi_votes, en_votes, name_votes)
            SELECT word, vi_votes, en_votes, name_votes
            FROM unnest({words}, {viVotes}, {enVotes}, {nameVotes})
                AS vote(word, vi_votes, en_votes, name_votes)
            ON CONFLICT (word) DO UPDATE SET
                vi_votes = learned_word.vi_votes + EXCLUDED.vi_votes,
                en_votes = learned_word.en_votes + EXCLUDED.en_votes,
                name_votes = learned_word.name_votes + EXCLUDED.name_votes,
                updated_at = now()
            """, ct);
    }
}
