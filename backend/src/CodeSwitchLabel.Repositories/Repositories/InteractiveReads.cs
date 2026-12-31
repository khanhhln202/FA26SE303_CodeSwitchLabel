using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CodeSwitchLabel.Repositories.Repositories;

/// <summary>Group simultaneous lookups without caching account state or sharing request contexts.</summary>
public sealed class InteractiveReads(IServiceScopeFactory scopes, NpgsqlDataSource source)
{
    private readonly ReadBatch<long, UserAuthState?> accounts = new(async (ids, ct) =>
    {
        // One current database snapshot per batch, including duplicate and missing users.
        // Preserve the input ordinal so auth state cannot be attributed to a different caller.
        await using var cmd = source.CreateCommand("""
            SELECT input.ord, u.status, r.role_name, u.password_hash
            FROM unnest($1::bigint[]) WITH ORDINALITY AS input(id,ord)
            JOIN app_user u ON u.user_id = input.id
            JOIN role r ON r.role_id = u.role_id
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = ids });
        var states = new UserAuthState?[ids.Length];
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var index = checked((int)reader.GetInt64(0) - 1);
            states[index] = new UserAuthState(reader.GetFieldValue<UserStatus>(1),
                CodeSwitchLabelDbContext.ParseRole(reader.GetString(2)), reader.GetString(3));
        }
        return states;
    }, capacity: 128);

    public Task<UserAuthState?> AccountAsync(long id, CancellationToken ct) => accounts.Read(id, ct);

    public static bool OutsideTransaction(CodeSwitchLabelDbContext db) =>
        db.Database.CurrentTransaction is null && System.Transactions.Transaction.Current is null;

    private readonly ReadBatch<long, AppUser?> profiles = new(async (ids, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var rows = await db.AppUsers.AsNoTracking().Include(u => u.Role).Include(u => u.SpeakerProfile)
            .Where(u => ids.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, ct);
        return ids.Select(id => rows.GetValueOrDefault(id)).ToArray();
    }, uniqueKeys: true);

    public Task<AppUser?> ProfileAsync(long id, CancellationToken ct) => profiles.Read(id, ct);

    private readonly ReadBatch<string, AppUser?> logins = new(async (emails, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var rows = await db.AppUsers.AsNoTracking().Include(u => u.Role).Include(u => u.SpeakerProfile)
            .Where(u => emails.Contains(u.Email.ToLower()))
            .Select(u => new { Key = u.Email.ToLower(), User = u })
            .ToListAsync(ct);
        var lookup = rows.ToLookup(x => x.Key, x => x.User);
        return emails.Select(email => lookup[email].FirstOrDefault()).ToArray();
    }, uniqueKeys: true);

    public Task<AppUser?> LoginAsync(string email, CancellationToken ct) => logins.Read(email, ct);

    private readonly ReadBatch<string, Recording?> takes = new(async (ids, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var rows = await db.Recordings.AsNoTracking().Where(r => ids.Contains(r.RecordingId))
            .ToDictionaryAsync(r => r.RecordingId, ct);
        return ids.Select(id => rows.GetValueOrDefault(id)).ToArray();
    }, uniqueKeys: true);

    public Task<Recording?> RecordingAsync(string id, CancellationToken ct) => takes.Read(id, ct);

    private readonly ReadBatch<long, (int Submitted, int Approved, int Rejected, int Pending, int Failed)> totals =
        new(async (ids, ct) =>
        {
            await using var cmd = source.CreateCommand("""
                SELECT counts.* FROM unnest($1::bigint[]) WITH ORDINALITY AS u(id,ord)
                CROSS JOIN LATERAL (
                    SELECT count(*) FILTER (WHERE status <> 'qc_failed')::int,
                           count(*) FILTER (WHERE status = 'approved')::int,
                           count(*) FILTER (WHERE status = 'rejected')::int,
                           count(*) FILTER (WHERE status = 'pending_review')::int,
                           count(*) FILTER (WHERE status = 'qc_failed')::int
                    FROM recording WHERE speaker_id=u.id
                ) counts ORDER BY u.ord
                """);
            cmd.Parameters.Add(new NpgsqlParameter { Value = ids });
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<(int, int, int, int, int)>();
            while (await reader.ReadAsync(ct))
                rows.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4)));
            return rows.ToArray();
        });

    public Task<(int Submitted, int Approved, int Rejected, int Pending, int Failed)> TotalsAsync(
        long id, CancellationToken ct) => totals.Read(id, ct);

    private readonly ReadBatch<long, WorkTask?> snapshots = new(async (ids, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var rows = await db.WorkTasks.AsNoTracking().Where(t => ids.Contains(t.TaskId))
            .ToDictionaryAsync(t => t.TaskId, ct);
        return ids.Select(id => rows.GetValueOrDefault(id)).ToArray();
    }, uniqueKeys: true);

    public Task<WorkTask?> TaskSnapshotAsync(long id, CancellationToken ct) => snapshots.Read(id, ct);

    private readonly ReadBatch<long, TaskRow?> taskDetails = new(async (ids, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var tasks = scope.ServiceProvider.GetRequiredService<ITaskRepository>();
        var rows = (await tasks.GetRowsAsync(ids, ct)).ToDictionary(t => t.TaskId);
        return ids.Select(id => rows.GetValueOrDefault(id)).ToArray();
    });

    public Task<TaskRow?> TaskAsync(long id, CancellationToken ct) => taskDetails.Read(id, ct);

    private readonly ReadBatch<(long Id, TaskType Type), Dictionary<long, int>> submissions =
        new(async (requests, ct) =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
            var result = new Dictionary<(long, TaskType), Dictionary<long, int>>();
            foreach (var group in requests.GroupBy(r => r.Type))
            {
                var ids = group.Select(r => r.Id).Distinct().ToArray();
                var rows = await TaskRepository.SubmittedByTaskAsync(db, ids, group.Key, ct);
                foreach (var (id, counts) in rows) result[(id, group.Key)] = counts;
            }
            return requests.Select(r => result.TryGetValue(r, out var counts)
                ? new Dictionary<long, int>(counts) : new Dictionary<long, int>()).ToArray();
        });

    internal Task<Dictionary<long, int>> SubmittedAsync(long id, TaskType type, CancellationToken ct) =>
        submissions.Read((id, type), ct);

    private readonly ReadBatch<string, string?> configValues = new(async (keys, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var rows = await db.SystemConfigs.Where(c => keys.Contains(c.ConfigKey))
            .Select(c => new { c.ConfigKey, c.ConfigValue })
            .ToDictionaryAsync(c => c.ConfigKey, c => c.ConfigValue, ct);
        return keys.Select(key => rows.GetValueOrDefault(key)).ToArray();
    });

    public Task<string?> ConfigAsync(string key, CancellationToken ct) => configValues.Read(key, ct);

    private readonly ReadBatch<long[], List<TaskRow>> families = new(async (groups, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var repository = new TaskRepository(db, scope.ServiceProvider.GetRequiredService<TimeProvider>());
        var rows = await repository.GetFamilyAsync(groups.SelectMany(ids => ids).Distinct().ToArray(), ct);
        return groups.Select(ids => rows.Where(row => ids.Contains(row.TaskId) ||
            ids.Contains(row.RecordingTaskId ?? -1) || ids.Contains(row.ContributionTaskId ?? -1)).ToList()).ToArray();
    });

    public Task<List<TaskRow>> FamilyAsync(long[] ids, CancellationToken ct) => families.Read(ids, ct);

    private readonly ReadBatch<long, int> reviewCounts = new(async (ids, ct) =>
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var counts = await db.Reviews.Where(r => ids.Contains(r.ReviewerId))
            .GroupBy(r => r.ReviewerId).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Id, g => g.Count, ct);
        return ids.Select(id => counts.GetValueOrDefault(id)).ToArray();
    });

    internal Task<int> ReviewCountAsync(long id, CancellationToken ct) => reviewCounts.Read(id, ct);

    private readonly record struct Reviewer(long Id, DateTimeOffset Now);
    private readonly Dictionary<TaskType, ReadBatch<Reviewer, List<ReviewTaskProgress>>> reviewerTasks =
        new[] { TaskType.Review, TaskType.Contribution, TaskType.Video }.ToDictionary(type => type,
            type => new ReadBatch<Reviewer, List<ReviewTaskProgress>>(async (requests, ct) =>
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
                var rows = await ReviewRepository.LoadProgressAsync(db, requests.Select(x => x.Id).Distinct().ToArray(),
                    requests.Min(x => x.Now), type, false, ct);
                var byOwner = rows.ToLookup(r => r.ReviewerId, r => r.Progress);
                return requests.Select(x => byOwner[x.Id]
                    .Where(t => t.Deadline == null || t.Deadline > x.Now).ToList()).ToArray();
            }));

    internal Task<List<ReviewTaskProgress>> ReviewerTasksAsync(long id, DateTimeOffset now,
        TaskType type, CancellationToken ct) => reviewerTasks[type].Read(new(id, now), ct);

    private readonly record struct Page(long Speaker, int Offset, int Limit);
    private readonly ReadBatch<Page, (List<string> Scripts, int Total)> pairPages = new(async (requests, ct) =>
    {
        await using var cmd = source.CreateCommand("""
            SELECT p.ord, totals.n, pairs.script_id
            FROM unnest($1::bigint[], $2::int[], $3::int[]) WITH ORDINALITY AS p(speaker,skip_n,take_n,ord)
            CROSS JOIN LATERAL (
                SELECT count(*)::int AS n FROM recording_pair_index WHERE speaker_id=p.speaker
            ) totals
            LEFT JOIN LATERAL (
                SELECT script_id,last_at FROM recording_pair_index WHERE speaker_id=p.speaker
                ORDER BY last_at DESC,script_id LIMIT p.take_n OFFSET p.skip_n
            ) pairs ON true
            ORDER BY p.ord,pairs.last_at DESC,pairs.script_id
            """);
        cmd.Parameters.Add(new NpgsqlParameter { Value = requests.Select(p => p.Speaker).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter { Value = requests.Select(p => p.Offset).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter { Value = requests.Select(p => p.Limit).ToArray() });
        var rows = requests.Select(p => (Scripts: new List<string>(p.Limit), Total: 0)).ToArray();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var i = checked((int)reader.GetInt64(0) - 1);
            rows[i].Total = reader.GetInt32(1);
            if (!reader.IsDBNull(2)) rows[i].Scripts.Add(reader.GetString(2));
        }
        return rows;
    });

    public Task<(List<string> Scripts, int Total)> PairPageAsync(long speaker, int page, int size, CancellationToken ct) =>
        pairPages.Read(new Page(speaker, checked((page - 1) * size), size), ct);

    private readonly ReadBatch<Page, (IReadOnlyList<Recording> Items, int Total)> pages = new(async (requests, ct) =>
    {
        await using var cmd = source.CreateCommand("""
            SELECT p.ord, totals.n, r.recording_id, r.script_id, r.speaker_id, r.sentence_variant,
                   r.task_id, r.cloud_link, r.audio_format, r.status, r.duration_sec, r.recorded_at,
                   r.qc_metrics, r.discarded_at, r.discarded_by, r.discard_note
            FROM unnest($1::bigint[], $2::int[], $3::int[]) WITH ORDINALITY AS p(speaker,skip_n,take_n,ord)
            CROSS JOIN LATERAL (SELECT count(*)::int AS n FROM recording WHERE speaker_id=p.speaker) totals
            LEFT JOIN LATERAL (
                SELECT * FROM recording WHERE speaker_id=p.speaker
                ORDER BY recorded_at DESC, recording_id LIMIT p.take_n OFFSET p.skip_n
            ) r ON true
            ORDER BY p.ord, r.recorded_at DESC, r.recording_id
            """);
        cmd.Parameters.Add(new NpgsqlParameter() { Value = requests.Select(p => p.Speaker).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter() { Value = requests.Select(p => p.Offset).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter() { Value = requests.Select(p => p.Limit).ToArray() });
        var rows = requests.Select(p => new List<Recording>(p.Limit)).ToArray();
        var counts = new int[requests.Length];
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var i = checked((int)reader.GetInt64(0) - 1);
            counts[i] = reader.GetInt32(1);
            if (reader.IsDBNull(2)) continue;
            if (reader.GetInt64(4) != requests[i].Speaker)
                throw new InvalidOperationException("Unexpected recording owner.");
            rows[i].Add(new Recording
            {
                RecordingId = reader.GetString(2), ScriptId = reader.GetString(3), SpeakerId = reader.GetInt64(4),
                SentenceVariant = reader.GetFieldValue<SentenceVariant>(5),
                TaskId = reader.IsDBNull(6) ? null : reader.GetInt64(6),
                CloudLink = reader.GetString(7), AudioFormat = reader.GetString(8),
                Status = reader.GetFieldValue<RecordingStatus>(9), DurationSec = reader.GetDecimal(10),
                RecordedAt = reader.GetFieldValue<DateTimeOffset>(11),
                QcMetrics = reader.IsDBNull(12) ? null : reader.GetString(12),
                DiscardedAt = reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
                DiscardedBy = reader.IsDBNull(14) ? null : reader.GetInt64(14),
                DiscardNote = reader.IsDBNull(15) ? null : reader.GetString(15)
            });
        }
        return rows.Select((items, i) => ((IReadOnlyList<Recording>)items, counts[i])).ToArray();
    });

    public Task<(IReadOnlyList<Recording> Items, int Total)> HistoryAsync(
        long speaker, int page, int size, CancellationToken ct) =>
        pages.Read(new Page(speaker, checked((page - 1) * size), size), ct);

    // Detach a batch before issuing SQL. A later request always starts a new snapshot.
    // Cancellation of one HTTP request must not abort other users' reads.
    private sealed class ReadBatch<TKey, TValue>(Func<TKey[], CancellationToken, Task<TValue[]>> load, bool uniqueKeys = false, int capacity = 32)
    {
        private sealed record Entry(TKey Key, TaskCompletionSource<TValue> Reply);
        private readonly object gate = new();
        private sealed class Batch
        {
            public List<Entry> Entries { get; } = [];
            public TaskCompletionSource Full { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private Batch? pending;
        private int active;

        public Task<TValue> Read(TKey key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var entry = new Entry(key, new(TaskCreationOptions.RunContinuationsAsynchronously));
            Batch? start = null;
            bool immediate;
            lock (gate)
            {
                // Never hand two callers the same detached, mutable EF entity.
                if (uniqueKeys && pending != null && pending.Entries.Any(e =>
                        EqualityComparer<TKey>.Default.Equals(e.Key, key)))
                {
                    pending.Full.TrySetResult();
                    pending = null;
                }
                immediate = active == 0;
                if (pending == null)
                {
                    start = new Batch();
                    active++;
                    if (!immediate) pending = start;
                }
                var batch = pending ?? start!;
                batch.Entries.Add(entry);
                if (batch.Entries.Count == capacity)
                {
                    pending = null;
                    batch.Full.TrySetResult();
                }
            }
            if (start != null) _ = FlushAsync(start, immediate);
            return entry.Reply.Task.WaitAsync(ct);
        }

        private async Task FlushAsync(Batch group, bool immediate)
        {
            if (!immediate)
            {
                await Task.WhenAny(group.Full.Task, Task.Delay(1)).ConfigureAwait(false);
                lock (gate)
                {
                    if (ReferenceEquals(group, pending)) pending = null;
                }
            }
            var batch = group.Entries;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var values = await load(batch.Select(x => x.Key).ToArray(), timeout.Token).ConfigureAwait(false);
                for (var i = 0; i < batch.Count; i++) batch[i].Reply.TrySetResult(values[i]);
            }
            catch (Exception ex)
            {
                foreach (var entry in batch) entry.Reply.TrySetException(ex);
            }
            finally
            {
                lock (gate) active--;
            }
        }
    }
}
