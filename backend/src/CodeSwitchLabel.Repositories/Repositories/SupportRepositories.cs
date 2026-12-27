using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Repositories.Repositories;

/// <summary>
/// Đủ để quyết định một token còn dùng được không: tài khoản còn hoạt động, vai chưa đổi, mật khẩu chưa đổi.
/// </summary>
public record UserAuthState(UserStatus Status, RoleName Role, string PasswordHash);

/// <summary>Task chưa xong mà người dùng đang là người nhận.</summary>
public record UserTaskRow(long TaskId, TaskType TaskType, string? Description, WorkTaskStatus Status);

/// <summary>Một dòng bảng Speaker của Admin, kèm số cặp đã duyệt đủ cả hai bản.</summary>
public record SpeakerListRow(
    long UserId,
    string FullName,
    string Email,
    Gender? Gender,
    UserStatus Status,
    int ApprovedPairs);

public interface IUserRepository
{
    /// <summary>So email không phân biệt hoa thường: A@x.com và a@x.com là một người.</summary>
    Task<AppUser?> GetByEmailAsync(string email, CancellationToken ct = default);

    Task<AppUser?> GetByIdAsync(long userId, CancellationToken ct = default);

    /// <summary>Có theo dõi thay đổi, kèm vai và hồ sơ người đọc — dùng khi sửa tài khoản.</summary>
    Task<AppUser?> GetForUpdateAsync(long userId, CancellationToken ct = default);

    Task<List<AppUser>> GetByRoleAsync(RoleName role, CancellationToken ct = default);

    /// <summary><paramref name="sort"/> rỗng (Field = null) là thứ tự mặc định.</summary>
    Task<(IReadOnlyList<AppUser> Items, int Total)> SearchAsync(
        RoleName? role, UserStatus? status, string? keyword,
        int page, int pageSize, SortSpec<UserSortField> sort, CancellationToken ct = default);

    /// <summary>Bảng Speaker của Admin; lọc theo chiến dịch thì chỉ giữ người có cặp đã duyệt trong đợt.</summary>
    Task<(IReadOnlyList<SpeakerListRow> Items, int Total)> SearchSpeakersAsync(
        long? waveId, string? keyword, int page, int pageSize, CancellationToken ct = default);

    Task<bool> EmailExistsAsync(string email, CancellationToken ct = default);

    /// <summary>Gọi ở MỖI request đã đăng nhập, nên chỉ đọc đúng ba cột theo khoá chính.</summary>
    Task<UserAuthState?> GetAuthStateAsync(long userId, CancellationToken ct = default);

    Task<int> CountActiveAdminsAsync(CancellationToken ct = default);

    Task<List<UserTaskRow>> GetOpenTasksAsync(long userId, CancellationToken ct = default);

    Task<Role> GetRoleAsync(RoleName role, CancellationToken ct = default);

    /// <summary>Ghi đè bản đồng ý mới nhất của một người; có file thì cập nhật luôn đường dẫn.</summary>
    Task UpsertConsentAsync(
        long userId, string version, DateTimeOffset acceptedAt,
        string? documentKey, string? documentName, string? signatureKey,
        string? profileSnapshot, CancellationToken ct = default);

    /// <summary>
    /// Phiên bản cam kết này có nội dung thật trong <c>consent_document</c> không.
    ///
    /// <para>
    /// Gọi TRƯỚC <see cref="UpsertConsentAsync"/>: khoá ngoại dưới database (V39) sẽ chặn
    /// phiên bản bịa, nhưng lúc đó lỗi ném ra là lỗi ràng buộc, người dùng nhận 500 thay vì
    /// một câu đọc được.
    /// </para>
    /// </summary>
    Task<bool> ConsentVersionExistsAsync(string version, CancellationToken ct = default);

    /// <summary>
    /// Mã phiên bản cam kết đang hiệu lực; null khi chưa phát hành bản nào.
    ///
    /// <para>
    /// Dùng làm mặc định khi client không khai phiên bản. KHÔNG ghi cứng "v1" ở tầng gọi:
    /// phát hành v2 xong thì mặc định phải đi theo, nếu không client cũ ký mãi vào bản đã lui.
    /// </para>
    /// </summary>
    Task<string?> GetActiveConsentVersionAsync(CancellationToken ct = default);

