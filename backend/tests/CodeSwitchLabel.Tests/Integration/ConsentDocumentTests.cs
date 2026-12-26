using System.Net;
using System.Text;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Net.Http;
using CodeSwitchLabel.Tests.Infrastructure;
using Npgsql;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Nội dung bản cam kết (V39).
///
/// <para>
/// Trước V39 hệ thống chỉ lưu MÃ phiên bản, còn chữ nằm trong mã nguồn frontend — sửa một
/// chữ bên đó là mọi người đã ký 'v1' bỗng "đã đồng ý" một văn bản khác mà không để lại dấu
/// vết. Với cam kết về dữ liệu sinh trắc giọng nói, phải đọc lại được chính xác người thứ N
/// đã đồng ý chữ gì.
/// </para>
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class ConsentDocumentTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
    private const string SignatureDataUrl =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/l3sAAAAASUVORK5CYII=";

    [Fact]
    public async Task NopPdf_BatBuocVaTaiLaiDuocNguyenBan()
    {
        var ct = TestContext.Current.CancellationToken;
        var token = await GetSpeakerTokenAsync();
        var userId = await LayUserIdAsync(token);
        var active = await GetAsync("/api/consent");
        using var activeDoc = JsonDocument.Parse(await active.Content.ReadAsStringAsync(ct));
        var version = activeDoc.RootElement.GetProperty("version").GetString()!;

        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.7\n% test consent document\n%%EOF");
        using (var missing = new MultipartFormDataContent())
        {
            missing.Add(new StringContent(version), "Version");
            var missingResult = await PostMultipartAsync("/api/auth/consent", missing, token);
            Assert.Equal(HttpStatusCode.BadRequest, missingResult.StatusCode);
        }

        using (var fake = new MultipartFormDataContent())
        {
            fake.Add(new StringContent(version), "Version");
            var fakeFile = new ByteArrayContent(Encoding.ASCII.GetBytes("not a pdf"));
            fakeFile.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            fake.Add(fakeFile, "document", "fake.pdf");
            var fakeResult = await PostMultipartAsync("/api/auth/consent", fake, token);
            Assert.Equal(HttpStatusCode.BadRequest, fakeResult.StatusCode);
        }

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(version), "Version");
        var file = new ByteArrayContent(pdfBytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "document", "giay-dong-y-v1.pdf");

        var uploaded = await PostMultipartAsync("/api/auth/consent", form, token);
        Assert.Equal(HttpStatusCode.NoContent, uploaded.StatusCode);

        var consent = await GetAsync("/api/me/consent", token);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        using var consentDoc = JsonDocument.Parse(await consent.Content.ReadAsStringAsync(ct));
        Assert.Equal("giay-dong-y-v1.pdf",
            consentDoc.RootElement.GetProperty("documentName").GetString());
        Assert.False(string.IsNullOrWhiteSpace(
            consentDoc.RootElement.GetProperty("documentKey").GetString()));

        var speakerDownload = await GetAsync("/api/me/consent/document", token);
        Assert.Equal(HttpStatusCode.OK, speakerDownload.StatusCode);
        Assert.Equal("application/pdf",
            speakerDownload.Content.Headers.ContentType?.MediaType);
        Assert.Equal(pdfBytes, await speakerDownload.Content.ReadAsByteArrayAsync(ct));

        var admin = await GetAdminTokenAsync();
        var adminDownload = await GetAsync(
            $"/api/admin/users/{userId}/consent/document", admin);
        Assert.Equal(HttpStatusCode.OK, adminDownload.StatusCode);
        Assert.Equal(pdfBytes, await adminDownload.Content.ReadAsByteArrayAsync(ct));

        var sameVersion = await PostAsync("/api/me/consent", new
        {
            consentAccepted = true, consentVersion = version, signatureDataUrl = SignatureDataUrl
        }, token);
        Assert.Equal(HttpStatusCode.OK, sameVersion.StatusCode);
        var retained = await GetAsync("/api/me/consent/document", token);
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
        Assert.Equal(pdfBytes, await retained.Content.ReadAsByteArrayAsync(ct));

        var nextVersion = $"v-next-{Guid.NewGuid():N}"[..20];
        await using var connection = new NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync(ct);
        await using var insert = new NpgsqlCommand("""
            INSERT INTO consent_document (version, title, body, effective_from, is_active)
            VALUES (@version, 'New consent', 'New consent text.', CURRENT_DATE, FALSE)
            """, connection);
        insert.Parameters.AddWithValue("version", nextVersion);
        await insert.ExecuteNonQueryAsync(ct);

        var accepted = await PostAsync("/api/me/consent", new
        {
            consentAccepted = true, consentVersion = nextVersion, signatureDataUrl = SignatureDataUrl
        }, token);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using var updatedConsent = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync(ct));
        Assert.Equal(nextVersion, updatedConsent.RootElement.GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Null, updatedConsent.RootElement.GetProperty("documentKey").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync("/api/me/consent/document", token)).StatusCode);
    }
    /// <summary>
    /// Đọc được KHI CHƯA ĐĂNG NHẬP — người ta phải đọc điều khoản trước khi tạo tài khoản.
    /// Bắt đăng nhập ở đây là bắt người dùng đồng ý với thứ chưa được đọc.
    /// </summary>
    [Fact]
    public async Task BanDangHieuLuc_DocDuocKhiChuaDangNhap()
    {
        var ct = TestContext.Current.CancellationToken;

        var res = await GetAsync("/api/consent");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;

        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("version").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("title").GetString()));
        Assert.True(root.GetProperty("isActive").GetBoolean());

        // Nội dung phải giữ xuống dòng: bố cục điều khoản nằm ở đó.
        var body = root.GetProperty("body").GetString();
        Assert.False(string.IsNullOrWhiteSpace(body));
        Assert.Contains('\n', body!);
    }

    [Fact]
    public async Task Admin_XuatPdfChungTuKyVaTuChoiTaiKhoanChuaKy()
    {
        var ct = TestContext.Current.CancellationToken;
        var admin = await GetAdminTokenAsync();
        Assert.Equal(HttpStatusCode.NoContent,
            (await PutAsync("/api/admin/config/system.contact_email",
                new { value = "privacy@example.org" }, admin)).StatusCode);

        var unsignedResponse = await PostAsync("/api/auth/register-speaker", new
        {
            fullName = "Chưa ký",
            email = $"unsigned-{Guid.NewGuid():N}@codeswitchlabel.local",
            password = "Volunteer@123"
        });
        Assert.Equal(HttpStatusCode.OK, unsignedResponse.StatusCode);
        using var unsignedBody = JsonDocument.Parse(await unsignedResponse.Content.ReadAsStringAsync(ct));
        var unsignedToken = unsignedBody.RootElement.GetProperty("accessToken").GetString()!;
        var unsignedId = await LayUserIdAsync(unsignedToken);
        var denied = await GetAsync($"/api/admin/users/{unsignedId}/consent.pdf", admin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.StatusCode);

        var signedResponse = await PostAsync("/api/auth/register-speaker", new
        {
            fullName = "Đã ký",
            email = $"signed-{Guid.NewGuid():N}@codeswitchlabel.local",
            password = "Volunteer@123",
            consentAccepted = true,
            signatureDataUrl = SignatureDataUrl,
            speakerProfile = new { birthYear = (short)2000, province = "Cần Thơ" }
        });
        Assert.Equal(HttpStatusCode.OK, signedResponse.StatusCode);
        using var signedBody = JsonDocument.Parse(await signedResponse.Content.ReadAsStringAsync(ct));
        var signedToken = signedBody.RootElement.GetProperty("accessToken").GetString()!;
        var signedId = await LayUserIdAsync(signedToken);

        await using var connection = new NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT profile_snapshot->>'province' FROM user_consent_signature WHERE user_id = @id", connection);
        command.Parameters.AddWithValue("id", signedId);
        Assert.Equal("Cần Thơ", (string?)await command.ExecuteScalarAsync(ct));

        await PutAsync("/api/admin/config/system.contact_email", new { value = "not-an-email" }, admin);
        var invalidContact = await GetAsync($"/api/admin/users/{signedId}/consent.pdf", admin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidContact.StatusCode);

        await PutAsync("/api/admin/config/system.contact_email",
            new { value = "privacy@example.org" }, admin);
        var pdf = await GetAsync($"/api/admin/users/{signedId}/consent.pdf", admin);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        var bytes = await pdf.Content.ReadAsByteArrayAsync(ct);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));

        using var active = JsonDocument.Parse(await (await GetAsync("/api/consent")).Content.ReadAsStringAsync(ct));
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(active.RootElement.GetProperty("version").GetString()!), "Version");
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "document", "replacement.pdf");
        Assert.Equal(HttpStatusCode.NoContent, (await PostMultipartAsync("/api/auth/consent", form, signedToken)).StatusCode);
        var stale = await GetAsync($"/api/admin/users/{signedId}/consent.pdf", admin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);
        Assert.Contains("consent_evidence_incomplete", await stale.Content.ReadAsStringAsync(ct));
        var original = await GetAsync($"/api/admin/users/{signedId}/consent/document", admin);
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync(ct));
    }

    [Fact]
    public async Task DocLaiDuocMotPhienBanCuThe()
    {
        var ct = TestContext.Current.CancellationToken;

        var hienHanh = await GetAsync("/api/consent");
        using var doc = JsonDocument.Parse(await hienHanh.Content.ReadAsStringAsync(ct));
        var version = doc.RootElement.GetProperty("version").GetString();

        var res = await GetAsync($"/api/consent/{version}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var theoMa = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        Assert.Equal(version, theoMa.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task PhienBanKhongTonTai_Tra404()
    {
        var res = await GetAsync("/api/consent/v999-khong-ton-tai");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    /// <summary>
    /// Cửa chặn chính: không ghi nhận được đồng ý với một phiên bản không có nội dung.
    /// Thiếu nó thì bảng nội dung chỉ là trang trí.
    /// </summary>
    [Fact]
    public async Task DongYVoiPhienBanBiaDat_Tra422()
    {
        var token = await GetSpeakerTokenAsync();

        var res = await PostAsync("/api/me/consent", new
        {
            consentAccepted = true,
            consentVersion = "v999-khong-ton-tai",
            signatureDataUrl = SignatureDataUrl
        }, token);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
    }

    /// <summary>Bỏ trống phiên bản thì lấy bản đang hiệu lực, không ghi cứng "v1".</summary>
    [Fact]
    public async Task BoTrongPhienBan_ThiLayBanDangHieuLuc()
    {
        var ct = TestContext.Current.CancellationToken;
        var token = await GetSpeakerTokenAsync();

        var hienHanh = await GetAsync("/api/consent");
        using var doc = JsonDocument.Parse(await hienHanh.Content.ReadAsStringAsync(ct));
        var dangHieuLuc = doc.RootElement.GetProperty("version").GetString();

        var res = await PostAsync("/api/me/consent", new
        {
            consentAccepted = true,
            signatureDataUrl = SignatureDataUrl
        }, token);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var ghiNhan = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        Assert.Equal(dangHieuLuc, ghiNhan.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task KhongPhaiAdmin_ThiKhongPhatHanhDuoc()
    {
        var token = await GetManagerTokenAsync();

        var res = await PostAsync("/api/admin/consent-documents", new
        {
            version = $"v-manager-{Guid.NewGuid():N}",
            title = "Manager cố phát hành",
            body = "Nội dung thử."
        }, token);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    /// <summary>
    /// Phát hành bản mới: bản cũ lui xuống nhưng VẪN đọc lại được — đó là lý do bảng này
    /// tồn tại. Trùng mã thì 409, vì bản đã phát hành có thể đã có người đồng ý.
    ///
    /// <para>
    /// Test này đổi trạng thái DÙNG CHUNG của database test (chỉ một bản hiệu lực mỗi lúc),
    /// nên <c>finally</c> trả lại nguyên trạng. Không trả lại thì mọi test đọc bản đang hiệu
    /// lực sau đó sẽ hỏng, và hỏng theo thứ tự chạy — kiểu lỗi khó tìm nhất.
    /// </para>
    /// </summary>
    [Fact]
    public async Task PhatHanhBanMoi_BanCuLuiXuongNhungVanDocDuoc()
    {
        var ct = TestContext.Current.CancellationToken;
        var admin = await GetAdminTokenAsync();

        var truoc = await GetAsync("/api/consent");
        using var docTruoc = JsonDocument.Parse(await truoc.Content.ReadAsStringAsync(ct));
        var banCu = docTruoc.RootElement.GetProperty("version").GetString()!;

        var maMoi = $"v-test-{Guid.NewGuid():N}"[..20];

        try
        {
            var tao = await PostAsync("/api/admin/consent-documents", new
            {
                version = maMoi,
                title = "Bản thử nghiệm",
                body = "Dòng một.\nDòng hai."
            }, admin);
            Assert.Equal(HttpStatusCode.Created, tao.StatusCode);

            // Bản mới thành bản đang hiệu lực.
            var sau = await GetAsync("/api/consent");
            using var docSau = JsonDocument.Parse(await sau.Content.ReadAsStringAsync(ct));
            Assert.Equal(maMoi, docSau.RootElement.GetProperty("version").GetString());

            // Bản cũ vẫn đọc lại được, và đã hết hiệu lực.
            var cu = await GetAsync($"/api/consent/{banCu}");
            Assert.Equal(HttpStatusCode.OK, cu.StatusCode);
            using var docCu = JsonDocument.Parse(await cu.Content.ReadAsStringAsync(ct));
            Assert.False(docCu.RootElement.GetProperty("isActive").GetBoolean());

            // Trùng mã thì chặn — bản đã phát hành không được ghi đè.
            var trung = await PostAsync("/api/admin/consent-documents", new
            {
                version = maMoi,
                title = "Phát hành lại cùng mã",
                body = "Nội dung khác."
            }, admin);
            Assert.Equal(HttpStatusCode.Conflict, trung.StatusCode);
        }
        finally
        {
            await TraLaiNguyenTrangAsync(banCu, maMoi, ct);
        }
    }

    private async Task TraLaiNguyenTrangAsync(string banCu, string maMoi, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(Fixture.ConnectionString);
        await conn.OpenAsync(ct);

        // Hạ bản thử TRƯỚC rồi mới dựng bản cũ lên: chỉ mục một phần chỉ cho đúng một dòng
        // is_active, làm ngược thứ tự là vỡ ràng buộc giữa chừng.
        await using (var cmd = new NpgsqlCommand(
            "UPDATE consent_document SET is_active = FALSE WHERE version = @v", conn))
        {
            cmd.Parameters.AddWithValue("v", maMoi);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await using (var cmd = new NpgsqlCommand(
            "UPDATE consent_document SET is_active = TRUE WHERE version = @v", conn))
        {
            cmd.Parameters.AddWithValue("v", banCu);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // Xoá được vì chưa ai đồng ý bản thử. Bản có người ký thì khoá ngoại sẽ chặn, đúng ý.
        await using (var cmd = new NpgsqlCommand(
            "DELETE FROM consent_document WHERE version = @v", conn))
        {
            cmd.Parameters.AddWithValue("v", maMoi);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
