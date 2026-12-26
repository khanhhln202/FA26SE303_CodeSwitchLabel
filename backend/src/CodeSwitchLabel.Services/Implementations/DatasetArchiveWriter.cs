using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Implementations;

internal sealed record DatasetExportRow(string RecordingId, string CloudLink, string ScriptId,
    SentenceVariant SentenceVariant, long SpeakerId, string CsContent, string ViContent,
    decimal DurationSec, long? WaveId, string? WaveName);

internal sealed record SpeakerExportPair(Recording? Cs, Recording? Vi)
{
    public AppUser Speaker => Cs!.Speaker;
    public Script Script => Cs!.Script;
}

internal sealed class DatasetArchiveWriter(IObjectStorage storage, ILogger logger)
{
    private static FileStream CreateTemporaryStream() => new(
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.DeleteOnClose);

    private async Task<string> SignAudioAsync(DatasetExportRow row, CancellationToken ct)
    {
        try
        {
            var key = storage.GetObjectKey(row.CloudLink);
            if (string.IsNullOrWhiteSpace(key)) throw new IOException("Missing audio key.");
            await storage.CheckObjectAsync(key, ct);
            var url = (await storage.GetDownloadUrlAsync(key, ct)).Url;
            if (string.IsNullOrWhiteSpace(url)) throw new IOException("Missing audio URL.");
            return url;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not verify or sign audio URL for recording {RecordingId}.", row.RecordingId);
            throw new ServiceUnavailableException("export_audio_unavailable",
                $"Không tạo được liên kết âm thanh cho bản ghi {row.RecordingId}.");
        }
    }

    public async Task<DatasetFileDto> WriteDatasetAsync(Dataset dataset, DatasetExportRow[] rows,
        bool includeAudio, CancellationToken ct)
    {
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

                // Task.WhenAll preserves input order even if storage replies out of order.
                var urls = new List<string>();
                if (!includeAudio)
                {
                    foreach (var batch in rows.Chunk(8))
                    {
                        ct.ThrowIfCancellationRequested();
                        urls.AddRange(await Task.WhenAll(batch.Select(row => SignAudioAsync(row, ct))));
                    }
                }

                for (var i = 0; i < rows.Length; i++)
                {
                    var r = rows[i];
                    var url = includeAudio ? null : urls[i];
                    var key = includeAudio ? storage.GetObjectKey(r.CloudLink) : null;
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

    public async Task<DatasetFileDto> WriteSpeakersAsync(List<SpeakerExportPair> pairs,
        string date, string fileName, CancellationToken ct)
    {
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

    private static string DomainLabel(string domain) => domain switch
    {
        "ItTechnology" => "IT/Technology",
        "Education" => "Education",
        "DailyLife" => "Daily Life",
        // Chủ đề tự tạo: xuất đúng code để file nhập lại vẫn nhận ra.
        _ => domain
    };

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
}
