using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CodeSwitchLabel.Services.Implementations;

internal static class RecordingMapper
{
    public static RecordingDto ToDto(this Recording r) =>
        new(r.RecordingId, r.ScriptId, r.SentenceVariant, r.SpeakerId, r.TaskId,
            r.Status, r.AudioFormat, r.DurationSec, r.RecordedAt, r.QcMetrics);
}

public class RecordingService(
    IRecordingRepository recordings,
    IScriptRepository scripts,
    IScriptProposalRepository proposals,
    ITaskRepository tasks,
    IObjectStorage storage,
    IAudioProcessor audio,
    ISystemConfigService config,
    ITaskProgressTracker taskTracker,
    IOptions<AudioOptions> audioOptions,
    TimeProvider clock,
    IServiceScopeFactory scopes,
    ILogger<RecordingService> logger) : IRecordingService
{
    private readonly AudioOptions _audio = audioOptions.Value;

    public async Task<UploadRecordingResult> UploadAsync(
        UploadRecordingCommand command, CancellationToken ct = default)
    {
        EnsureSizeWithinLimit(command.Length);

        // Kiểm quyền và trùng lặp TRƯỚC khi đụng tới file — không bắt ffmpeg làm việc
        // cho một request đằng nào cũng bị từ chối.
        var taskId = await EnsureCanRecordAsync(command, ct);

        // Chặn sớm quá số lần thu trước khi ghi file + chạy ffmpeg tốn kém.
        _ = await NextTakeAsync(command, ct);

        var workDir = Path.Combine(Path.GetTempPath(), "csl-audio");
        Directory.CreateDirectory(workDir);

        var fileId = Guid.NewGuid().ToString("N");

        // Tên file gốc và file WAV đầu ra PHẢI khác nhau: client gửi sẵn WAV thì cả hai cùng đuôi,
        // mà ffmpeg từ chối ghi đè chính file đang đọc.
        var inputPath = Path.Combine(workDir, fileId + "-source" + SafeExtension(command.FileName));
        var wavPath = Path.Combine(workDir, fileId + "-16k.wav");

        try
        {
            await using (var file = File.Create(inputPath))
            {
                await command.Audio.CopyToAsync(file, ct);
            }

            // Kiểm lại byte thực tế đã ghi, không chỉ tin IFormFile.Length do client khai báo.
            EnsureSizeWithinLimit(new FileInfo(inputPath).Length);

            var probe = await ConvertAndMeasureAsync(inputPath, wavPath, ct);

            // QC giờ đo thêm khoảng lặng/âm lượng và ghi lại toàn bộ kết quả vào qc_metrics.
            var (issues, qcReport) = await RunQualityChecksAsync(probe, wavPath, ct);
            var now = clock.GetUtcNow();

            var take = await NextTakeAsync(command, ct);

            // Mã bản ghi do database sinh: r_cs_/r_vi_ + 9 hoặc 12 chữ số của cặp câu,
            // kèm _u<speaker> để hai người thu cùng câu không đụng mã, thu lại thì thêm _tN.
            var recordingId = await recordings.GenerateIdAsync(
                command.ScriptId, command.SentenceVariant, take, command.SpeakerId, ct);

            // Thêm hậu tố fileId để hai lượt thu đua nhau cùng take không ghi đè S3 của nhau:
            // key cũ xác định theo recordingId nên lượt thua 409 xoá nhầm file của lượt thắng.
            var key = $"recordings/{now:yyyy}/{now:MM}/{recordingId}-{fileId[..8]}.wav";

            await storage.UploadAsync(key, wavPath, "audio/wav", ct);

            var recording = new Recording
            {
                RecordingId = recordingId,
                SentenceVariant = command.SentenceVariant,
                ScriptId = command.ScriptId,
                SpeakerId = command.SpeakerId,
                TaskId = taskId,
                CloudLink = storage.GetObjectUrl(key),
                AudioFormat = "wav",

                // Trượt kiểm tra vẫn lưu cả hàng lẫn file, đúng trạng thái qc_failed của lược đồ,
                // nhờ vậy vẫn đếm được mỗi người trượt bao nhiêu lần.
                Status = issues.Count == 0 ? RecordingStatus.PendingReview : RecordingStatus.QcFailed,

                DurationSec = probe.DurationSec,
                QcMetrics = RecordingQcJson.Serialize(qcReport),
                RecordedAt = now
            };

            var commitStarted = false;
            try
            {
                // Lưu bản ghi và cập nhật tiến độ task trong cùng một transaction.
                await using var transaction = await recordings.BeginTransactionAsync(ct);
                await EnsureScriptReadyAsync(command.ScriptId, true, ct);

                // Thu lại: bản đang hiệu lực bị thay thế, không xoá file cũ. Khoá dòng
                // để Reviewer đang duyệt cùng lúc không ghi đè trạng thái.
                var oldTake = recording.Status == RecordingStatus.PendingReview
                    ? await recordings.LockActiveTakeAsync(
                        command.ScriptId, command.SentenceVariant, command.SpeakerId, ct)
                    : null;

                // Serialize the final package check with assignment changes and cancellation.
                if (taskId is { } assignedTaskId)
                {
                    await tasks.GetForUpdateAsync(assignedTaskId, ct);
                    await EnsureCanRecordInTaskAsync(command, assignedTaskId, ct);
                }

                if (oldTake is not null)
                {
                    if (await recordings.IsInLockedDatasetAsync(oldTake.RecordingId, ct))
                    {
                        throw new ConflictException(
                            "recording_locked_in_dataset",
                            $"Bản ghi {oldTake.RecordingId} đã nằm trong dataset đã phát hành nên không thu lại được.");
                    }

                    oldTake.Status = RecordingStatus.Rejected;
                    oldTake.DiscardedAt = now;
                    oldTake.DiscardedBy = command.SpeakerId;
                    oldTake.DiscardNote = "Speaker thu lại, thay bằng bản mới.";

                    // Rút khỏi hàng duyệt và mở lại task_script nếu cặp đã completed.
                    await taskTracker.OnRecordingReturnedAsync(oldTake, oldTake.TaskId ?? taskId, ct);
                }

                recordings.Add(recording);
                try
                {
                    await recordings.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (IsUniqueViolation(ex))
                {
                    throw new ConflictException(
                        "recording_already_exists",
                        $"Bạn đã có bản {command.SentenceVariant} đang chờ duyệt hoặc đã được duyệt cho cặp câu {command.ScriptId}.");
                }

                // vừa lưu bản ghi là tính lại task thu âm VÀ tự đẩy bản chờ duyệt
                // vào hàng chờ của các task duyệt đang mở cùng đợt (không có thì thôi —
                // bản thu ngoài task/ngoài đợt vẫn nằm ở hàng chờ chung như trước).
                await taskTracker.OnRecordingSubmittedAsync(recording, ct, replacement: oldTake != null);

                if (transaction is not null)
                {
                    commitStarted = true;
                    await transaction.CommitAsync(ct);
                }
            }
            catch
            {
                // A dropped commit acknowledgement is ambiguous. Never delete on uncertainty.
                if (!commitStarted)
                    await TryDeleteOrphanAsync(key);
                else
                    await CheckCommitAsync(recording, key);
                throw;
            }

            return new UploadRecordingResult(recording.ToDto(), issues.Count == 0, issues, take, qcReport);
        }
        finally
        {
            TryDeleteFile(inputPath);
            TryDeleteFile(wavPath);
        }
    }

    public async Task<PagedResult<RecordingDto>> SearchAsync(
        RecordingSearchRequest request, long? ownerOnlyUserId, CancellationToken ct = default)
    {
        // Speaker chỉ thấy bản của chính mình, bất kể họ lọc theo speakerId nào.
        var speakerId = ownerOnlyUserId ?? request.SpeakerId;

        var (items, total) = await recordings.SearchAsync(
            speakerId, request.ScriptId, request.Status,
            request.From, request.To, request.Domain?.Trim(),
            request.Page, request.PageSize,
            request.ToSort<RecordingSortField>(), ct, request.WaveId, request.TaskId);

        return new PagedResult<RecordingDto>(
            [.. items.Select(r => r.ToDto())], request.Page, request.PageSize, total);
    }

    public async Task<RecordingDto> GetAsync(
        string recordingId, long? ownerOnlyUserId, CancellationToken ct = default) =>
        (await LoadAccessibleAsync(recordingId, ownerOnlyUserId, ct)).ToDto();

    public async Task<AudioUrlDto> GetAudioUrlAsync(
        string recordingId, long? ownerOnlyUserId, CancellationToken ct = default)
    {
        var recording = await LoadAccessibleAsync(recordingId, ownerOnlyUserId, ct);

        var key = storage.GetObjectKey(recording.CloudLink)
                  ?? throw new UnprocessableException(
                      "external_recording",
                      $"Bản ghi {recordingId} trỏ tới một kho lưu trữ khác, hệ thống không cấp link nghe được.");

        var (url, expiresAt) = await storage.GetDownloadUrlAsync(key, ct);

        return new AudioUrlDto(url, expiresAt);
    }

    // ----------------------------------------------------------------- nội bộ

    private void EnsureSizeWithinLimit(long length)
    {
        if (length <= 0)
        {
            throw new UnprocessableException("empty_audio", "File âm thanh rỗng.");
        }

        if (length > _audio.MaxUploadMegabytes * 1024L * 1024L)
        {
            throw new UnprocessableException(
                "audio_too_large", $"File vượt quá giới hạn {_audio.MaxUploadMegabytes} MB.");
        }
    }

    private async Task EnsureScriptReadyAsync(string scriptId, bool lockScript, CancellationToken ct)
    {
        var script = (lockScript
            ? await scripts.GetForUpdateAsync(scriptId, ct)
            : await scripts.GetAsync(scriptId, ct))
                     ?? throw NotFoundException.Script(scriptId);

        if (script.Status != ScriptStatus.Validated)
        {
            throw new ConflictException(
                "script_not_recordable",
                $"Cặp câu {script.ScriptId} đang ở trạng thái {script.Status}, chỉ thu âm được câu đã duyệt nội dung.");
        }

        // Chờ xử lý đề xuất trước khi thu để âm thanh khớp với nội dung đã chốt.
        if (await proposals.HasPendingAsync(scriptId, ct))
        {
            throw new ConflictException(
                "script_has_pending_proposal",
                $"Cặp câu {script.ScriptId} đang có đề xuất chờ Reviewer xử lý nên tạm chưa thu âm được.");
        }
    }

    /// <returns>Task mà bản ghi thuộc về, hoặc null nếu thu ngoài task.</returns>
    private async Task<long?> EnsureCanRecordAsync(UploadRecordingCommand command, CancellationToken ct)
    {
        await EnsureScriptReadyAsync(command.ScriptId, false, ct);

        // Gói câu cố định: thu lại bản đang chờ duyệt/đã đạt được, bản cũ bị thay trong
        // transaction upload. Chỉ dataset đã release/archived mới khoá bản cũ.
        if (await recordings.GetActiveTakeAsync(
                command.ScriptId, command.SentenceVariant, command.SpeakerId, ct) is { } active
            && await recordings.IsInLockedDatasetAsync(active.RecordingId, ct))
        {
            throw new ConflictException(
                "recording_locked_in_dataset",
                $"Bản ghi {active.RecordingId} đã nằm trong dataset đã phát hành nên không thu lại được.");
        }

        if (command.TaskId is { } taskId)
        {
            return await EnsureCanRecordInTaskAsync(command, taskId, ct);
        }

        // Không gửi taskId nhưng cặp câu lại đang nằm trong task của chính người này thì tự gắn vào task.
        var ownTaskId = await recordings.FindOwnTaskContainingScriptAsync(
            command.SpeakerId, command.ScriptId, ct);

        return ownTaskId.HasValue ? await EnsureBeforeDeadlineAsync(ownTaskId.Value, ct) : null;
    }

    private async Task<long> EnsureCanRecordInTaskAsync(
        UploadRecordingCommand command, long taskId, CancellationToken ct)
    {
        if (await recordings.FindRecordableTaskIdAsync(taskId, command.SpeakerId, command.ScriptId, ct) is null)
        {
            throw new ForbiddenException(
                "task_not_recordable",
                $"Cặp câu {command.ScriptId} không thuộc gói thu âm của bạn trong task #{taskId}.");
        }

        return await EnsureBeforeDeadlineAsync(taskId, ct);
    }

    private async Task<long> EnsureBeforeDeadlineAsync(long taskId, CancellationToken ct)
    {
        if (await tasks.IsHardLockedAsync(taskId, clock.GetUtcNow(), ct))
        {
            throw new ConflictException(
                "task_deadline_passed",
                $"Task #{taskId} đang khóa nộp. Kiểm tra thời gian ghi âm hoặc liên hệ Task Manager.");
        }

        return taskId;
    }

    private async Task<int> NextTakeAsync(UploadRecordingCommand command, CancellationToken ct)
    {
        var take = await recordings.CountTakesAsync(
            command.ScriptId, command.SentenceVariant, command.SpeakerId, ct) + 1;
        var maxTake = await config.GetIntAsync(ConfigKeys.RecordingMaxTake, 99, ct);

        if (take > maxTake)
        {
            throw new ConflictException(
                "too_many_takes",
                $"Cặp câu {command.ScriptId} đã thu {take - 1} lần cho biến thể này, vượt mức {maxTake} lần.");
        }

        return take;
    }

    private async Task<AudioProbeResult> ConvertAndMeasureAsync(
        string inputPath, string wavPath, CancellationToken ct)
    {
        AudioProbeResult probe;

        try
        {
            await audio.ConvertToWavAsync(inputPath, wavPath, ct);

            if (!File.Exists(wavPath))
            {
                throw new AudioProcessingException(
                    $"Bộ xử lý âm thanh không tạo file đầu ra: {wavPath}");
            }

            var wavLength = new FileInfo(wavPath).Length;
            if (wavLength <= 0)
            {
                throw new AudioProcessingException(
                    "Bộ xử lý âm thanh tạo file WAV rỗng.");
            }

            // Đo trên file WAV SAU khi chuyển, không đo file gốc: trình duyệt ghi WebM theo kiểu
            // phát trực tiếp nên phần đầu file thường không có thời lượng.
            probe = await audio.ProbeAsync(wavPath, ct);
        }
        catch (AudioProcessingException ex)
        {
            throw new UnprocessableException("invalid_audio", $"Không xử lý được file âm thanh: {ex.Message}");
        }

        if (probe.DurationSec <= 0)
        {
            // Không lưu được dưới dạng qc_failed: cột duration_sec có ràng buộc lớn hơn 0.
            throw new UnprocessableException("invalid_audio", "File âm thanh không có nội dung.");
        }

        return probe;
    }

    /// <summary>
    /// Chạy trọn bộ kiểm tra tự động: thời lượng, khoảng lặng đầu/cuối, âm lượng.
    /// Trả cả danh sách lỗi (để chốt qc_failed) lẫn báo cáo đầy đủ (để ghi vào qc_metrics).
    /// Mọi ngưỡng đọc từ system_config; thiếu hàng thì dùng mặc định ghi kèm.
    /// </summary>
    private async Task<(IReadOnlyList<QcIssueDto> Issues, RecordingQcReport Report)> RunQualityChecksAsync(
        AudioProbeResult probe, string wavPath, CancellationToken ct)
    {
        var qc = RecordingQcSettings.From(await config.GetAllAsync(ct));

        AudioSignalMetrics signal;
        try
        {
            signal = await audio.AnalyzeSignalAsync(
                wavPath, probe.DurationSec, qc.SilenceNoiseDb, qc.SilenceMinDurationSec, ct);
        }
        catch (AudioProcessingException ex)
        {
            throw new UnprocessableException("invalid_audio", $"Không phân tích được file âm thanh: {ex.Message}");
        }

        var issues = RecordingQcEvaluator.Evaluate(
            probe.DurationSec, signal, qc.MinDurationSec, qc.MaxDurationSec,
            qc.MaxLeadingSilenceSec, qc.MaxTrailingSilenceSec, qc.MinMeanVolumeDb, qc.MaxPeakDb);

        var report = new RecordingQcReport(
            issues.Count == 0,
            probe.DurationSec,
            signal.LeadingSilenceSec,
            signal.TrailingSilenceSec,
            signal.MeanVolumeDb,
            signal.MaxVolumeDb,
            signal.ClippingSuspected,
            issues);

        return (issues, report);
    }

    private async Task<Recording> LoadAccessibleAsync(
        string recordingId, long? ownerOnlyUserId, CancellationToken ct)
    {
        var recording = await recordings.GetAsync(recordingId, ct);

        // Speaker hỏi bản ghi của người khác thì trả 404 như thể không tồn tại, không trả 403 —
        // trả 403 là vô tình xác nhận rằng mã đó có thật.
        if (recording is null || (ownerOnlyUserId.HasValue && recording.SpeakerId != ownerOnlyUserId.Value))
        {
            throw new NotFoundException("recording_not_found", $"Không tìm thấy bản ghi {recordingId}.");
        }

        return recording;
    }

    /// <summary>
    /// Chỉ lấy phần đuôi file để ffmpeg đoán định dạng. Tên file do client gửi KHÔNG BAO GIỜ
    /// được dùng làm đường dẫn — chặn kiểu tấn công ../../ ghi đè file hệ thống.
    /// </summary>
    private static string SafeExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);

        return ext is { Length: > 1 and <= 6 } && ext.Skip(1).All(char.IsLetterOrDigit)
            ? ext.ToLowerInvariant()
            : ".bin";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // File tạm đang bị khoá — hệ điều hành sẽ dọn thư mục tạm sau.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task CheckCommitAsync(Recording recording, string key)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IRecordingRepository>();
            var saved = await repository.GetAsync(recording.RecordingId, CancellationToken.None);
            if (saved?.CloudLink == recording.CloudLink) return;
            // A competing upload owns this ID. Our unique object cannot be referenced.
            if (saved is not null)
            {
                await TryDeleteOrphanAsync(key);
                return;
            }
            // Absence alone cannot rule out a commit still in flight.
            logger.LogWarning("Commit outcome unknown. Retaining audio {Key} for reconciliation", key);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cannot verify recording commit. Retaining audio {Key}", key);
        }
    }

    private async Task TryDeleteOrphanAsync(string key)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Không dọn được file mồ côi {Key} trong kho lưu trữ", key);
        }
    }

    /// <summary>
    /// Vi phạm unique index (23505): hai lượt thu cùng (script, variant) đua nhau qua
    /// HasActiveRecording. Khác với lỗi DB thật — ca này dịch thành 409 để client thu lại.
    /// </summary>
    private static bool IsUniqueViolation(DbUpdateException ex)
    {
        return ex.InnerException is PostgresException pg && pg.SqlState == PostgresErrorCodes.UniqueViolation;
    }

    /// <summary>
    /// Dọn file tạm quá 24h còn sót sau crash. Gọi lúc khởi động để thư mục tạm không phình.
    /// </summary>
    public static void CleanupStaleTempFiles(ILogger? fileLogger = null)
    {
        try
        {
            var workDir = Path.Combine(Path.GetTempPath(), "csl-audio");
            if (!Directory.Exists(workDir)) return;

            var cutoff = DateTime.UtcNow.AddHours(-24);
            foreach (var file in Directory.GetFiles(workDir))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex)
        {
            fileLogger?.LogWarning(ex, "Không dọn được thư mục âm thanh tạm");
        }
    }
}
