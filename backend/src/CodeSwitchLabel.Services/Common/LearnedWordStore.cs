using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Common;

/// <summary>
/// Ghi phiếu vai trò từ LLM vào bảng <c>learned_word</c>. Gọi một lần cho mỗi lượt
/// gán nhãn (một video hoặc một cặp câu) để mỗi từ chỉ nhận tối đa một phiếu.
/// </summary>
internal static class LearnedWordStore
{
    public static async Task RecordAsync(
        CodeSwitchLabelDbContext db,
        IReadOnlyList<(string Word, LearnedWordRole Role)> votes,
        CancellationToken ct)
    {
        if (votes.Count == 0) return;

        // Một lượt LLM chỉ đáng một phiếu mỗi từ. Vai trò mâu thuẫn trong cùng lượt thì
        // bỏ phiếu đó, tránh một lần gán nhãn sai tự đạt đủ hai phiếu học.
        var votesByWord = votes
            .GroupBy(vote => vote.Word, StringComparer.OrdinalIgnoreCase)
            .Select(group => (
                Word: group.Key.ToLowerInvariant(),
                Roles: group.Select(vote => vote.Role).Distinct().ToArray()))
            .Where(item => item.Roles.Length == 1)
            .ToArray();

        foreach (var (word, roles) in votesByWord)
        {
            var vi = roles[0] == LearnedWordRole.Vietnamese ? 1 : 0;
            var en = roles[0] == LearnedWordRole.English ? 1 : 0;
            var name = roles[0] == LearnedWordRole.Name ? 1 : 0;

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO learned_word (word, vi_votes, en_votes, name_votes)
                VALUES ({word}, {vi}, {en}, {name})
                ON CONFLICT (word) DO UPDATE SET
                    vi_votes = learned_word.vi_votes + EXCLUDED.vi_votes,
                    en_votes = learned_word.en_votes + EXCLUDED.en_votes,
                    name_votes = learned_word.name_votes + EXCLUDED.name_votes,
                    updated_at = now()
                """, ct);
        }
    }
}
