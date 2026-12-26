using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Storage;

namespace CodeSwitchLabel.Services.Common;

public sealed record ConsentProfileSnapshot(
    string FullName,
    string Email,
    string? Phone,
    short? BirthYear,
    string? BirthPlace,
    string? Province,
    string? Region,
    string? Gender,
    decimal? EnglishLevel,
    string? Occupation,
    string? Major);

public static class ConsentEvidence
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly byte[] JpegSignature = [255, 216, 255];

    internal static async Task<string> ResolveVersionAsync(IUserRepository users, string? requested, CancellationToken ct)
    {
        var version = string.IsNullOrWhiteSpace(requested)
            ? await users.GetActiveConsentVersionAsync(ct)
              ?? throw new UnprocessableException(
                  "consent_document_missing",
                  "Chưa có bản cam kết nào đang hiệu lực. Admin phát hành một bản ở "
                  + "POST /api/admin/consent-documents trước khi mời người dùng đồng ý.")
            : requested.Trim();

        // Database cũng chặn (khoá ngoại V39), nhưng lúc đó người dùng nhận một lỗi ràng buộc
        // thay vì câu nói rõ phải làm gì.
        if (!await users.ConsentVersionExistsAsync(version, ct))
        {
            throw new UnprocessableException(
                "consent_version_unknown",
                $"Không có bản cam kết phiên bản \"{version}\". "
                + "Lấy bản đang hiệu lực ở GET /api/consent.");
        }

        return version;
    }

    public static string CreateProfileSnapshot(AppUser user)
    {
        var profile = user.SpeakerProfile;
        return JsonSerializer.Serialize(new ConsentProfileSnapshot(
            user.FullName,
            user.Email,
            user.Phone,
            profile?.BirthYear,
            profile?.BirthPlace,
            profile?.Province,
            profile?.Region?.ToString(),
            profile?.Gender?.ToString(),
            profile?.EnglishLevel,
            profile?.Occupation?.ToString(),
            profile?.Major), JsonOptions);
    }

    public static ConsentProfileSnapshot? ParseProfileSnapshot(string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot)) return null;

        try
        {
            return JsonSerializer.Deserialize<ConsentProfileSnapshot>(snapshot, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<string> SaveSignatureAsync(
        IObjectStorage storage, string? dataUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
        {
            throw new UnprocessableException(
                "consent_signature_required", "Phải gửi ảnh chữ ký điện tử.");
        }

        var separator = dataUrl.IndexOf(',');
        var header = separator < 0 ? string.Empty : dataUrl[..separator];
        var contentType = header switch
        {
            "data:image/png;base64" => "image/png",
            "data:image/jpeg;base64" => "image/jpeg",
            _ => throw new UnprocessableException(
                "consent_signature_invalid", "Chữ ký phải là ảnh PNG hoặc JPEG dạng data URL.")
        };
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(dataUrl[(separator + 1)..]);
        }
        catch (FormatException)
        {
            throw new UnprocessableException(
                "consent_signature_invalid", "Dữ liệu ảnh chữ ký không phải Base64 hợp lệ.");
        }

        if (bytes.Length is 0 or > 1_000_000
            || (contentType == "image/png"
                ? !bytes.AsSpan().StartsWith(PngSignature)
                : !bytes.AsSpan().StartsWith(JpegSignature)))
        {
            throw new UnprocessableException(
                "consent_signature_invalid", "Ảnh chữ ký rỗng, quá lớn hoặc sai định dạng.");
        }

        var extension = contentType == "image/png" ? ".png" : ".jpg";
        var key = $"consent-signatures/{Guid.NewGuid():N}{extension}";
        var path = Path.Combine(Path.GetTempPath(), $"consent-signature-{Guid.NewGuid():N}{extension}");

        try
        {
            await File.WriteAllBytesAsync(path, bytes, ct);
            await storage.UploadAsync(key, path, contentType, ct);
        }
        finally
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return key;
    }
}
