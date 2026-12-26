using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.IO.Compression;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Dataset là đường cuối cùng của dữ liệu: gom bản duyệt đạt, phát hành, tải về. Trước đây
/// `DatasetsController` có đủ 6 endpoint mà không test nào gọi thử — chỉ có kiểm tra ràng buộc
/// ở `CheckConstraintTests`.
///
/// Ba luật ở đây là thứ dễ sai nhất nên được ghim: chỉ nhận bản ĐÃ DUYỆT ĐẠT, phát hành thì
/// mỗi cặp câu phải đủ hai bản, và tải về thì chỉ tải được sau khi phát hành.
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class DatasetServiceTests : IntegrationTestBase
{
    private readonly IDatasetService _datasets;

    public DatasetServiceTests(DatabaseFixture fixture) : base(fixture)
    {
        _datasets = Services.GetRequiredService<IDatasetService>();
    }

    private Task<CreateDatasetRequest> NewRequest(
        string version = "v1",
        List<string>? recordingIds = null,
        List<long>? waveIds = null) =>
        Task.FromResult(new CreateDatasetRequest
        {
            DatasetName = $"Dataset {Guid.NewGuid():N}",
            Version = version,
            RecordingIds = recordingIds ?? [],
            WaveIds = waveIds ?? []
        });

    /// <summary>Tạo một cặp câu đã duyệt với đủ hai bản ghi đã duyệt đạt.</summary>
    private async Task<(string ScriptId, string CsRecordingId, string ViRecordingId)> CreateApprovedPairAsync(string? uniqueSuffix = null)
    {
        var suffix = string.IsNullOrEmpty(uniqueSuffix) ? "" : $" ({uniqueSuffix})";
        var script = await CreateValidatedScriptAsync(
            $"[vi]Em nên [en]scan [vi]tài liệu này rồi gửi qua [en]email [vi]cho tôi{suffix}.",
            $"[vi]Em nên quét tài liệu này rồi gửi qua thư điện tử cho tôi{suffix}.",
            "ItTechnology",
            AdminUserId,
            enWordCount: 2);

        var cs = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);

        return (script.ScriptId, cs.RecordingId, vi.RecordingId);
    }

    private async Task MarkApprovedAsync(string recordingId)
    {
        var recording = await Db.Recordings.FirstAsync(
            r => r.RecordingId == recordingId, TestContext.Current.CancellationToken);
        recording.Status = RecordingStatus.Approved;
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Export_CountsCompletePairsAfterDeduplication()
    {
        var ct = TestContext.Current.CancellationToken;
        var (script, _, _) = await CreateApprovedPairAsync();
        await Db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH speakers AS (
                INSERT INTO app_user(role_id, full_name, email, password_hash)
                SELECT role_id, 'Export test', {script} || n || '@export.test', password_hash
                FROM app_user CROSS JOIN generate_series(1,501) n WHERE user_id={SpeakerUserId}
                RETURNING user_id
            )
            INSERT INTO recording(recording_id, script_id, speaker_id, sentence_variant, status, cloud_link, duration_sec)
            SELECT fn_generate_recording_id({script}, variant, 1, user_id), {script}, user_id, variant,
                   'approved', 's3://recordings/' || fn_generate_recording_id({script}, variant, 1, user_id) || '.wav', 1
            FROM speakers CROSS JOIN unnest(enum_range(NULL::sentence_variant)) variant
            """, ct);
        var ids = await Db.Recordings.Where(r => r.ScriptId == script && r.Status == RecordingStatus.Approved)
            .OrderBy(r => r.SpeakerId).ThenBy(r => r.RecordingId).Select(r => r.RecordingId).ToListAsync(ct);
        Assert.Equal(1002, ids.Count);
        var request = await NewRequest(recordingIds: [.. ids.Take(1000), ids[0]]);
        var draft = await _datasets.CreateAsync(request, AdminUserId, ct);
        Assert.Equal(1000, draft.Added);
        var error = await Assert.ThrowsAsync<UnprocessableException>(() =>
            _datasets.CreateAsync(request with { RecordingIds = ids }, AdminUserId, ct));
        Assert.Equal("export_too_large", error.Code);
        var file = await _datasets.ExportSpeakersAsync(new() { RecordingIds = [.. ids.Take(1001), ids[0]] }, ct);
        using var zip = new ZipArchive(file.Content, ZipArchiveMode.Read);
        Assert.Equal(500, zip.Entries.Count(e => e.FullName.EndsWith(".json", StringComparison.Ordinal)));
        error = await Assert.ThrowsAsync<UnprocessableException>(() =>
            _datasets.ExportSpeakersAsync(new() { RecordingIds = ids }, ct));
        Assert.Equal("export_too_large", error.Code);
    }

    [Fact]
    public async Task Export_RejectsEmptyIntersectionOfVietnamDaysAndUtcTimes()
    {
        var ct = TestContext.Current.CancellationToken;
        var day = new DateOnly(2026, 12, 1);
        var midnight = new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero);
        foreach (var request in new[]
        {
            new ExportSpeakerDataRequest { DateFrom = day, To = midnight },
            new ExportSpeakerDataRequest { DateTo = day, From = midnight.AddDays(1).AddHours(1) }
        })
        {
            var error = await Assert.ThrowsAsync<UnprocessableException>(() => _datasets.ExportSpeakersAsync(request, ct));
            Assert.Equal("invalid_date_range", error.Code);
        }
    }

    [Fact]
    public async Task Export_RejectsUnrepresentableVietnamDateBounds()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var request in new[] { new ExportSpeakerDataRequest { DateFrom = DateOnly.MinValue },
                     new ExportSpeakerDataRequest { DateTo = DateOnly.MaxValue } })
        {
            var error = await Assert.ThrowsAsync<UnprocessableException>(() => _datasets.ExportSpeakersAsync(request, ct));
            Assert.Equal("invalid_date_range", error.Code);
        }
    }

    [Fact]
    public async Task Migration_FreezesLegacyPairsAndSupportsLargeReleaseParts()
    {
        var ct = TestContext.Current.CancellationToken;
        var (script, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);
        var dataset = (await _datasets.CreateAsync(await NewRequest(recordingIds: [cs, vi]), AdminUserId, ct)).Dataset;
        var id = dataset.DatasetId;
        await Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dataset SET status='released', released_by={AdminUserId}, released_at=now(),
              file_key={dataset.DatasetName}, file_format='json' WHERE dataset_id={id}
            """, ct);
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "migrations"))) root = root.Parent;
        var sql = await File.ReadAllTextAsync(Path.Combine(root!.FullName, "migrations", "V80__dataset_release_snapshot.sql"), ct);
        await Db.Database.ExecuteSqlRawAsync(sql, ct);
        var json = await Db.Database.SqlQuery<string>($"""
            SELECT recordings::text AS "Value" FROM dataset_release_snapshot WHERE dataset_id={id}
            """).SingleAsync(ct);
        var rows = System.Text.Json.JsonSerializer.Deserialize<DatasetExportRow[]>(json)!;
        var text = await Db.Scripts.SingleAsync(s => s.ScriptId == script, ct);
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.Equal(SpeakerUserId, row.SpeakerId);
            Assert.Equal(text.CsContent, row.CsContent);
            Assert.Equal(text.ViContent, row.ViContent);
            Assert.Equal($"s3://recordings/{row.RecordingId}.wav", row.CloudLink);
            Assert.Equal(row.RecordingId == cs ? SentenceVariant.CodeSwitching : SentenceVariant.PureVietnamese, row.SentenceVariant);
        });

        // Interleave variants so a simple slice of 1,000 rows would split pairs.
        await Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dataset_release_snapshot SET recordings=(
                SELECT jsonb_agg(item || jsonb_build_object('SpeakerId', n, 'RecordingId', (item->>'RecordingId') || n)
                                 ORDER BY item->>'RecordingId', n)
                FROM jsonb_array_elements(recordings) item CROSS JOIN generate_series(1,501) n)
            WHERE dataset_id={id};
            UPDATE dataset SET recording_count=1002 WHERE dataset_id={id}
            """, ct);
        foreach (var part in new[] { 1, 2 })
        {
            var file = await _datasets.DownloadAsync(id, false, ct, part);
            using var zip = new ZipArchive(file.Content, ZipArchiveMode.Read);
            using var manifest = await System.Text.Json.JsonDocument.ParseAsync(
                zip.GetEntry("manifest.json")!.Open(), cancellationToken: ct);
            var entries = manifest.RootElement.GetProperty("recordings").EnumerateArray().ToArray();
            Assert.Equal(part == 1 ? 1000 : 2, entries.Length);
            Assert.All(entries.GroupBy(e => e.GetProperty("speakerId").GetInt64()), g => Assert.Equal(2, g.Count()));
        }
        await Assert.ThrowsAsync<NotFoundException>(() => _datasets.DownloadAsync(id, false, ct, 3));
    }

    [Fact]
    public async Task TaoDataset_ChiNhanBanDaDuyetDat()
    {
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);

        // Bản thứ hai để pending_review — không được lọt vào dataset.
        var recordingChuaDuyet = await Db.Recordings.AsNoTracking().FirstAsync(
            r => r.RecordingId == vi, TestContext.Current.CancellationToken);
        Assert.Equal(RecordingStatus.PendingReview, recordingChuaDuyet.Status);

        var request = await NewRequest(recordingIds: [cs, vi]);

        var result = await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Added);
        Assert.Equal(vi, Assert.Single(result.Skipped).Id);
        Assert.Equal(1, result.Dataset.RecordingCount);
    }

    [Fact]
    public async Task TaoDataset_TrungTenVaPhienBan_ThiBiChan()
    {
        var (_, cs, _) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);

        var name = $"Dataset {Guid.NewGuid():N}";
        var request = new CreateDatasetRequest { DatasetName = name, Version = "v1", RecordingIds = [cs] };
        await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken);

        var trung = new CreateDatasetRequest { DatasetName = name, Version = "v1", RecordingIds = [cs] };

        var loi = await Assert.ThrowsAsync<ConflictException>(
            () => _datasets.CreateAsync(trung, AdminUserId, TestContext.Current.CancellationToken));

        Assert.Equal("dataset_exists", loi.Code);
    }

    [Fact]
    public async Task ConcurrentCreates_SaveOnceAndReturnConflict()
    {
        var ct = TestContext.Current.CancellationToken;
        var request = await NewRequest();
        async Task<string> Create()
        {
            await using var scope = Services.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<IDatasetService>();
            try
            {
                await service.CreateAsync(request, AdminUserId, ct);
                return "created";
            }
            catch (ConflictException ex) { return ex.Code; }
        }

        var saved = Db.Datasets.Where(d => d.DatasetName == request.DatasetName);
        try
        {
            var results = await Task.WhenAll(Create(), Create());
            Assert.Contains("created", results);
            Assert.Contains("dataset_exists", results);
            Assert.Equal(1, await saved.CountAsync(ct));
        }
        finally
        {
            // The competing requests committed outside the test transaction.
            await using var cleanup = Services.CreateAsyncScope();
            await cleanup.ServiceProvider.GetRequiredService<CodeSwitchLabel.Repositories.Persistence.CodeSwitchLabelDbContext>()
                .Datasets.Where(d => d.DatasetName == request.DatasetName).ExecuteDeleteAsync(ct);
        }
    }

    [Fact]
    public async Task Release_EmptyDatasetRemainsDraft()
    {
        var ct = TestContext.Current.CancellationToken;
        var draft = (await _datasets.CreateAsync(await NewRequest(), AdminUserId, ct)).Dataset;
        var error = await Assert.ThrowsAsync<UnprocessableException>(() =>
            _datasets.ReleaseAsync(draft.DatasetId, new(), AdminUserId, ct));
        Assert.Equal("dataset_empty", error.Code);
        Assert.Equal(DatasetStatus.Draft, await Db.Datasets.AsNoTracking()
            .Where(d => d.DatasetId == draft.DatasetId).Select(d => d.Status).SingleAsync(ct));
    }

    [Fact]
    public async Task Create_EmptyWaveRejectsSelection()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var empty = await CreateWaveAsync($"Empty {Guid.NewGuid():N}", 10, today, today.AddDays(1), AdminUserId);
        var request = await NewRequest(waveIds: [empty.WaveId]);
        var error = await Assert.ThrowsAsync<UnprocessableException>(() =>
            _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken));
        Assert.Equal("dataset_no_approved_recordings", error.Code);
    }

    // ---------------------------------------------------------------- sắp xếp

    /// <summary>Ba dataset rỗng (không cần bản ghi nào) với tên theo thứ tự ngược lại.</summary>
    private async Task<(string Prefix, long[] Ids)> CreateThreeNamedDatasetsAsync()
    {
        var prefix = $"SapXep{Guid.NewGuid():N}"[..16];
        var ids = new List<long>();

        foreach (var name in new[] { "Charlie", "Alpha", "Bravo" })
        {
            var created = await _datasets.CreateAsync(
                new CreateDatasetRequest
                {
                    DatasetName = $"{prefix} {name}", Version = "v1", RecordingIds = [], WaveIds = []
                },
                AdminUserId, TestContext.Current.CancellationToken);

            ids.Add(created.Dataset.DatasetId);
        }

        return (prefix, [.. ids]);
    }

    [Fact]
    public async Task SearchAsync_KhongTruyenSort_GiuNguyenThuTuMoiNhatTruoc()
    {
        // Regression mặc định của /api/datasets là mới nhất trước.
        var (_, ids) = await CreateThreeNamedDatasetsAsync();

        var page = await _datasets.SearchAsync(
            new PageRequest { PageSize = 50 }, TestContext.Current.CancellationToken);

        var mine = page.Items.Where(d => ids.Contains(d.DatasetId)).Select(d => d.DatasetId).ToList();
        Assert.Equal(ids.Reverse(), mine);
    }

    [Fact]
    public async Task SearchAsync_SapXepTheoTen_TheoQuerySortVaDir()
    {
        var (prefix, ids) = await CreateThreeNamedDatasetsAsync();

        var page = await _datasets.SearchAsync(
            new PageRequest { PageSize = 50, Sort = "datasetName", Dir = "asc" },
            TestContext.Current.CancellationToken);

        var mine = page.Items.Where(d => ids.Contains(d.DatasetId)).ToList();

        // Tên lẫn lộn thứ tự tạo (Charlie, Alpha, Bravo) nên sắp theo tên là khác hẳn.
        Assert.Equal(["Alpha", "Bravo", "Charlie"], mine.Select(d => d.DatasetName.Split(' ')[1]));
        Assert.Equal(3, mine.Count);
        Assert.StartsWith(prefix, mine[0].DatasetName);
    }

    [Fact]
    public async Task SearchAsync_TenCotSao_TraVeThuTuMacDinh()
    {
        var (_, ids) = await CreateThreeNamedDatasetsAsync();

        var macDinh = await _datasets.SearchAsync(
            new PageRequest { PageSize = 50 }, TestContext.Current.CancellationToken);

        var sai = await _datasets.SearchAsync(
            new PageRequest { PageSize = 50, Sort = "khongCoCotNay", Dir = "desc" },
            TestContext.Current.CancellationToken);

        Assert.Equal(
            macDinh.Items.Select(d => d.DatasetId),
            sai.Items.Select(d => d.DatasetId));
        Assert.Contains(macDinh.Items, d => ids.Contains(d.DatasetId));
    }

    [Theory]
    [InlineData(DatasetFileFormat.Json)]
    [InlineData(DatasetFileFormat.Csv)]
    public async Task Release_PersistsPreferredFormatAndDownloadsBothMetadataFiles(DatasetFileFormat format)
    {
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);

        var request = await NewRequest(recordingIds: [cs, vi]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken)).Dataset;

        var ct = TestContext.Current.CancellationToken;
        var released = await _datasets.ReleaseAsync(
            dataset.DatasetId, new ReleaseDatasetRequest { FileFormat = format }, AdminUserId, ct);

        Assert.Equal(format, released.FileFormat);
        Db.ChangeTracker.Clear();
        Assert.Equal(format, (await _datasets.GetAsync(dataset.DatasetId, ct)).Summary.FileFormat);
        var other = format == DatasetFileFormat.Json ? DatasetFileFormat.Csv : DatasetFileFormat.Json;
        var repeated = await _datasets.ReleaseAsync(
            dataset.DatasetId, new ReleaseDatasetRequest { FileFormat = other }, AdminUserId, ct);
        Assert.Equal(format, repeated.FileFormat);
        Assert.Equal(DatasetStatus.Released, released.Status);
        Assert.Equal(AdminUserId, released.ReleasedBy);
        Assert.Equal(2, released.RecordingCount);

        var file = await _datasets.DownloadAsync(
            dataset.DatasetId, includeAudio: true, TestContext.Current.CancellationToken);

        Assert.Equal("application/zip", file.ContentType);
        Assert.True(file.Content.Length > 0);
        // ZIP bắt đầu bằng chữ ký "PK".
        Assert.Equal((byte)'P', file.Content.ReadByte());
        Assert.Equal((byte)'K', file.Content.ReadByte());
        file.Content.Position = 0;

        using var zip = new ZipArchive(file.Content, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToList();

        Assert.Contains("manifest.json", names);
        using var manifest = await System.Text.Json.JsonDocument.ParseAsync(
            zip.GetEntry("manifest.json")!.Open(), cancellationToken: TestContext.Current.CancellationToken);
        var rows = manifest.RootElement.GetProperty("recordings").EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Single(rows.Select(row => row.GetProperty("scriptId").GetString()).Distinct());
        Assert.All(rows, row => Assert.Equal(SpeakerUserId, row.GetProperty("speakerId").GetInt64()));
        Assert.Contains(rows, row => row.GetProperty("recordingId").GetString() == cs &&
            row.GetProperty("variant").GetString() == "CodeSwitching");
        Assert.Contains(rows, row => row.GetProperty("recordingId").GetString() == vi &&
            row.GetProperty("variant").GetString() == "PureVietnamese");
        foreach (var row in rows)
        {
            Assert.Null(row.GetProperty("audioUrl").GetString());
            Assert.Contains(row.GetProperty("audioFile").GetString()!, names);
        }
        Assert.Contains("metadata.csv", names);
        // Bản thu đã chọn lúc tạo dataset phải có mặt trong ZIP, không chỉ là link tạm.
        Assert.Contains($"audio/{cs}.wav", names);
        Assert.Contains($"audio/{vi}.wav", names);

        using var csv = new StreamReader(zip.GetEntry("metadata.csv")!.Open());
        var metadata = await csv.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"audio/{cs}.wav", metadata);
        Assert.Contains($"audio/{vi}.wav", metadata);
    }

    [Fact]
    public async Task Archive_DraftDataset_ReturnsConflictAndAllowsDelete()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, cs, _) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        var request = await NewRequest(recordingIds: [cs]);
        var id = (await _datasets.CreateAsync(request, AdminUserId, ct)).Dataset.DatasetId;
        var error = await Assert.ThrowsAsync<ConflictException>(() => _datasets.ArchiveAsync(id, ct));
        Assert.Equal("dataset_not_released", error.Code);
        Assert.Equal(DatasetStatus.Draft, await Db.Datasets.Where(d => d.DatasetId == id).Select(d => d.Status).SingleAsync(ct));
        await _datasets.DeleteAsync(id, ct);
        Assert.False(await Db.Datasets.AnyAsync(d => d.DatasetId == id, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiscardPair_ProtectsOtherSpeakersPublishedRecordings(bool archive)
    {
        var ct = TestContext.Current.CancellationToken;
        var (script, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);
        var request = await NewRequest(recordingIds: [cs, vi]);
        var id = (await _datasets.CreateAsync(request, AdminUserId, ct)).Dataset.DatasetId;
        await _datasets.ReleaseAsync(id, new(), AdminUserId, ct);
        if (archive) await _datasets.ArchiveAsync(id, ct);
        var speaker = await CreateUserAsync(NewUniqueEmail("discard"), RoleName.Speaker);
        var pending = await CreateRecordingAsync(script, speaker.UserId, SentenceVariant.CodeSwitching);
        var error = await Assert.ThrowsAsync<ConflictException>(() => ReviewService.DiscardPairAsync(
            pending.RecordingId, ReviewerUserId, new() { RejectionReasonCodes = ["background_noise"] }, ct));
        Assert.Equal("recording_locked_in_dataset", error.Code);
        Assert.Equal(2, await Db.Recordings.CountAsync(r => r.ScriptId == script && r.Status == RecordingStatus.Approved, ct));
        Assert.True(await Db.Scripts.AnyAsync(s => s.ScriptId == script && s.Status == ScriptStatus.Validated, ct));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task DownloadAsync_MissingAudioRejectsTheArchive(bool includeAudio, bool missingKey)
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);
        var request = await NewRequest(recordingIds: [cs, vi]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, ct)).Dataset;
        await _datasets.ReleaseAsync(dataset.DatasetId, new ReleaseDatasetRequest(), AdminUserId, ct);

        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.GetObjectKey(It.IsAny<string>())).Returns(missingKey ? null : "missing.wav");
        storage.Setup(x => x.GetDownloadUrlAsync("missing.wav", ct))
            .ReturnsAsync(("https://storage.test/missing.wav", DateTimeOffset.UtcNow.AddMinutes(15)));
        storage.Setup(x => x.CheckObjectAsync("missing.wav", ct)).ThrowsAsync(new IOException("Missing WAV"));
        storage.Setup(x => x.OpenReadAsync("missing.wav", ct)).ThrowsAsync(new IOException("Missing WAV"));
        var datasets = new DatasetService(Db, storage.Object, TimeProvider.System, NullLogger<DatasetService>.Instance);

        var error = await Assert.ThrowsAsync<ServiceUnavailableException>(() => datasets.DownloadAsync(dataset.DatasetId, includeAudio, ct));
        Assert.Equal("export_audio_unavailable", error.Code);
    }

    [Fact]
    public async Task MetadataDownload_BoundsConcurrentChecksAndKeepsSignedUrlsInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var ids = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var (_, cs, vi) = await CreateApprovedPairAsync($"parallel-{i}");
            await MarkApprovedAsync(cs);
            await MarkApprovedAsync(vi);
            ids.AddRange([cs, vi]);
        }
        var dataset = (await _datasets.CreateAsync(await NewRequest(recordingIds: ids), AdminUserId, ct)).Dataset;
        await _datasets.ReleaseAsync(dataset.DatasetId, new ReleaseDatasetRequest(), AdminUserId, ct);
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.GetObjectKey(It.IsAny<string>())).Returns((string link) => link.Split('/')[^1]);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new List<string>();
        storage.Setup(x => x.CheckObjectAsync(It.IsAny<string>(), ct)).Returns((string key, CancellationToken _) =>
        {
            started.Add(key);
            if (started.Count == 8) firstBatch.TrySetResult();
            return release.Task;
        });
        storage.Setup(x => x.GetDownloadUrlAsync(It.IsAny<string>(), ct))
            .ReturnsAsync((string key, CancellationToken _) => ($"https://example.test/{key}", DateTimeOffset.UtcNow.AddMinutes(5)));
        var service = new DatasetService(Db, storage.Object, TimeProvider.System, NullLogger<DatasetService>.Instance);
        var download = service.DownloadAsync(dataset.DatasetId, false, ct);
        try
        {
            await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(8, started.Count);
        }
        finally
        {
            release.TrySetResult();
        }
        var file = await download;
        using var zip = new ZipArchive(file.Content, ZipArchiveMode.Read);
        using var manifest = System.Text.Json.JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        var rows = manifest.RootElement.GetProperty("recordings").EnumerateArray().ToList();
        Assert.Equal(10, rows.Count);
        Assert.Equal(started, rows.Select(row => row.GetProperty("recordingId").GetString() + ".wav"));
        Assert.Equal(started.Select(key => $"https://example.test/{key}"),
            rows.Select(row => row.GetProperty("audioUrl").GetString()));
    }

    [Fact]
    public async Task TaiVe_KhongKemAudio_ThiChiCoManifestVaMetadata()
    {
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);

        var request = await NewRequest(recordingIds: [cs, vi]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken)).Dataset;

        await _datasets.ReleaseAsync(
            dataset.DatasetId, new ReleaseDatasetRequest(), AdminUserId, TestContext.Current.CancellationToken);

        var file = await _datasets.DownloadAsync(
            dataset.DatasetId, includeAudio: false, TestContext.Current.CancellationToken);

        using var zip = new ZipArchive(file.Content, ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("manifest.json"));
        Assert.NotNull(zip.GetEntry("metadata.csv"));
        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("audio/"));
        using var manifest = System.Text.Json.JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        var rows = manifest.RootElement.GetProperty("recordings");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.All(rows.EnumerateArray(), row => Assert.False(string.IsNullOrEmpty(row.GetProperty("audioUrl").GetString())));
        using var csv = new StreamReader(zip.GetEntry("metadata.csv")!.Open());
        var lines = (await csv.ReadToEndAsync(TestContext.Current.CancellationToken)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains(lines, line => line.StartsWith(cs + ","));
        Assert.Contains(lines, line => line.StartsWith(vi + ","));
    }

    [Fact]
    public async Task Release_RejectsADraftWithASupersededTake()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);
        var draft = (await _datasets.CreateAsync(await NewRequest(recordingIds: [cs, vi]), AdminUserId, ct)).Dataset;

        var recording = await Db.Recordings.SingleAsync(r => r.RecordingId == cs, ct);
        recording.Status = RecordingStatus.Rejected;
        await Db.SaveChangesAsync(ct);

        var error = await Assert.ThrowsAsync<UnprocessableException>(() =>
            _datasets.ReleaseAsync(draft.DatasetId, new ReleaseDatasetRequest(), AdminUserId, ct));
        Assert.Equal("dataset_recordings_not_approved", error.Code);
        Assert.Contains(cs, error.Message);
        Assert.Equal(DatasetStatus.Draft, (await Db.Datasets.AsNoTracking().SingleAsync(d => d.DatasetId == draft.DatasetId, ct)).Status);
    }

    [Fact]
    public async Task Release_RejectsVariantsFromDifferentSpeakers()
    {
        var ct = TestContext.Current.CancellationToken;
        var (script, cs, _) = await CreateApprovedPairAsync();
        var speaker = await CreateUserAsync(NewUniqueEmail("other-speaker"), RoleName.Speaker);
        var vi = await CreateRecordingAsync(script, speaker.UserId, SentenceVariant.PureVietnamese);
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi.RecordingId);
        var request = await NewRequest(recordingIds: [cs, vi.RecordingId]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, ct)).Dataset;
        var missing = (await _datasets.GetAsync(dataset.DatasetId, ct)).MissingPairs;
        Assert.Equal(2, await Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM v_dataset_missing_pair WHERE dataset_id = {dataset.DatasetId}
            """).SingleAsync(ct));
        Assert.Contains(missing, p => p.SpeakerId == SpeakerUserId && p.HasCs && !p.HasVi);
        Assert.Contains(missing, p => p.SpeakerId == speaker.UserId && !p.HasCs && p.HasVi);
        var error = await Assert.ThrowsAsync<UnprocessableException>(() =>
            _datasets.ReleaseAsync(dataset.DatasetId, new ReleaseDatasetRequest(), AdminUserId, ct));
        Assert.Equal("dataset_incomplete", error.Code);
    }

    [Fact]
    public async Task PhatHanh_CauThieuMotBienThe_ThiBiChanVaNoiCanBoSung()
    {
        var (_, cs, _) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);

        var request = await NewRequest(recordingIds: [cs]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken)).Dataset;

        var loi = await Assert.ThrowsAsync<UnprocessableException>(
            () => _datasets.ReleaseAsync(dataset.DatasetId, new ReleaseDatasetRequest(), AdminUserId, TestContext.Current.CancellationToken));

        Assert.Equal("dataset_incomplete", loi.Code);
    }

    [Fact]
    public async Task TaiVe_DatasetChuaPhatHanh_ThiBiChan()
    {
        var (_, cs, _) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);

        var request = await NewRequest(recordingIds: [cs]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken)).Dataset;

        var loi = await Assert.ThrowsAsync<ConflictException>(
            () => _datasets.DownloadAsync(
                dataset.DatasetId, includeAudio: true, TestContext.Current.CancellationToken));

        Assert.Equal("dataset_not_released", loi.Code);
    }

    [Fact]
    public async Task LuuTru_DatasetDaPhatHanh_ThiRaTrangThaiArchived()
    {
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);

        var request = await NewRequest(recordingIds: [cs, vi]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken)).Dataset;

        await _datasets.ReleaseAsync(dataset.DatasetId, new ReleaseDatasetRequest(), AdminUserId, TestContext.Current.CancellationToken);
        var archived = await _datasets.ArchiveAsync(dataset.DatasetId, TestContext.Current.CancellationToken);

        Assert.Equal(DatasetStatus.Archived, archived.Status);
    }

    [Fact]
    public async Task TaoDataset_KhongCoBanDuyetDat_ThiBaoLoi()
    {
        var (_, cs, _) = await CreateApprovedPairAsync();

        // cs còn pending_review: không được tạo dataset rỗng rồi báo thành công.
        var request = await NewRequest(recordingIds: [cs]);

        var loi = await Assert.ThrowsAsync<UnprocessableException>(
            () => _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken));

        Assert.Equal("dataset_no_approved_recordings", loi.Code);
    }

    [Fact]
    public async Task Xoa_DatasetNhap_XoaDuocCaBanGhiLienKet()
    {
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);

        var request = await NewRequest(recordingIds: [cs, vi]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken)).Dataset;

        await _datasets.DeleteAsync(dataset.DatasetId, TestContext.Current.CancellationToken);

        Assert.False(await Db.Datasets.AnyAsync(
            d => d.DatasetId == dataset.DatasetId, TestContext.Current.CancellationToken));
        Assert.False(await Db.DatasetRecordings.AnyAsync(
            dr => dr.DatasetId == dataset.DatasetId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Xoa_DatasetDaPhatHanh_ThiBiChan()
    {
        var (_, cs, vi) = await CreateApprovedPairAsync();
        await MarkApprovedAsync(cs);
        await MarkApprovedAsync(vi);

        var request = await NewRequest(recordingIds: [cs, vi]);
        var dataset = (await _datasets.CreateAsync(request, AdminUserId, TestContext.Current.CancellationToken)).Dataset;
        await _datasets.ReleaseAsync(
            dataset.DatasetId, new ReleaseDatasetRequest(), AdminUserId, TestContext.Current.CancellationToken);

        var loi = await Assert.ThrowsAsync<ConflictException>(
            () => _datasets.DeleteAsync(dataset.DatasetId, TestContext.Current.CancellationToken));

        Assert.Equal("dataset_not_draft", loi.Code);
    }

    [Fact]
    public async Task TaoDataset_WithoutBatch_ChiNhanBanKhongCoWave()
    {
        var ct = TestContext.Current.CancellationToken;
        var uid = Guid.NewGuid().ToString("N")[..8];
        var (_, csNoWave, viNoWave) = await CreateApprovedPairAsync($"nb1-{uid}");
        await MarkApprovedAsync(csNoWave);
        await MarkApprovedAsync(viNoWave);

        var taskInWave = new WorkTask
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            Domain = "ItTechnology",
            Description = "Task trong wave",
            TargetQty = 1,
            Deadline = DateTimeOffset.UtcNow.AddDays(3),
            CreatedBy = AdminUserId
        };
        Db.WorkTasks.Add(taskInWave);
        await Db.SaveChangesAsync(ct);

        var (_, csInWave, viInWave) = await CreateApprovedPairAsync($"nb2-{uid}");
        await MarkApprovedAsync(csInWave);
        await MarkApprovedAsync(viInWave);
        await Db.Recordings
            .Where(r => r.RecordingId == csInWave || r.RecordingId == viInWave)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.TaskId, taskInWave.TaskId), ct);

        var result = await _datasets.CreateAsync(new CreateDatasetRequest
        {
            DatasetName = $"NoBatch {Guid.NewGuid():N}",
            Version = "v1",
            WithoutBatch = true
        }, AdminUserId, ct);

        var criteria = await Db.Datasets.AsNoTracking().Where(d => d.DatasetId == result.Dataset.DatasetId)
            .Select(d => d.FilterCriteria).SingleAsync(ct);
        using var filters = System.Text.Json.JsonDocument.Parse(criteria!);
        Assert.True(filters.RootElement.GetProperty("withoutBatch").GetBoolean());

        var wave = await Db.Waves.AsNoTracking().SingleAsync(w => w.WaveId == WaveId, ct);
        var selected = await NewRequest(recordingIds: [csInWave, viInWave]);
        var published = await _datasets.CreateAsync(selected, AdminUserId, ct);
        Assert.Equal(2, published.Dataset.RecordingCount);
        await _datasets.ReleaseAsync(published.Dataset.DatasetId, new(), AdminUserId, ct);
        await Db.Waves.Where(w => w.WaveId == WaveId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.WaveName, "Changed after release"), ct);
        var file = await _datasets.DownloadAsync(published.Dataset.DatasetId, true, ct);
        using var zip = new ZipArchive(file.Content);
        using var manifest = await System.Text.Json.JsonDocument.ParseAsync(
            zip.GetEntry("manifest.json")!.Open(), cancellationToken: ct);
        Assert.All(manifest.RootElement.GetProperty("recordings").EnumerateArray(),
            row => Assert.Equal(wave.WaveName, row.GetProperty("batchName").GetString()));

        var savedIds = await Db.DatasetRecordings.AsNoTracking()
            .Where(dr => dr.DatasetId == result.Dataset.DatasetId)
            .Select(dr => dr.RecordingId)
            .ToListAsync(ct);

        Assert.Contains(csNoWave, savedIds);
        Assert.Contains(viNoWave, savedIds);
        Assert.DoesNotContain(csInWave, savedIds);
        Assert.DoesNotContain(viInWave, savedIds);
    }

    [Fact]
    public async Task XuatDuLieu_LocTheoWaveVaWithoutBatch_DungPhamVi()
    {
        var ct = TestContext.Current.CancellationToken;
        var uid = Guid.NewGuid().ToString("N")[..8];
        var (_, csNoWave, viNoWave) = await CreateApprovedPairAsync($"ex1-{uid}");
        await MarkApprovedAsync(csNoWave);
        await MarkApprovedAsync(viNoWave);

        var taskInWave = new WorkTask
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            Domain = "ItTechnology",
            Description = "Task trong wave export",
            TargetQty = 1,
            Deadline = DateTimeOffset.UtcNow.AddDays(3),
            CreatedBy = AdminUserId
        };
        Db.WorkTasks.Add(taskInWave);
        await Db.SaveChangesAsync(ct);

        var (_, csInWave, viInWave) = await CreateApprovedPairAsync($"ex2-{uid}");
        await MarkApprovedAsync(csInWave);
        await MarkApprovedAsync(viInWave);
        await Db.Recordings
            .Where(r => r.RecordingId == csInWave || r.RecordingId == viInWave)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.TaskId, taskInWave.TaskId), ct);

        var noBatchZip = await _datasets.ExportSpeakersAsync(
            new ExportSpeakerDataRequest { WithoutBatch = true }, ct);
        using (var archive = new ZipArchive(noBatchZip.Content, ZipArchiveMode.Read))
        {
            var metaEntry = archive.Entries.First(e => e.Name == "metadata.csv");
            using var reader = new StreamReader(metaEntry.Open());
            var csv = await reader.ReadToEndAsync(ct);
            Assert.Contains(csNoWave, csv);
            Assert.DoesNotContain(csInWave, csv);
        }

        var waveZip = await _datasets.ExportSpeakersAsync(
            new ExportSpeakerDataRequest { WaveIds = [WaveId] }, ct);
        using (var archive = new ZipArchive(waveZip.Content, ZipArchiveMode.Read))
        {
            var metaEntry = archive.Entries.First(e => e.Name == "metadata.csv");
            using var reader = new StreamReader(metaEntry.Open());
            var csv = await reader.ReadToEndAsync(ct);
            Assert.Contains(csInWave, csv);
            Assert.DoesNotContain(csNoWave, csv);
        }
    }
}
