using System.Globalization;
using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Implementations;

public class DatasetService(
    CodeSwitchLabelDbContext db,
    IObjectStorage storage,
    TimeProvider clock,
    ILogger<DatasetService> logger) : IDatasetService
{
    private readonly DatasetArchiveWriter archive = new(storage, logger);
    private const int MaxExportPairs = 500;
    private const int MaxExportRecordings = MaxExportPairs * 2;

    public async Task<CreateDatasetResult> CreateAsync(
        CreateDatasetRequest request, long createdById, CancellationToken ct = default)
    {
        var name = request.DatasetName.Trim();
        var version = request.Version.Trim();

        var wanted = request.RecordingIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct()
            .ToList();

        var skipped = new List<SkippedItemDto>();
        var accepted = new List<string>();

        if (wanted.Count > 0)
        {
            var found = await db.Recordings.AsNoTracking()
                .Where(r => wanted.Contains(r.RecordingId))
                .Select(r => new { r.RecordingId, r.Status })
                .ToListAsync(ct);

            var byId = found.ToDictionary(x => x.RecordingId, x => x.Status);

            foreach (var id in wanted)
            {
                if (!byId.TryGetValue(id, out var status))
                {
                    skipped.Add(new SkippedItemDto(id, "recording_not_found"));
                }
                else if (status != RecordingStatus.Approved)
                {
                    skipped.Add(new SkippedItemDto(id, $"status={status}, chỉ nhận bản duyệt đạt"));
                }
                else
                {
                    accepted.Add(id);
                }
            }
        }

        var scoped = request.WaveIds.Count > 0 || request.WithoutBatch;
        if (scoped)
        {
            var approved = await db.Recordings.AsNoTracking()
                .Where(r => r.Status == RecordingStatus.Approved)
                .Where(r => r.Task != null && r.Task.WaveId.HasValue
                    ? request.WaveIds.Contains(r.Task.WaveId.Value)
                    : request.WithoutBatch)
                .Select(r => r.RecordingId)
                .Take(MaxExportRecordings + 1)
                .ToListAsync(ct);
            accepted = [.. accepted.Union(approved)];
        }
        EnsureExportLimit(accepted.Count);

        if ((request.RecordingIds.Count > 0 || scoped) && accepted.Count == 0)
        {
            var reasons = string.Join("; ", skipped.Take(5).Select(s => $"{s.Id}: {s.Reason}"));
            throw new UnprocessableException(
                "dataset_no_approved_recordings",
                $"Không có bản ghi nào đã duyệt đạt trong lựa chọn. {reasons}");
        }

        var now = clock.GetUtcNow();
        var dataset = new Dataset
        {
            DatasetName = name,
            Version = version,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            FilterCriteria = JsonSerializer.Serialize(new
            {
                withoutBatch = request.WithoutBatch,
                waveIds = request.WaveIds,
                recordingIds = request.RecordingIds
            }),
            Status = DatasetStatus.Draft,
            // Đếm ngay số bản vừa nhận. Trước đây để 0 rồi chỉ chốt lại lúc phát hành, nên mọi
            // dataset ở trạng thái nháp đều hiện "0 bản ghi" dù đã có bản trong đó.
            RecordingCount = accepted.Count,
            CreatedAt = now,
            // Gắn con vào dataset để một lần lưu là đủ; trước đây lưu hai lần nên lần hai lỗi
            // sẽ để lại dataset "ma" có số đếm nhưng không có bản ghi nào.
            Recordings = [.. accepted.Select(id => new DatasetRecording
            {
                RecordingId = id,
                IncludedAt = now
            })]
        };

        db.Datasets.Add(dataset);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
               { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: "dataset_dataset_name_version_key" })
        {
            throw new ConflictException("dataset_exists", $"Dataset {name} phiên bản {version} đã tồn tại.");
        }

        return new CreateDatasetResult(ToDto(dataset), accepted.Count, skipped);
    }

    public async Task<PagedResult<DatasetDto>> SearchAsync(PageRequest request, CancellationToken ct = default)
    {
        var query = db.Datasets.AsNoTracking();
        var total = await query.CountAsync(ct);

        var sort = request.ToSort<DatasetSortField>();

        // nhánh cuối là thứ tự cũ (mới nhất trước).
        var ordered = sort.Field switch
        {
            DatasetSortField.DatasetId => sort.Descending
                ? query.OrderByDescending(d => d.DatasetId)
                : query.OrderBy(d => d.DatasetId),
            DatasetSortField.CreatedAt => sort.Descending
                ? query.OrderByDescending(d => d.CreatedAt)
                : query.OrderBy(d => d.CreatedAt),
            DatasetSortField.Status => sort.Descending
                ? query.OrderByDescending(d => d.Status)
                : query.OrderBy(d => d.Status),
            DatasetSortField.DatasetName => sort.Descending
                ? query.OrderByDescending(d => d.DatasetName)
                : query.OrderBy(d => d.DatasetName),
            DatasetSortField.RecordingCount => sort.Descending
                ? query.OrderByDescending(d => d.RecordingCount)
                : query.OrderBy(d => d.RecordingCount),
            _ => query.OrderByDescending(d => d.CreatedAt)
        };

        var items = await ordered
            .ThenBy(d => d.DatasetId)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(ct);

        return new PagedResult<DatasetDto>(
            [.. items.Select(ToDto)], request.Page, request.PageSize, total);
    }

    public async Task<DatasetDetailDto> GetAsync(long datasetId, CancellationToken ct = default)
    {
        var dataset = await db.Datasets.AsNoTracking()
            .FirstOrDefaultAsync(d => d.DatasetId == datasetId, ct)
            ?? throw new NotFoundException("dataset_not_found", $"Không tìm thấy dataset #{datasetId}.");

        return new DatasetDetailDto(ToDto(dataset), await MissingPairsAsync(datasetId, ct));
    }

    public async Task<DatasetDto> ReleaseAsync(
        long datasetId, ReleaseDatasetRequest request, long releasedById, CancellationToken ct = default)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var dataset = await LockDatasetAsync(datasetId, ct)
            ?? throw new NotFoundException("dataset_not_found", $"Không tìm thấy dataset #{datasetId}.");

        if (dataset.Status == DatasetStatus.Released) return ToDto(dataset);

        if (dataset.Status != DatasetStatus.Draft)
        {
            throw new ConflictException(
                "dataset_not_releasable", $"Dataset #{datasetId} đang ở trạng thái {dataset.Status}.");
        }

        // Recording replacement takes the same row lock before checking dataset membership.
        var recordings = await db.Recordings.FromSqlInterpolated($"""
            SELECT r.* FROM recording r
            JOIN dataset_recording dr ON dr.recording_id = r.recording_id
            WHERE dr.dataset_id = {datasetId}
            ORDER BY r.recording_id FOR UPDATE OF r
            """).AsNoTracking()
            .OrderBy(r => r.ScriptId).ThenBy(r => r.RecordingId)
            .Take(MaxExportRecordings + 1)
            .Select(r => new
            {
                r.Status, r.RecordingId, r.ScriptId, r.SpeakerId, r.SentenceVariant,
                Row = new DatasetExportRow(r.RecordingId, r.CloudLink, r.ScriptId, r.SentenceVariant,
                    r.SpeakerId, r.Script.CsContent, r.Script.ViContent, r.DurationSec,
                    r.Task!.WaveId, r.Task!.Wave!.WaveName)
            }).ToListAsync(ct);
        EnsureExportLimit(recordings.Count);
        if (recordings.Count == 0)
            throw new UnprocessableException("dataset_empty", "Không thể phát hành dataset rỗng.");

        var unapproved = recordings.Where(r => r.Status != RecordingStatus.Approved)
            .Select(r => r.RecordingId).ToArray();
        if (unapproved.Length > 0)
        {
            throw new UnprocessableException("dataset_recordings_not_approved",
                $"Dataset có bản ghi không còn được duyệt: {string.Join(", ", unapproved)}.");
        }

        var missing = MissingPairs(recordings.Select(r => (r.ScriptId, r.SpeakerId, r.SentenceVariant)));
        if (missing.Count > 0)
        {
            throw new UnprocessableException(
                "dataset_incomplete",
                $"Dataset thiếu một biến thể ở {missing.Count} cặp câu " +
                $"({string.Join(", ", missing.Take(5).Select(m => $"{m.ScriptId} / người đọc #{m.SpeakerId}"))}...). " +
                "Mỗi cặp câu cần đủ cả hai bản cs và vi.");
        }

        dataset.Status = DatasetStatus.Released;
        dataset.ReleasedBy = releasedById;
        dataset.ReleasedAt = clock.GetUtcNow();
        dataset.FileFormat = request.FileFormat;
        dataset.FileKey = $"datasets/{datasetId}/{dataset.DatasetName}-{dataset.Version}.zip";
        dataset.RecordingCount = recordings.Count;

        await db.SaveChangesAsync(ct);
        var snapshot = JsonSerializer.Serialize(recordings.Select(r => r.Row));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dataset_release_snapshot (dataset_id, recordings)
            VALUES ({datasetId}, CAST({snapshot} AS jsonb))
            """, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return ToDto(dataset);
    }

    public async Task<DatasetDto> ArchiveAsync(long datasetId, CancellationToken ct = default)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var dataset = await LockDatasetAsync(datasetId, ct)
            ?? throw new NotFoundException("dataset_not_found", $"Không tìm thấy dataset #{datasetId}.");
        if (dataset.Status != DatasetStatus.Released)
            throw new ConflictException("dataset_not_released", "Chỉ lưu trữ được dataset đã phát hành.");

        dataset.Status = DatasetStatus.Archived;
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return ToDto(dataset);
    }

    /// <summary>Xoá cứng dataset nháp. Chỉ nháp mới xoá được — bản đã phát hành/lưu trữ phải giữ dấu vết.</summary>
    public async Task DeleteAsync(long datasetId, CancellationToken ct = default)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var dataset = await LockDatasetAsync(datasetId, ct)
            ?? throw new NotFoundException("dataset_not_found", $"Không tìm thấy dataset #{datasetId}.");

        if (dataset.Status != DatasetStatus.Draft)
        {
            throw new ConflictException(
                "dataset_not_draft",
                $"Chỉ xoá được dataset nháp. Dataset #{datasetId} đang ở trạng thái {dataset.Status}.");
        }

        // Xoá các dòng con trước trong cùng SaveChanges. Trigger chặn sửa dataset_recording
        // đọc trạng thái dataset, nên xoá lúc dataset vẫn còn là Draft là chắc chắn hợp lệ.
        var links = await db.DatasetRecordings
            .Where(dr => dr.DatasetId == datasetId)
            .ToListAsync(ct);

        db.DatasetRecordings.RemoveRange(links);
        db.Datasets.Remove(dataset);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    private Task<Dataset?> LockDatasetAsync(long datasetId, CancellationToken ct) =>
        db.Datasets.FromSqlInterpolated($"SELECT * FROM dataset WHERE dataset_id = {datasetId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    public async Task<DatasetFileDto> DownloadAsync(
        long datasetId, bool includeAudio = true, CancellationToken ct = default, int? part = null)
    {
        var dataset = await db.Datasets.AsNoTracking()
            .FirstOrDefaultAsync(d => d.DatasetId == datasetId, ct)
            ?? throw new NotFoundException("dataset_not_found", $"Không tìm thấy dataset #{datasetId}.");

        if (dataset.Status != DatasetStatus.Released)
        {
            throw new ConflictException(
                "dataset_not_released", $"Dataset #{datasetId} chưa phát hành nên chưa tải được.");
        }

        if (part is <= 0)
            throw new UnprocessableException("invalid_part", "Số phần phải lớn hơn 0.");
        if (part is null) EnsureExportLimit(dataset.RecordingCount);

        // Old releases can exceed today's limit. Rank whole pairs in the frozen snapshot.
        var offset = ((part ?? 1) - 1L) * MaxExportPairs;
        var snapshot = part is null
            ? await db.Database.SqlQuery<string>($"""
                SELECT recordings::text AS "Value" FROM dataset_release_snapshot WHERE dataset_id = {datasetId}
                """).SingleAsync(ct)
            : await db.Database.SqlQuery<string>($"""
                SELECT COALESCE(jsonb_agg(item ORDER BY position_in_release), '[]'::jsonb)::text AS "Value"
                FROM (
                    SELECT item, position_in_release,
                           dense_rank() OVER (ORDER BY item->>'ScriptId' COLLATE "C", (item->>'SpeakerId')::bigint) AS pair_number
                    FROM dataset_release_snapshot,
                         jsonb_array_elements(recordings) WITH ORDINALITY AS rows(item, position_in_release)
                    WHERE dataset_id = {datasetId}
                ) ranked
                WHERE pair_number > {offset} AND pair_number <= {offset + MaxExportPairs}
                """).SingleAsync(ct);
        var rows = JsonSerializer.Deserialize<DatasetExportRow[]>(snapshot)!;
        if (part.HasValue && rows.Length == 0)
            throw new NotFoundException("dataset_part_not_found", "Không tìm thấy phần dữ liệu.");
        EnsureExportLimit(rows.Length);
        var file = await archive.WriteDatasetAsync(dataset, rows, includeAudio, ct);
        return part is null ? file : file with { FileName = $"{dataset.DatasetName}-{dataset.Version}-part{part}.zip" };
    }

    public async Task<DatasetFileDto> ExportSpeakersAsync(
        ExportSpeakerDataRequest request, CancellationToken ct = default)
    {
        if (request.DateFrom > request.DateTo || request.DateFrom == DateOnly.MinValue ||
            request.DateTo == DateOnly.MaxValue)
        {
            throw new UnprocessableException(
                "invalid_date_range", "Khoảng ngày không hợp lệ.");
        }

        // Ngày của cặp = mốc duyệt MUỘN NHẤT của hai bản; tính theo ngày Việt Nam (UTC+7).
        var dayFromUtc = request.DateFrom is { } from
            ? VietnamTime.StartOfDay(from).ToUniversalTime()
            : (DateTimeOffset?)null;
        var dayToExclusiveUtc = request.DateTo is { } to
            ? VietnamTime.StartOfDay(to.AddDays(1)).ToUniversalTime()
            : (DateTimeOffset?)null;

        var fromUtc = Max(dayFromUtc, request.From?.ToUniversalTime());
        var toExclusiveUtc = Min(dayToExclusiveUtc, request.To?.ToUniversalTime());
        if (fromUtc >= toExclusiveUtc)
            throw new UnprocessableException("invalid_date_range", "Thời điểm bắt đầu phải trước thời điểm kết thúc.");

        var filteredByDate = fromUtc is not null || toExclusiveUtc is not null;
        var domain = request.Domain?.Trim();

        var recordingIds = request.RecordingIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct()
            .ToList();
        // Chọn bản ghi cụ thể thì chỉ xuất đúng các bản đó, không trộn thêm phạm vi Speaker/đợt.
        var scopedToRecordings = recordingIds.Count > 0;
        var speakerIds = scopedToRecordings
            ? new List<long>()
            : request.SpeakerIds.Where(id => id > 0).Distinct().ToList();
        var waveIds = scopedToRecordings
            ? []
            : request.WaveIds
                .Concat(request.WaveId is { } waveId ? [waveId] : [])
                .Where(id => id > 0)
                .Distinct()
                .ToList();

        var withoutBatch = !scopedToRecordings && request.WithoutBatch;

        if (recordingIds.Count == 0 && speakerIds.Count == 0 && waveIds.Count == 0 &&
            !withoutBatch && !filteredByDate && string.IsNullOrEmpty(domain))
        {
            throw new UnprocessableException(
                "export_scope_required",
                "Chọn ít nhất một bản ghi, một Speaker, một chiến dịch, một chủ đề hoặc một khoảng thời gian để tải dữ liệu.");
        }

        var query = db.Recordings.AsNoTracking()
            .Where(r => r.Status == RecordingStatus.Approved)
            .Where(r => recordingIds.Count == 0 || recordingIds.Contains(r.RecordingId))
            .Where(r => speakerIds.Count == 0 || speakerIds.Contains(r.SpeakerId))
            .Where(r =>
                (waveIds.Count == 0 && !withoutBatch) ||
                (waveIds.Count > 0 && r.Task != null && r.Task.WaveId.HasValue && waveIds.Contains(r.Task.WaveId.Value)) ||
                (withoutBatch && (r.Task == null || !r.Task.WaveId.HasValue)))
            .Where(r => string.IsNullOrEmpty(domain) || r.Script.Domain == domain);

        var candidates = query.Select(r => new
        {
            Recording = r,
            ApprovedAt = filteredByDate ? r.Reviews.Max(review => (DateTimeOffset?)review.ReviewedAt) : null
        });
        if (filteredByDate)
            candidates = candidates.Where(row => row.ApprovedAt != null &&
                (toExclusiveUtc == null || row.ApprovedAt < toExclusiveUtc));

        // An approved variant is unique per speaker and script. Filter both variants before
        // paging, so a large backlog of unmatched or older recordings does not fill the limit.
        var recordings = await candidates.Where(row => candidates.Any(other =>
                other.Recording.ScriptId == row.Recording.ScriptId &&
                other.Recording.SpeakerId == row.Recording.SpeakerId &&
                other.Recording.SentenceVariant != row.Recording.SentenceVariant &&
                (fromUtc == null || row.ApprovedAt >= fromUtc || other.ApprovedAt >= fromUtc)))
            .Select(row => row.Recording)
            .OrderBy(r => r.RecordingId)
            .Take(MaxExportRecordings + 1)
            .Include(r => r.Script).ThenInclude(s => s.Words)
            .Include(r => r.Speaker)
            .Include(r => r.Task).ThenInclude(t => t!.Wave)
            .ToListAsync(ct);
        EnsureExportLimit(recordings.Count);

        // Chỉ đóng gói cặp đủ hai bản. Thiếu một bản thì bỏ cả cặp, không để JSON trỏ tới file không có.
        var pairs = recordings
            .GroupBy(r => new { r.SpeakerId, r.ScriptId })
            .Select(g => new SpeakerExportPair(
                g.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.CodeSwitching),
                g.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.PureVietnamese)))
            .Where(p => p.Cs is not null && p.Vi is not null)
            .OrderBy(p => p.Speaker.FullName)
            .ThenBy(p => p.Script.ScriptId)
            .ToList();

        if (pairs.Count == 0)
        {
            throw new UnprocessableException(
                "export_no_approved_pairs",
                "Không có cặp câu nào đã duyệt đủ cả hai bản trong phạm vi đã chọn.");
        }

        // Mốc Bangkok (UTC+7) trong tên thư mục, đúng quy ước bàn giao dữ liệu.
        var date = clock.GetUtcNow().ToOffset(VietnamTime.Offset)
            .ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);

        var fileName = recordingIds.Count > 0
            ? $"recordings-{date}.zip"
            : waveIds.Count > 0
                ? $"wave-{string.Join("-", waveIds)}-{date}.zip"
                : $"speakers-{date}.zip";
        return await archive.WriteSpeakersAsync(pairs, date, fileName, ct);
    }

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a > b ? a : b;

    private static DateTimeOffset? Min(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a < b ? a : b;

    private static void EnsureExportLimit(int recordingCount)
    {
        if (recordingCount > MaxExportRecordings)
            throw new UnprocessableException("export_too_large",
                $"Phạm vi xuất vượt quá {MaxExportPairs} cặp câu. Vui lòng chia dữ liệu thành nhiều phần.");
    }

    private async Task<List<DatasetMissingPairDto>> MissingPairsAsync(long datasetId, CancellationToken ct)
    {
        var pairs = await db.DatasetRecordings.AsNoTracking()
            .Where(dr => dr.DatasetId == datasetId)
            .Select(dr => new { dr.Recording.ScriptId, dr.Recording.SpeakerId, dr.Recording.SentenceVariant })
            .Distinct()
            .ToListAsync(ct);
        return MissingPairs(pairs.Select(p => (p.ScriptId, p.SpeakerId, p.SentenceVariant)));
    }

    private static List<DatasetMissingPairDto> MissingPairs(
        IEnumerable<(string ScriptId, long SpeakerId, SentenceVariant SentenceVariant)> pairs)
    {
        return
        [
            .. pairs
                .GroupBy(p => new { p.ScriptId, p.SpeakerId })
                .Select(g => new DatasetMissingPairDto(
                    g.Key.ScriptId, g.Key.SpeakerId,
                    g.Any(p => p.SentenceVariant == SentenceVariant.CodeSwitching),
                    g.Any(p => p.SentenceVariant == SentenceVariant.PureVietnamese)))
                .Where(x => !x.HasCs || !x.HasVi)
        ];
    }

    private static DatasetDto ToDto(Dataset d) => new(
        d.DatasetId, d.DatasetName, d.Version, d.Description, d.Status,
        d.RecordingCount, d.ReleasedBy, d.ReleasedAt, d.FileKey, d.FileFormat, d.CreatedAt);
}
