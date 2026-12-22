using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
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
    private const int MaxExportPairs = 500;
    private const int MaxExportRecordings = MaxExportPairs * 2;

    public async Task<CreateDatasetResult> CreateAsync(
        CreateDatasetRequest request, long createdById, CancellationToken ct = default)
    {
        var name = request.DatasetName.Trim();
        var version = request.Version.Trim();

        var dupe = await db.Datasets.AsNoTracking()
            .AnyAsync(d => d.DatasetName == name && d.Version == version, ct);

        if (dupe)
        {
            throw new ConflictException(
                "dataset_exists", $"Dataset {name} phiên bản {version} đã tồn tại.");
        }

        var wanted = request.RecordingIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct()
            .ToList();

        // Gom thêm bản duyệt đạt trong các chiến dịch chỉ định.
        if (request.WaveIds.Count > 0)
        {
            var fromWaves = await db.Recordings.AsNoTracking()
                .Where(r => r.Status == RecordingStatus.Approved)
                .Where(r => r.Task != null && r.Task.WaveId.HasValue && request.WaveIds.Contains(r.Task.WaveId.Value))
                .Select(r => r.RecordingId)
                .ToListAsync(ct);

            wanted = [.. wanted.Union(fromWaves)];
        }

        if (request.WithoutBatch)
        {
            var withoutBatch = await db.Recordings.AsNoTracking()
                .Where(r => r.Status == RecordingStatus.Approved)
                .Where(r => r.Task == null || !r.Task.WaveId.HasValue)
                .Select(r => r.RecordingId)
                .ToListAsync(ct);

            wanted = [.. wanted.Union(withoutBatch)];
        }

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

        // Có chọn bản ghi mà không nhận được bản nào (thường do bản ghi chưa đủ lượt duyệt)
        // thì báo lỗi rõ ràng, thay vì tạo một dataset nháp rỗng mà admin tưởng là thành công.
        if (wanted.Count > 0 && accepted.Count == 0)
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
        await db.SaveChangesAsync(ct);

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
            """).AsNoTracking().ToListAsync(ct);
        var unapproved = recordings.Where(r => r.Status != RecordingStatus.Approved)
            .Select(r => r.RecordingId).ToArray();
        if (unapproved.Length > 0)
        {
            throw new UnprocessableException("dataset_recordings_not_approved",
                $"Dataset có bản ghi không còn được duyệt: {string.Join(", ", unapproved)}.");
        }

        var missing = await MissingPairsAsync(datasetId, ct);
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

    private static FileStream CreateTemporaryStream() => new(
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.DeleteOnClose);

    public async Task<DatasetFileDto> DownloadAsync(
        long datasetId, bool includeAudio = true, CancellationToken ct = default)
    {
        var dataset = await db.Datasets.AsNoTracking()
            .FirstOrDefaultAsync(d => d.DatasetId == datasetId, ct)
            ?? throw new NotFoundException("dataset_not_found", $"Không tìm thấy dataset #{datasetId}.");

        if (dataset.Status != DatasetStatus.Released)
        {
            throw new ConflictException(
                "dataset_not_released", $"Dataset #{datasetId} chưa phát hành nên chưa tải được.");
        }

        var rows = db.DatasetRecordings.AsNoTracking()
            .Where(dr => dr.DatasetId == datasetId)
            .Select(dr => dr.Recording)
            .OrderBy(r => r.ScriptId).ThenBy(r => r.RecordingId)
            .Select(r => new
            {
                r.RecordingId, r.CloudLink, r.ScriptId, r.SentenceVariant, r.SpeakerId,
                r.Script.CsContent, r.Script.ViContent, r.DurationSec,
                WaveId = r.Task!.WaveId, WaveName = r.Task!.Wave!.WaveName
            });

        var stream = CreateTemporaryStream();
        try
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                // ZIP entries cannot be written concurrently with the audio entries.
                await using var jsonFile = CreateTemporaryStream();
                await using var csvFile = CreateTemporaryStream();
                await using var manifest = new Utf8JsonWriter(jsonFile);
                await using var csv = new StreamWriter(csvFile);
                manifest.WriteStartObject();
                manifest.WriteString("dataset", dataset.DatasetName);
                manifest.WriteString("version", dataset.Version);
                manifest.WritePropertyName("releasedAt");
                JsonSerializer.Serialize(manifest, dataset.ReleasedAt);
                manifest.WriteStartArray("recordings");
                await csv.WriteLineAsync("recording_id,script_id,variant,speaker_id,duration_sec,batch_id,batch_name,audio_file,audio_url");

                await foreach (var r in rows.AsAsyncEnumerable().WithCancellation(ct))
                {
                    var key = storage.GetObjectKey(r.CloudLink);

                    string? url = null;
                    if (!includeAudio)
                    {
                        try
                        {
                            if (string.IsNullOrWhiteSpace(key)) throw new IOException("Missing audio key.");
                            url = (await storage.GetDownloadUrlAsync(key, ct)).Url;
                            if (string.IsNullOrWhiteSpace(url)) throw new IOException("Missing audio URL.");
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogWarning(ex, "Could not sign audio URL for recording {RecordingId}.", r.RecordingId);
                            throw new ServiceUnavailableException("export_audio_unavailable",
                                $"Không tạo được liên kết âm thanh cho bản ghi {r.RecordingId}.");
                        }
                    }

                    var audioFile = includeAudio
                        ? await AddRecordingAudioAsync(zip, r.RecordingId, key, $"audio/{r.RecordingId}{AudioExtension(key)}", ct)
                        : null;

                    JsonSerializer.Serialize(manifest, new
                    {
                        recordingId = r.RecordingId,
                        scriptId = r.ScriptId,
                        variant = r.SentenceVariant.ToString(),
                        speakerId = r.SpeakerId,
                        csContent = r.CsContent,
                        viContent = r.ViContent,
                        durationSec = r.DurationSec,
                        batchId = r.WaveId,
                        batchName = r.WaveName,
                        audioFile,
                        audioUrl = url
                    });

                    if (manifest.BytesPending >= 65536) await manifest.FlushAsync(ct);
                    await csv.WriteLineAsync(string.Join(",", new[]
                    {
                        r.RecordingId, r.ScriptId, r.SentenceVariant.ToString(),
                        r.SpeakerId.ToString(CultureInfo.InvariantCulture),
                        r.DurationSec.ToString(CultureInfo.InvariantCulture),
                        r.WaveId?.ToString(CultureInfo.InvariantCulture) ?? "",
                        CsvEscape(r.WaveName),
                        CsvEscape(audioFile),
                        CsvEscape(url)
                    }));
                }

                manifest.WriteEndArray();
                manifest.WriteEndObject();
                await manifest.FlushAsync(ct);
                await csv.FlushAsync(ct);
                jsonFile.Position = csvFile.Position = 0;
                await using (var entry = zip.CreateEntry("manifest.json").Open())
                    await jsonFile.CopyToAsync(entry, ct);
                await using (var entry = zip.CreateEntry("metadata.csv").Open())
                    await csvFile.CopyToAsync(entry, ct);
            }

            stream.Position = 0;
            return new DatasetFileDto(
                $"{dataset.DatasetName}-{dataset.Version}.zip",
                "application/zip",
                stream);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    public async Task<DatasetFileDto> ExportSpeakersAsync(
        ExportSpeakerDataRequest request, CancellationToken ct = default)
    {
        if (request.DateFrom > request.DateTo)
        {
            throw new UnprocessableException(
                "invalid_date_range", "Ngày bắt đầu phải trước hoặc bằng ngày kết thúc.");
        }

        if (request.From is { } exactFrom && request.To is { } exactTo && exactFrom >= exactTo)
        {
            throw new UnprocessableException(
                "invalid_date_range", "Thời điểm bắt đầu phải trước thời điểm kết thúc.");
        }

        // Ngày của cặp = mốc duyệt MUỘN NHẤT của hai bản; tính theo ngày Việt Nam (UTC+7).
        var dayFromUtc = request.DateFrom is { } from
            ? new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime()
            : (DateTimeOffset?)null;
        var dayToExclusiveUtc = request.DateTo is { } to
            ? new DateTimeOffset(
                to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime()
            : (DateTimeOffset?)null;

        var fromUtc = Max(dayFromUtc, request.From?.ToUniversalTime());
        var toExclusiveUtc = Min(dayToExclusiveUtc, request.To?.ToUniversalTime());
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
            .Select(g => new
            {
                Speaker = g.First().Speaker,
                Script = g.First().Script,
                Cs = g.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.CodeSwitching),
                Vi = g.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.PureVietnamese)
            })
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
        var date = clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7))
            .ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);

        // ZIP có thể chứa hàng GB audio nên ghi ra file tạm thay vì giữ cả file trong RAM.
        // DeleteOnClose: FileStreamResult dispose sau khi gửi xong là file tự xoá.
        var stream = CreateTemporaryStream();

        try
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var metadataByFolder = new Dictionary<string, StringBuilder>();
                foreach (var pair in pairs)
                {
                    // Chỉ mã Speaker trong tên thư mục: dữ liệu bàn giao không mang danh tính.
                    var folder = $"speaker_{pair.Speaker.UserId}_{date}";
                    if (!metadataByFolder.TryGetValue(folder, out var metadata))
                    {
                        metadata = new StringBuilder("recording_id,script_id,variant,speaker_id,batch_id,batch_name\r\n");
                        metadataByFolder.Add(folder, metadata);
                    }
                    var scriptId = pair.Script.ScriptId;

                    // Dùng lại đúng DTO của bộ nhập để file JSON luôn khớp schema hiện hành.
                    // File bàn giao đọc bằng mắt nên xuống dòng + giữ tiếng Việt, và id chỉ giữ
                    // phần số đúng mẫu input_text.json (bỏ tiền tố nội bộ s_). Cùng một id số
                    // dùng cho tên file âm thanh để JSON và WAV khớp nhau.
                    var numericId = scriptId.StartsWith("s_", StringComparison.Ordinal) ? scriptId[2..] : scriptId;
                    var json = JsonSerializer.SerializeToUtf8Bytes(new ImportScriptItem
                    {
                        Id = numericId,
                        Domain = DomainLabel(pair.Script.Domain),
                        CsTranscript = pair.Script.CsContent,
                        ViEquivalent = pair.Script.ViContent,
                        Alignment = [.. ScriptPairRules.ToAlignment(pair.Script.Words)]
                    }, ExportJsonOptions);

                    await AddZipEntryAsync(zip, $"{folder}/text/{numericId}.json", json, ct);
                    await AddRecordingAudioAsync(zip, pair.Cs!.RecordingId, storage.GetObjectKey(pair.Cs.CloudLink), $"{folder}/audio/{numericId}-cs.wav", ct);
                    await AddRecordingAudioAsync(zip, pair.Vi!.RecordingId, storage.GetObjectKey(pair.Vi.CloudLink), $"{folder}/audio/{numericId}-vi.wav", ct);
                    foreach (var recording in new[] { pair.Cs!, pair.Vi! })
                    {
                        metadata.AppendLine(string.Join(",", new[]
                        {
                            CsvEscape(recording.RecordingId),
                            CsvEscape(recording.ScriptId),
                            recording.SentenceVariant.ToString(),
                            recording.SpeakerId.ToString(CultureInfo.InvariantCulture),
                            recording.Task?.WaveId?.ToString(CultureInfo.InvariantCulture) ?? "",
                            CsvEscape(recording.Task?.Wave?.WaveName)
                        }));
                    }
                }
                foreach (var (folder, metadata) in metadataByFolder)
                    await AddZipEntryAsync(zip, $"{folder}/metadata.csv", Encoding.UTF8.GetBytes(metadata.ToString()), ct);
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        var fileName = recordingIds.Count > 0
            ? $"recordings-{date}.zip"
            : waveIds.Count > 0
                ? $"wave-{string.Join("-", waveIds)}-{date}.zip"
                : $"speakers-{date}.zip";

        stream.Position = 0;
        return new DatasetFileDto(fileName, "application/zip", stream);
    }

    // ----------------------------------------------------------------- nội bộ

    /// <summary>File bàn giao đọc bằng mắt: xuống dòng, không đổi tiếng Việt thành \uXXXX.</summary>
    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string CsvEscape(string? value) =>
        $"\"{(value ?? "").Replace("\"", "\"\"")}\"";

    private static async Task AddZipEntryAsync(
        ZipArchive zip, string entryName, byte[] content, CancellationToken ct)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
        await using var target = entry.Open();
        await target.WriteAsync(content, ct);
    }

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a > b ? a : b;

    private static DateTimeOffset? Min(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a < b ? a : b;

    private static string DomainLabel(string domain) => domain switch
    {
        "ItTechnology" => "IT/Technology",
        "Education" => "Education",
        "DailyLife" => "Daily Life",
        // Chủ đề tự tạo: xuất đúng code để file nhập lại vẫn nhận ra.
        _ => domain
    };

    private static void EnsureExportLimit(int recordingCount)
    {
        if (recordingCount > MaxExportRecordings)
            throw new UnprocessableException("export_too_large",
                $"Phạm vi xuất vượt quá {MaxExportPairs} cặp câu. Vui lòng chia dữ liệu thành nhiều phần.");
    }

    private static string AudioExtension(string? key) =>
        Path.GetExtension(key) is { Length: > 0 } extension ? extension : ".wav";

    private async Task<string> AddRecordingAudioAsync(
        ZipArchive zip, string recordingId, string? key, string entryName, CancellationToken ct)
    {
        try
        {
            if (key is null) throw new IOException("Recording has no object storage key.");

            await using var source = await storage.OpenReadAsync(key, ct);
            var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            await using var target = entry.Open();
            await source.CopyToAsync(target, ct);
            return entryName;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not package audio for recording {RecordingId}.", recordingId);
            throw new ServiceUnavailableException("export_audio_unavailable",
                $"Không đọc được tệp âm thanh của bản ghi {recordingId}. Vui lòng thử xuất lại.");
        }
    }

    private async Task<List<DatasetMissingPairDto>> MissingPairsAsync(long datasetId, CancellationToken ct)
    {
        // Gom ở ứng dụng chứ không trong SQL.
        //
        // Cách viết trước đây (GroupBy trong SQL rồi Any lồng bên trong Select) EF Core dịch
        // không nổi và ném InvalidOperationException — tức mọi lần phát hành dataset lẫn mọi
        // lần xem chi tiết đều thành lỗi 500. Chỉ cần đưa phần "gom theo cặp (câu, biến thể)"
        // xuống đây là xong; một dataset chỉ chứa vài chục bản nên gom trong bộ nhớ rẻ hơn là
        // viết SQL thủ công.
        var pairs = await db.DatasetRecordings.AsNoTracking()
            .Where(dr => dr.DatasetId == datasetId)
            .Select(dr => new { dr.Recording.ScriptId, dr.Recording.SpeakerId, dr.Recording.SentenceVariant })
            .Distinct()
            .ToListAsync(ct);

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