    void Add(AppUser user);

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public class UserRepository(CodeSwitchLabelDbContext db, InteractiveReads? reads = null) : IUserRepository
{
    public Task<AppUser?> GetByEmailAsync(string email, CancellationToken ct = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        if (reads != null && InteractiveReads.OutsideTransaction(db)) return reads.LoginAsync(normalized, ct);
        return Load().FirstOrDefaultAsync(u => u.Email.ToLower() == normalized, ct);
    }

    public Task<AppUser?> GetByIdAsync(long userId, CancellationToken ct = default) =>
        reads != null && InteractiveReads.OutsideTransaction(db) ? reads.ProfileAsync(userId, ct) :
        Load().FirstOrDefaultAsync(u => u.UserId == userId, ct);

    public async Task<AppUser?> GetForUpdateAsync(long userId, CancellationToken ct = default)
    {
        // SQL thô vì LINQ không diễn đạt được FOR UPDATE (cùng cách ScriptRepository).
        // Câu lệnh chỉ có tác dụng khoá khi caller đang ở trong một transaction.
        var rows = await db.AppUsers
            .FromSqlInterpolated($"SELECT * FROM app_user WHERE user_id = {userId} FOR UPDATE")
            .Include(u => u.Role)
            .Include(u => u.SpeakerProfile)
            .ToListAsync(ct);

        return rows.FirstOrDefault();
    }

    public Task<List<AppUser>> GetByRoleAsync(RoleName role, CancellationToken ct = default) =>
        Load().Where(u => u.Role.RoleName == role).OrderBy(u => u.FullName).ToListAsync(ct);

    public async Task<(IReadOnlyList<AppUser> Items, int Total)> SearchAsync(
        RoleName? role, UserStatus? status, string? keyword,
        int page, int pageSize, SortSpec<UserSortField> sort, CancellationToken ct = default)
    {
        var query = Load();

        if (role.HasValue) query = query.Where(u => u.Role.RoleName == role.Value);
        if (status.HasValue) query = query.Where(u => u.Status == status.Value);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var needle = $"%{keyword.Trim()}%";
            query = query.Where(u => EF.Functions.ILike(u.FullName, needle) || EF.Functions.ILike(u.Email, needle));
        }

        var total = await query.CountAsync(ct);

        // nhánh cuối là thứ tự cũ (họ tên A-Z).
        var ordered = sort.Field switch
        {
            UserSortField.UserId => sort.Descending
                ? query.OrderByDescending(u => u.UserId)
                : query.OrderBy(u => u.UserId),
            UserSortField.FullName => sort.Descending
                ? query.OrderByDescending(u => u.FullName)
                : query.OrderBy(u => u.FullName),
            UserSortField.Email => sort.Descending
                ? query.OrderByDescending(u => u.Email)
                : query.OrderBy(u => u.Email),
            UserSortField.Status => sort.Descending
                ? query.OrderByDescending(u => u.Status)
                : query.OrderBy(u => u.Status),
            UserSortField.Role => sort.Descending
                ? query.OrderByDescending(u => u.Role.RoleName)
                : query.OrderBy(u => u.Role.RoleName),
            UserSortField.CreatedAt => sort.Descending
                ? query.OrderByDescending(u => u.CreatedAt)
                : query.OrderBy(u => u.CreatedAt),
            _ => query.OrderBy(u => u.FullName)
        };

        var items = await ordered
            .ThenBy(u => u.UserId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<(IReadOnlyList<SpeakerListRow> Items, int Total)> SearchSpeakersAsync(
        long? waveId, string? keyword, int page, int pageSize, CancellationToken ct = default)
    {
        var query = db.AppUsers.AsNoTracking()
            .Include(u => u.Role)
            .Include(u => u.SpeakerProfile)
            .Where(u => u.Role.RoleName == RoleName.Speaker);

        var approved = db.Recordings.AsNoTracking()
            .Where(r => r.Status == RecordingStatus.Approved);

        if (waveId.HasValue)
        {
            approved = approved.Where(r => r.Task != null && r.Task.WaveId == waveId.Value);

            // Unique index bảo đảm mỗi (câu, biến thể) chỉ một bản approved, nên nhóm đủ
            // hai dòng nghĩa là đủ cả CS lẫn VI. Ghép theo cả speaker để cặp khác người không lọt.
            var eligible = approved
                .GroupBy(r => new { r.SpeakerId, r.ScriptId })
                .Where(g => g.Count() == 2)
                .Select(g => g.Key.SpeakerId);

            query = query.Where(u => eligible.Contains(u.UserId));
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var needle = $"%{keyword.Trim()}%";
            query = query.Where(u => EF.Functions.ILike(u.FullName, needle) || EF.Functions.ILike(u.Email, needle));
        }

        var total = await query.CountAsync(ct);

        var items = await query
            .OrderBy(u => u.FullName).ThenBy(u => u.UserId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var ids = items.Select(u => u.UserId).ToList();

        // The partial unique index permits one approved take per variant.
        // Count complete scripts in PostgreSQL instead of transferring every take.
        var counts = await approved
            .Where(r => ids.Contains(r.SpeakerId))
            .GroupBy(r => new { r.SpeakerId, r.ScriptId })
            .Where(g => g.Count() == 2)
            .Select(g => new { g.Key.SpeakerId })
            .GroupBy(p => p.SpeakerId)
            .Select(g => new { SpeakerId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(p => p.SpeakerId, p => p.Count, ct);

        return
        (
            [.. items.Select(u => new SpeakerListRow(
                u.UserId, u.FullName, u.Email, u.SpeakerProfile?.Gender, u.Status,
                counts.GetValueOrDefault(u.UserId)))],
            total
        );
    }

    public Task<bool> EmailExistsAsync(string email, CancellationToken ct = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return db.AppUsers.AsNoTracking().AnyAsync(u => u.Email.ToLower() == normalized, ct);
    }

    public Task<UserAuthState?> GetAuthStateAsync(long userId, CancellationToken ct = default) =>
        reads != null && db.Database.CurrentTransaction == null && System.Transactions.Transaction.Current == null
            ? reads.AccountAsync(userId, ct)
            : db.AppUsers.AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => new UserAuthState(u.Status, u.Role.RoleName, u.PasswordHash))
            .FirstOrDefaultAsync(ct);

    public Task<int> CountActiveAdminsAsync(CancellationToken ct = default) =>
        db.AppUsers.AsNoTracking()
            .CountAsync(u => u.Status == UserStatus.Active && u.Role.RoleName == RoleName.Admin, ct);

    public Task<List<UserTaskRow>> GetOpenTasksAsync(long userId, CancellationToken ct = default) =>
        db.TaskAssignments.AsNoTracking()
            .Where(a => a.UserId == userId && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled)
            .Where(a => a.Task.Status == WorkTaskStatus.InProgress)
            .OrderBy(a => a.TaskId)
            .Select(a => new UserTaskRow(a.TaskId, a.Task.TaskType, a.Task.Description, a.Task.Status))
            .ToListAsync(ct);

    public Task<Role> GetRoleAsync(RoleName role, CancellationToken ct = default) =>
        db.Roles.FirstAsync(r => r.RoleName == role, ct);

    public Task<bool> ConsentVersionExistsAsync(string version, CancellationToken ct = default) =>
        db.ConsentDocuments.AsNoTracking().AnyAsync(d => d.Version == version, ct);

    public async Task<string?> GetActiveConsentVersionAsync(CancellationToken ct = default) =>
        await db.ConsentDocuments.AsNoTracking()
            .Where(d => d.IsActive)
            .Select(d => d.Version)
            .FirstOrDefaultAsync(ct);

    public async Task UpsertConsentAsync(
        long userId, string version, DateTimeOffset acceptedAt,
        string? documentKey, string? documentName, string? signatureKey,
        string? profileSnapshot, CancellationToken ct = default)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        // Serialize acceptance even when the user has no consent row yet.
        await db.Database.SqlQuery<long>($"""
            SELECT user_id AS "Value" FROM app_user WHERE user_id = {userId} FOR UPDATE
            """).ToListAsync(ct);
        var consent = await db.UserConsents.FirstOrDefaultAsync(c => c.UserId == userId, ct);

        if (consent is null)
        {
            db.UserConsents.Add(new UserConsent
            {
                UserId = userId,
                Version = version,
                AcceptedAt = acceptedAt,
                DocumentKey = documentKey,
                DocumentName = documentName,
                SignatureKey = signatureKey,
                ProfileSnapshot = profileSnapshot
            });
        }
        else
        {
            var versionChanged = consent.Version != version;
            consent.Version = version;
            consent.AcceptedAt = acceptedAt;
            consent.SignatureKey = signatureKey;
            consent.ProfileSnapshot = profileSnapshot;
            if (documentKey is not null || versionChanged)
            {
                consent.DocumentKey = documentKey;
                consent.DocumentName = documentName;
            }
        }

        if (!string.IsNullOrWhiteSpace(signatureKey)
            && !string.IsNullOrWhiteSpace(profileSnapshot))
        {
            db.UserConsentSignatures.Add(new UserConsentSignature
            {
                UserId = userId,
                Version = version,
                AcceptedAt = acceptedAt,
                SignatureKey = signatureKey,
                ProfileSnapshot = profileSnapshot
            });
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public void Add(AppUser user) => db.AppUsers.Add(user);

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);

    private IQueryable<AppUser> Load() =>
        db.AppUsers.AsNoTracking().Include(u => u.Role).Include(u => u.SpeakerProfile);
}

public interface ISystemConfigRepository
{
    Task<SystemConfig?> GetAsync(string key, CancellationToken ct = default);
    Task<List<SystemConfig>> GetAllAsync(CancellationToken ct = default);
    Task<bool> UpdateValueAsync(string key, string value, long updatedById, CancellationToken ct = default);
}

public class SystemConfigRepository(CodeSwitchLabelDbContext db) : ISystemConfigRepository
{
    public Task<SystemConfig?> GetAsync(string key, CancellationToken ct = default) =>
        db.SystemConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.ConfigKey == key, ct);

    public Task<List<SystemConfig>> GetAllAsync(CancellationToken ct = default) =>
        db.SystemConfigs.AsNoTracking().OrderBy(c => c.ConfigKey).ToListAsync(ct);

    public async Task<bool> UpdateValueAsync(
        string key, string value, long updatedById, CancellationToken ct = default)
    {
        var config = await db.SystemConfigs.FirstOrDefaultAsync(c => c.ConfigKey == key, ct);
        if (config is null) return false;

        config.ConfigValue = value;
        config.UpdatedBy = updatedById;

        // updated_at do trigger trg_system_config_touch của database tự đặt.
        await db.SaveChangesAsync(ct);
        return true;
    }
}

public interface IReasonRepository
{
    Task<List<RejectionReason>> GetRejectionReasonsAsync(bool activeOnly, CancellationToken ct = default);
    Task<List<ScriptErrorReason>> GetScriptErrorReasonsAsync(bool activeOnly, CancellationToken ct = default);
    Task<ScriptErrorReason?> GetScriptErrorReasonByCodeAsync(string code, CancellationToken ct = default);
}

public class ReasonRepository(CodeSwitchLabelDbContext db) : IReasonRepository
{
    public Task<List<RejectionReason>> GetRejectionReasonsAsync(
        bool activeOnly, CancellationToken ct = default) =>
        db.RejectionReasons.AsNoTracking()
            .Where(r => !activeOnly || r.IsActive)
            .OrderBy(r => r.Category).ThenBy(r => r.ReasonCode)
            .ToListAsync(ct);

    public Task<List<ScriptErrorReason>> GetScriptErrorReasonsAsync(
        bool activeOnly, CancellationToken ct = default) =>
        db.ScriptErrorReasons.AsNoTracking()
            .Where(r => !activeOnly || r.IsActive)
            .OrderBy(r => r.SortOrder)
            .ToListAsync(ct);

    public Task<ScriptErrorReason?> GetScriptErrorReasonByCodeAsync(
        string code, CancellationToken ct = default) =>
        db.ScriptErrorReasons.AsNoTracking().FirstOrDefaultAsync(r => r.ReasonCode == code, ct);
}

/// <summary>
/// Đọc bốn view thống kê có sẵn trong lược đồ. Không tự tính lại trong C#:
/// con số trên dashboard và con số trong báo cáo SQL phải là một.
/// </summary>
public interface IStatisticsRepository
{
    Task<DashboardSummary> GetDashboardAsync(CancellationToken ct = default);
    Task<List<SpeakerPerformance>> GetSpeakerPerformanceAsync(CancellationToken ct = default);
    Task<List<ReviewerPerformance>> GetReviewerPerformanceAsync(CancellationToken ct = default);
    Task<List<RejectionReasonStat>> GetRejectionStatsAsync(CancellationToken ct = default);
}

public class StatisticsRepository(CodeSwitchLabelDbContext db) : IStatisticsRepository
{
    /// <remarks>
    /// <c>v_dashboard_summary</c> chỉ gồm các truy vấn con đếm số, không có FROM và không GROUP BY,
    /// nên luôn trả đúng một dòng. Dùng <c>Single</c> để nói rõ điều đó; <c>First</c> làm EF cảnh báo
    /// "lấy một dòng mà không sắp xếp", vì nó không biết khung nhìn này chỉ có một dòng.
    /// </remarks>
    public Task<DashboardSummary> GetDashboardAsync(CancellationToken ct = default) =>
        db.DashboardSummary.AsNoTracking().SingleAsync(ct);

    public Task<List<SpeakerPerformance>> GetSpeakerPerformanceAsync(CancellationToken ct = default) =>
        db.SpeakerPerformance.AsNoTracking()
            .OrderByDescending(s => s.Recordings).ThenBy(s => s.FullName)
            .ToListAsync(ct);

    public Task<List<ReviewerPerformance>> GetReviewerPerformanceAsync(CancellationToken ct = default) =>
        db.ReviewerPerformance.AsNoTracking()
            .OrderByDescending(r => r.ReviewsDone).ThenBy(r => r.FullName)
            .ToListAsync(ct);

    public Task<List<RejectionReasonStat>> GetRejectionStatsAsync(CancellationToken ct = default) =>
        db.RejectionReasonStats.AsNoTracking()
            .OrderByDescending(r => r.TimesUsed)
            .ToListAsync(ct);
}
