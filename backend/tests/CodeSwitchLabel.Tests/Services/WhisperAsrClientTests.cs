using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Tests.Services;

/// <summary>
/// Client gọi endpoint OpenAI-compatible /audio/transcriptions. Đây là chỗ DUY NHẤT của
/// tính năng máy duyệt chạm ra ngoài mạng, nên nó phải hỏng một cách đoán trước được:
/// báo mã lỗi rõ ràng thay vì ném 500, và không thử lại những lỗi không đáng thử lại.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WhisperAsrClientTests
{
    private static readonly byte[] Audio = Encoding.UTF8.GetBytes("RIFF....WAVEfmt ");

    [Fact]
    public async Task ChuaCauHinh_ThiBaoRoVaKhongGoiMang()
    {
        var handler = new StubHandler(() => Ok("""{"text":"gì đó"}"""));
        var client = Create(handler, endpoint: "", model: "");

        Assert.False(client.IsConfigured);

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => client.TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_not_configured", ex.Code);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task FileRong_ThiChanTruocKhiGoiMang()
    {
        var handler = new StubHandler(() => Ok("""{"text":"gì đó"}"""));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => Create(handler).TranscribeAsync([], "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_empty_audio", ex.Code);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task PhanHoiHopLe_TraVeTranscriptVaTenMoHinh()
    {
        var handler = new StubHandler(() => Ok("""{"text":"Mai deploy bản mới nhé."}"""));

        var result = await Create(handler).TranscribeAsync(
            Audio, "r_cs_1.wav", TestContext.Current.CancellationToken);

        Assert.Equal("Mai deploy bản mới nhé.", result.Text);
        Assert.Equal("whisper-1", result.Model);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task GuiDungDang_Multipart_KemModelVaTenFile()
    {
        var handler = new StubHandler(() => Ok("""{"text":"x"}"""));

        await Create(handler).TranscribeAsync(Audio, "r_cs_9.wav", TestContext.Current.CancellationToken);

        Assert.Contains("whisper-1", handler.LastBody);
        Assert.Contains("r_cs_9.wav", handler.LastBody);
        Assert.Contains("response_format", handler.LastBody);

        // Bản ghi chỉ cần text, không cần mốc từng từ.
        Assert.DoesNotContain("timestamp_granularities", handler.LastBody);
    }

    [Fact]
    public async Task DeTrongLanguage_ThiKhongGuiTruongDo()
    {
        // Khai "vi" sẽ ép mô hình nghe mọi thứ thành tiếng Việt và phiên âm từ tiếng Anh
        // thành chữ Việt gần âm, làm WER vọt lên oan cho người đọc.
        var handler = new StubHandler(() => Ok("""{"text":"x"}"""));

        await Create(handler).TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken);

        Assert.DoesNotContain("name=language", handler.LastBody.Replace("\"", string.Empty));
    }

    [Fact]
    public async Task Loi5xx_ThuLaiDungMotLan()
    {
        var handler = new StubHandler(
            () => new HttpResponseMessage(HttpStatusCode.BadGateway),
            () => Ok("""{"text":"lần hai thì được"}"""));

        var result = await Create(handler).TranscribeAsync(
            Audio, "a.wav", TestContext.Current.CancellationToken);

        Assert.Equal("lần hai thì được", result.Text);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Loi4xx_KhongThuLai_ViDoLaLoiCauHinhHoacDuLieu()
    {
        var handler = new StubHandler(
            () => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("""{"error":"sai khoá"}""")
            });

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => Create(handler).TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_failed", ex.Code);
        Assert.Contains("401", ex.Message);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Loi5xx_ThuLaiVanHong_ThiBaoAsrFailed()
    {
        var handler = new StubHandler(() => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => Create(handler).TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_failed", ex.Code);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ThanKhongPhaiJson_ThiBaoParseErrorChuKhongNem500()
    {
        var handler = new StubHandler(() => Ok("<html>502 Bad Gateway</html>"));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => Create(handler).TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_parse_error", ex.Code);
    }

    [Fact]
    public async Task ThieuTruongText_ThiBaoParseError()
    {
        var handler = new StubHandler(() => Ok("""{"ket_qua":"nhầm khoá"}"""));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => Create(handler).TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_parse_error", ex.Code);
    }

    [Fact]
    public async Task TranscriptRong_KhongPhaiLoi_VanTraVeChuoiRong()
    {
        // Bản ghi chỉ có tiếng ồn hoặc im lặng rơi vào đây. Tầng trên sẽ so chuỗi rỗng với
        // văn bản gốc, ra WER = 1 và từ chối — đúng bản chất, không phải lỗi máy chủ.
        var handler = new StubHandler(() => Ok("""{"text":""}"""));

        var result = await Create(handler).TranscribeAsync(
            Audio, "a.wav", TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, result.Text);
    }

    [Fact]
    public async Task VerboseJson_DocDuocMocThoiGianVaLocDoanHong()
    {
        // Corpus hội thoại cần mốc thời gian để cắt clip. Đoạn thiếu mốc hoặc end <= start
        // bị bỏ, không làm hỏng cả transcript.
        var handler = new StubHandler(() => Ok("""
            {"text":"Xin chào hello","segments":[
              {"start":0.0,"end":1.25,"text":" Xin chào "},
              {"start":1.25,"end":2.5,"text":"hello"},
              {"start":3.0,"end":2.0,"text":"đoạn hỏng"}
            ],"words":[
              {"start":0.0,"end":0.5,"word":" Xin"},
              {"start":0.5,"end":1.25,"word":" chào"},
              {"start":1.25,"end":2.5,"word":"hello"},
              {"start":3.0,"end":2.0,"word":"hỏng"},
              {"start":2.5,"end":2.5,"word":"rỗng"}
            ]}
            """));

        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".wav");
        await File.WriteAllBytesAsync(path, Audio, TestContext.Current.CancellationToken);

        try
        {
            var result = await Create(handler).TranscribeFileAsync(
                path, TestContext.Current.CancellationToken);

            Assert.Equal("Xin chào hello", result.Text);
            Assert.Equal(2, result.Segments.Count);
            Assert.Equal("Xin chào", result.Segments[0].Text);
            Assert.Equal(0.0m, result.Segments[0].StartSec);
            Assert.Equal(2.5m, result.Segments[1].EndSec);

            Assert.NotNull(result.Words);
            Assert.Equal(3, result.Words!.Count);
            Assert.Equal("Xin", result.Words[0].Text);
            Assert.Equal(2.5m, result.Words[2].EndSec);

            Assert.Contains("name=\"response_format\"", handler.LastBody);
            Assert.Contains("verbose_json", handler.LastBody);
            Assert.Contains("name=\"timestamp_granularities[]\"", handler.LastBody);
            Assert.Contains("word", handler.LastBody);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Loi429_ChoTheoRetryAfter_RoiThuLaiMotLan()
    {
        // Gói miễn phí của nhà cung cấp chặn ở vài chục request mỗi phút, mà lượt chạy lô
        // gọi liên tiếp không nghỉ. 429 là 4xx nhưng đáng thử lại, khác mọi 4xx còn lại.
        var handler = new StubHandler(
            () => TooMany(TimeSpan.FromSeconds(1)),
            () => Ok("""{"text":"sau khi cho thi duoc"}"""));

        var result = await Create(handler).TranscribeAsync(
            Audio, "a.wav", TestContext.Current.CancellationToken);

        Assert.Equal("sau khi cho thi duoc", result.Text);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Loi429_ChoRoiVanBiChan_ThiBaoRateLimited()
    {
        var handler = new StubHandler(() => TooMany(TimeSpan.FromSeconds(1)));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => Create(handler).TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_rate_limited", ex.Code);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Loi429_BatChoQuaLau_ThiBaoNgayChuKhongTreoRequest()
    {
        // Giữ một request HTTP treo hàng phút là cách chắc chắn để nghẽn cả lượt chạy lô.
        var handler = new StubHandler(() => TooMany(TimeSpan.FromSeconds(300)));
        var client = Create(handler);

        var ex = await Assert.ThrowsAsync<UnprocessableException>(
            () => client.TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));

        Assert.Equal("asr_rate_limited", ex.Code);
        Assert.Contains("300", ex.Message);
        await Assert.ThrowsAsync<UnprocessableException>(() =>
            client.TranscribeAsync(Audio, "b.wav", TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(1, handler.Calls);
    }

    private static HttpResponseMessage TooMany(TimeSpan retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
        return response;
    }

    /// <summary>
    /// RFC 7578 §4.2 đòi tên trường phải bọc ngoặc kép. MultipartFormDataContent của .NET
    /// sinh ra <c>name=file</c> trần; OpenAI và Groq bỏ qua, nhưng OpenRouter trả 400
    /// "Invalid multipart/form-data body" và bỏ luôn bản ghi. Đo được bằng thực nghiệm:
    /// hai thân giống hệt, chỉ khác mấy dấu ngoặc kép, một bên 400 một bên qua.
    /// </summary>
    [Fact]
    public async Task ThanRequest_BocNgoacKepQuanhTenTruong()
    {
        var handler = new StubHandler(() => Ok("""{"text":"xong"}"""));

        await Create(handler).TranscribeAsync(
            Audio, "r_cs_1.wav", TestContext.Current.CancellationToken);

        Assert.Contains("name=\"file\"; filename=\"r_cs_1.wav\"", handler.LastBody);
        Assert.Contains("name=\"model\"", handler.LastBody);
        Assert.Contains("name=\"response_format\"", handler.LastBody);

        // Dạng trần là đúng thứ làm hỏng; không được phép quay lại.
        Assert.DoesNotContain("name=file", handler.LastBody);
        Assert.DoesNotContain("name=model", handler.LastBody);
        Assert.DoesNotContain("name=response_format", handler.LastBody);
    }

    [Fact]
    public async Task KhaiNgonNgu_ThiTruongLanguageCungBocNgoacKep()
    {
        var handler = new StubHandler(() => Ok("""{"text":"xong"}"""));

        await Create(handler, language: "vi").TranscribeAsync(
            Audio, "r_cs_1.wav", TestContext.Current.CancellationToken);

        Assert.Contains("name=\"language\"", handler.LastBody);
        Assert.DoesNotContain("name=language", handler.LastBody);
    }

    [Fact]
    public async Task OpenRouterWithoutKeyFailsBeforeSendingAudio()
    {
        var handler = new StubHandler();
        var client = Create(handler, endpoint: "https://openrouter.ai/api/v1", apiKey: "");
        var error = await Assert.ThrowsAsync<UnprocessableException>(
            () => client.TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken));
        Assert.Equal("asr_not_configured", error.Code);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task FullEndpointIsUsedOnce()
    {
        var handler = new StubHandler(() => Ok("""{"text":"ok"}"""));
        const string url = "https://openrouter.ai/api/v1/audio/transcriptions";
        await Create(handler, endpoint: url + "/").TranscribeAsync(Audio, "a.wav", TestContext.Current.CancellationToken);
        Assert.Equal(url, handler.LastUrl);
    }

    private static WhisperAsrClient Create(
        StubHandler handler, string endpoint = "https://api.test/v1",
        string model = "whisper-1", string language = "", string apiKey = "sk-test") =>
        new(new HttpClient(handler),
            Options.Create(new AsrOptions
            {
                Endpoint = endpoint,
                Model = model,
                ApiKey = apiKey,
                Language = language,
                TimeoutSeconds = 5
            }),
            NullLogger<WhisperAsrClient>.Instance);

    private static HttpResponseMessage Ok(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(params Func<HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        private int _calls;

        public string? LastUrl { get; private set; }
        public int Calls => _calls;
        public string LastBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUrl = request.RequestUri?.AbsoluteUri;
            LastBody = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            var index = Math.Min(_calls++, responses.Length - 1);
            return responses[index]();
        }
    }
}
