using System.Net;
using System.Text;
using System.Text.Json;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Tests.Services;

/// <summary>Đọc phản hồi OpenAI-compatible, chỉ nhận khi LLM không sửa từ và alignment khớp.</summary>
[Trait("Category", "Unit")]
public sealed class LabelingServiceTests
{
    private const string ValidContent =
        """{"cs_tagged":"[vi]Em nên [en]scan [vi]tài liệu này.","alignment":[{"source":"scan","target":"quét","relation":"semantic_equivalent"}]}""";

    [Fact]
    public async Task ScriptPromptExcludesVietnameseNames()
    {
        var handler = new StubHandler(
            () => Ok(ChatResponse("""{"cs_tagged":"[vi]Lan thích [en]music","alignment":[{"source":"music","target":"nhạc"}]}""")),
            () => Ok(ChatResponse("""[{"id":1,"labels":["vi","vi","en"],"alignment":[{"source":"music","target":"nhạc"}]}]""")));
        var result = await CreateService(handler).LabelAsync("Lan thích music", "Lan thích nhạc",
            TestContext.Current.CancellationToken);

        Assert.False(result.HasUncertainLanguage);
        using var body = JsonDocument.Parse(handler.LastBody);
        var prompt = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("Exclude all vi tokens, including names", prompt);
        Assert.DoesNotContain("even if the tokens are labeled vi", prompt);
    }

    [Fact]
    public async Task PhanHoiHopLe_TraVeNhanVaAlignment()
    {
        var service = CreateService(new StubHandler(() => Ok(ChatResponse(ValidContent))));

        var result = await service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu này.", result.CsTagged);
        var word = Assert.Single(result.Alignment);
        Assert.Equal("scan", word.Source);
        Assert.Equal("quét", word.Target);
        Assert.Equal("semantic_equivalent", word.Relation);
    }

    [Theory]
    [InlineData("quét", false)]
    [InlineData("sao chép", true)]
    public async Task SameModelChecksLabelsAndTranslationInASeparateRequest(string translation, bool needsReview)
    {
        var handler = new StubHandler(
            () => Ok(ChatResponse(ValidContent)),
            () => Ok(ChatResponse(JsonSerializer.Serialize(new[] { new
            {
                id = 1, labels = new[] { "vi", "vi", "en", "vi", "vi", "vi" },
                alignment = new[] { new { source = "scan", target = translation } }
            } }))));
        var result = await CreateService(handler).LabelAsync("Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);
        Assert.Equal(needsReview ? 3 : 2, handler.Calls);
        using var body = JsonDocument.Parse(handler.LastBody);
        using var input = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        if (needsReview)
        {
            Assert.True(result.HasUncertainLanguage);
            Assert.Equal("quét", input.RootElement.GetProperty("draft_alignment")[0].GetProperty("target").GetString());
            Assert.Equal("sao chép", input.RootElement.GetProperty("cross_check_alignment")[0].GetProperty("target").GetString());
            return;
        }
        Assert.Equal("en", input.RootElement[0].GetProperty("proposedLabels")[2].GetString());
        Assert.Equal("quét", input.RootElement[0].GetProperty("proposedAlignment")[0].GetProperty("target").GetString());
        Assert.Equal(needsReview, result.HasUncertainLanguage);
    }

    [Fact]
    public async Task RepairsTranslationOnlyAndChecksTheNewAlignment()
    {
        const string check = """[{"id":1,"labels":["vi","vi","en","vi","vi","vi"],"alignment":[{"source":"scan","target":"quét"}]}]""";
        var handler = new StubHandler(
            () => Ok(ChatResponse(ValidContent.Replace("quét", "sao chép"))),
            () => Ok(ChatResponse(check)),
            () => Ok(ChatResponse(ValidContent)),
            () => Ok(ChatResponse(check)));
        var result = await CreateService(handler).LabelAsync("Em nên scan tài liệu này", "Em nên quét tài liệu này",
            TestContext.Current.CancellationToken);
        Assert.Equal(4, handler.Calls);
        Assert.Equal("quét", Assert.Single(result.Alignment).Target);
        Assert.False(result.HasUncertainLanguage);
        using var body = JsonDocument.Parse(handler.LastBody);
        using var batch = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Assert.Equal("quét", batch.RootElement[0].GetProperty("proposedAlignment")[0].GetProperty("target").GetString());
    }

    [Fact]
    public async Task DifferentCheckModelBeatsHigherPrioritySameModelWithAnotherKey()
    {
        var handler = new StubHandler(() => Ok(ChatResponse(ValidContent)),
            () => Ok(ChatResponse("""[{"id":1,"labels":["vi","vi","en","vi","vi","vi"],"alignment":[{"source":"scan","target":"quét"}]}]""")));
        var service = CreateService(handler, crossCheck: new LlmOptions
        {
            Endpoint = "https://check.example/v1", Model = "test-model", ApiKey = "different-key",
            Fallbacks = [new() { Name = "backup", Endpoint = "https://check.example/v1", Model = "other" }]
        });
        var result = await service.LabelAsync("Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);
        Assert.False(result.HasUncertainLanguage);
        Assert.Equal(2, handler.Calls);
        using var body = JsonDocument.Parse(handler.LastBody);
        Assert.Equal("other", body.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task AutoLabel_ExpiredModelBudgetUsesRulesAndFlagsManualReview()
    {
        using var budget = new CancellationTokenSource();
        budget.Cancel();
        var handler = new StubHandler(() => Ok(ChatResponse(ValidContent)));
        var service = CreateService(handler, crossCheck: new LlmOptions
        {
            Endpoint = "https://llm.test/v1",
            Model = "cross-check-model"
        });

        var result = await service.AutoLabelAsync(
            "Em nên scan tài liệu này.", "Em nên tài liệu này.",
            TestContext.Current.CancellationToken, modelBudget: budget.Token);

        Assert.Contains("[en]scan", result.CsTagged);
        Assert.True(result.HasUncertainLanguage);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Loi5xx_ThuLaiMotLan()
    {
        var handler = new StubHandler(
            () => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            () => Ok(ChatResponse(ValidContent)));
        var service = CreateService(handler);

        var result = await service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu này.", result.CsTagged);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task Loi4xx_KhongThuLai()
    {
        var handler = new StubHandler(
            () => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var service = CreateService(handler);

        var ex = await Assert.ThrowsAsync<UnprocessableException>(() => service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken));

        Assert.Equal("llm_failed", ex.Code);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task NoiDungKhongPhaiJson_ThiBaoLoiParse()
    {
        var service = CreateService(new StubHandler(() => Ok(ChatResponse("không phải json"))));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(() => service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken));

        Assert.Equal("llm_parse_error", ex.Code);
    }

    [Fact]
    public async Task LlmSuaTuNgu_ThiBaoLoiParse()
    {
        const string rewritten =
            """{"cs_tagged":"[vi]Em nên [en]scan [vi]tài liệu kia.","alignment":[{"source":"scan","target":"quét","relation":"semantic_equivalent"}]}""";

        var service = CreateService(new StubHandler(() => Ok(ChatResponse(rewritten))));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(() => service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken));

        Assert.Equal("llm_parse_error", ex.Code);
        Assert.Contains("sửa từ ngữ", ex.Message);
    }

    [Fact]
    public async Task ThieuCauHinh_ThiBaoLoiNotConfigured()
    {
        var handler = new StubHandler(() => Ok(ChatResponse(ValidContent)));
        var service = CreateService(handler, new LlmOptions());

        var ex = await Assert.ThrowsAsync<UnprocessableException>(() => service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken));

        Assert.Equal("llm_not_configured", ex.Code);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task AutoLabel_KhongCauHinh_DungLuat()
    {
        var handler = new StubHandler(() => Ok(ChatResponse(ValidContent)));
        var service = CreateService(handler, new LlmOptions());

        var result = await service.AutoLabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu này", result.CsTagged);
        var word = Assert.Single(result.Alignment);
        Assert.Equal("scan", word.Source);
        Assert.Equal("quét", word.Target);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("vi", false)]
    [InlineData("en", true)]
    public async Task AutoLabel_CrossChecksLearnedWordRole(string checkedRole, bool needsReview)
    {
        var handler = new StubHandler(
            () => Ok(ChatResponse($$"""[{"id":1,"labels":["vi","vi","{{checkedRole}}","vi"]}]""")),
            () => Ok(ChatResponse("""
                {"cs_tagged":"[vi]Mình cần [en]ship [vi]hàng","alignment":[{"source":"ship","target":"giao"}]}
                """)));
        var service = CreateService(handler, crossCheck: new LlmOptions
        {
            Endpoint = "https://cross.example/v1", Model = "cross"
        });
        IReadOnlyDictionary<string, LearnedWordRole> learnedWords =
            new Dictionary<string, LearnedWordRole>(StringComparer.OrdinalIgnoreCase)
            {
                ["ship"] = LearnedWordRole.Vietnamese
            };

        var result = await service.AutoLabelAsync(
            "Mình cần ship hàng.", "Mình cần ship hàng.",
            TestContext.Current.CancellationToken, learnedWords);

        Assert.Equal(needsReview ? "[vi]Mình cần [en]ship [vi]hàng" : "[vi]Mình cần ship hàng", result.CsTagged);
        Assert.Equal(needsReview, result.HasUncertainLanguage);
        Assert.Equal(needsReview, result.SemanticWarning is not null);
        Assert.Equal(needsReview ? 3 : 1, handler.Calls);
        using var request = JsonDocument.Parse(handler.LastBody);
        if (needsReview)
        {
            using var payload = JsonDocument.Parse(request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            Assert.Equal("en", payload.RootElement[0].GetProperty("proposedLabels")[2].GetString());
            Assert.Equal("giao", payload.RootElement[0].GetProperty("proposedAlignment")[0].GetProperty("target").GetString());
        }
        else Assert.Equal("cross", request.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task AutoLabel_CoCauHinh_LuatDu_KhongGoiLlm()
    {
        var handler = new StubHandler(() => Ok(ChatResponse(ValidContent)));
        var service = CreateService(handler);

        var result = await service.AutoLabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu này", result.CsTagged);
        Assert.Equal("quét", Assert.Single(result.Alignment).Target);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task AutoLabel_TuVietKhongDauGiongTiengAnh_GoiLlmSauKhiChayLuat()
    {
        const string content =
            """{"cs_tagged":"[vi]Em ban cần [en]update.","alignment":[{"source":"update","target":"cập nhật","relation":"semantic_equivalent"}]}""";
        var handler = new StubHandler(() => Ok(ChatResponse(content)));
        var service = CreateService(handler);

        var result = await service.AutoLabelAsync(
            "Em ban cần update.", "Em đang cần cập nhật.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em ban cần [en]update", result.CsTagged);
        Assert.Equal(2, handler.Calls);
        Assert.True(result.HasUncertainLanguage);
    }

    [Fact]
    public async Task AutoLabel_CoCauHinh_LuatThieuNghia_GoiLlm()
    {
        const string content =
            """{"cs_tagged":"[vi]Em ăn cơm rồi [en]code.","alignment":[{"source":"code","target":"lập trình","relation":"semantic_equivalent"}]}""";
        var handler = new StubHandler(() => Ok(ChatResponse(content)));
        var service = CreateService(handler);

        var result = await service.AutoLabelAsync(
            "Em ăn cơm rồi code.", "Em ăn cơm rồi.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em ăn cơm rồi [en]code", result.CsTagged);
        Assert.Equal("lập trình", Assert.Single(result.Alignment).Target);
        Assert.Equal(2, handler.Calls);
        Assert.True(result.HasUncertainLanguage);
    }

    [Fact]
    public async Task AutoLabel_CoCauHinh_LuatBaoLechNghia_GoiLlm()
    {
        const string content =
            """{"cs_tagged":"[vi]Em nên [en]scan [vi]hồ sơ này.","alignment":[{"source":"scan","target":"quét","relation":"semantic_equivalent"}]}""";
        var handler = new StubHandler(() => Ok(ChatResponse(content)));
        var service = CreateService(handler);

        var result = await service.AutoLabelAsync(
            "Em nên scan hồ sơ này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em nên [en]scan [vi]hồ sơ này", result.CsTagged);
        Assert.Equal(2, handler.Calls);
        Assert.True(result.HasUncertainLanguage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoLabel_LlmTraSaiDinhDang_GiuKetQuaLuat(bool emptyChoices)
    {
        var handler = new StubHandler(() => Ok(emptyChoices ? """{"choices":[]}""" : ChatResponse("không phải json")));
        var service = CreateService(handler);

        var result = await service.AutoLabelAsync(
            "Em ăn cơm rồi code.", "Em ăn cơm rồi.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em ăn cơm rồi [en]code", result.CsTagged);
        var word = Assert.Single(result.Alignment);
        Assert.Equal("code", word.Source);
        Assert.Equal(string.Empty, word.Target);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task AutoLabel_CrossChecksCanonicalSpansAndFlagsDisagreement()
    {
        var handler = new StubHandler(
            () => Ok(ChatResponse("""
                {"cs_tagged":"[vi]Em cần [en]scan [en]file","alignment":[{"source":"scan","target":"quét"},{"source":"file","target":"tệp"}]}
                """)),
            () => Ok(ChatResponse("""[{"id":1,"labels":["vi","vi","vi","en"]}]""")),
            () => Ok(ChatResponse("""{"cs_tagged":"[vi]changed"}""")));
        var service = CreateService(handler, crossCheck: new LlmOptions
        {
            Endpoint = "https://cross.example/v1", Model = "cross"
        });

        var result = await service.AutoLabelAsync("Em cần, scan file!", "Em cần quét.",
            TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Em cần [en]scan file", result.CsTagged);
        Assert.Equal(2, result.Alignment.Count);
        Assert.Equal(3, handler.Calls);
        Assert.True(result.HasUncertainLanguage);
        Assert.Contains("Cần kiểm tra lại nhãn", result.SemanticWarning);
        using var request = JsonDocument.Parse(handler.LastBody);
        using var payload = JsonDocument.Parse(request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Assert.Equal("Em cần quét", payload.RootElement.GetProperty("vi_raw").GetString());
        Assert.Equal("[vi]Em cần [en]scan file", payload.RootElement.GetProperty("draft").GetString());
    }

    [Fact]
    public async Task GoiLlm_CoGioiHanMaxTokens()
    {
        var handler = new StubHandler(() => Ok(ChatResponse(ValidContent)));
        var service = CreateService(handler);

        await service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        using var body = JsonDocument.Parse(handler.LastBody);
        Assert.InRange(body.RootElement.GetProperty("max_tokens").GetInt32(), 256, 8192);
    }

    [Fact]
    public async Task LlmBaoLechNghia_TraVeCanhBao()
    {
        const string mismatch =
            """{"cs_tagged":"[vi]Em nên [en]scan [vi]tài liệu này.","alignment":[{"source":"scan","target":"quét","relation":"semantic_equivalent"}],"semantic_warning":"Câu tiếng Việt nói về quét tài liệu, câu trộn lại nói về nộp hồ sơ."}""";
        var service = CreateService(new StubHandler(() => Ok(ChatResponse(mismatch))));

        var result = await service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        Assert.Equal(
            "Câu tiếng Việt nói về quét tài liệu, câu trộn lại nói về nộp hồ sơ.",
            result.SemanticWarning);
    }

    [Fact]
    public async Task LlmKhongBaoLechNghia_CanhBaoNull()
    {
        var service = CreateService(new StubHandler(() => Ok(ChatResponse(ValidContent))));

        var result = await service.LabelAsync(
            "Em nên scan tài liệu này.", "Em nên quét tài liệu này.",
            TestContext.Current.CancellationToken);

        Assert.Null(result.SemanticWarning);
    }

    [Fact]
    public async Task TagVideoSegments_PreservesWordsAndAddsInlineLanguageTags()
    {
        const string sentence = "Hãy record lại cho tôi bài thuyết trình này.";
        var handler = new StubHandler(
            () => Ok(ChatResponse("""{"tagged_segments":[{"tagged":"[vi]Hãy [en]record [vi]lại cho tôi bài thuyết trình này.","alignment":[{"source":"record","target":"ghi lại","relation":"semantic_equivalent"}]}]}""")));
        var service = CreateService(handler);

        var result = await service.TagVideoSegmentsAsync(
            [sentence], TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.Calls);
        var segment = Assert.Single(result);
        Assert.Equal("[vi]Hãy [en]record [vi]lại cho tôi bài thuyết trình này.", segment.Tagged);
        Assert.Equal("record", Assert.Single(segment.Alignment).Source);
    }

    [Fact]
    public async Task TagVideoSegments_RepairsOnlyMissingEnglishWithoutChangingValidRows()
    {
        var handler = new StubHandler(
            () => Ok(ChatResponse("""{"tagged_segments":[{"tagged":"[vi]Xin chào"}]}""")),
            () => Ok(ChatResponse("""{"tagged_segments":[{"tagged":"[en]Please check your email"}]}""")));
        var result = await CreateService(handler).TagVideoSegmentsAsync(
            ["Xin chào", "Please check your email"], TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Calls);
        Assert.Equal("[vi]Xin chào", result[0].Tagged);
        Assert.Equal("[en]Please check your email", result[1].Tagged);
        using var payload = JsonDocument.Parse(handler.LastBody);
        using var input = JsonDocument.Parse(payload.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Assert.Equal(1, input.RootElement.GetProperty("segments").GetArrayLength());
    }

    [Fact]
    public async Task TagVideoSegments_MalformedEnvelopeDoesNotBlockNextRequest()
    {
        var handler = new StubHandler(() => Ok("{}"), () => Ok(ChatResponse("broken")),
            () => Ok(ChatResponse("""{"tagged_segments":[{"tagged":"[en]Hello everyone"}]}""")));
        var service = CreateService(handler);
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<UnprocessableException>(() => service.TagVideoSegmentsAsync(["Hello everyone"], ct));
        Assert.Equal("[en]Hello everyone", Assert.Single(await service.TagVideoSegmentsAsync(["Hello everyone"], ct)).Tagged);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task TagVideoSegments_RejectsChangedWords()
    {
        var service = CreateService(new StubHandler(
            () => Ok(ChatResponse("""{"tagged_segments":[{"tagged":"[vi]Hãy [en]record [vi]lại cho bạn","alignment":[]}]}"""))));

        var ex = await Assert.ThrowsAsync<UnprocessableException>(() => service.TagVideoSegmentsAsync(
            ["Hãy record lại cho tôi bài thuyết trình này."], TestContext.Current.CancellationToken));

        Assert.Equal("llm_parse_error", ex.Code);
    }

    private static LabelingService CreateService(
        StubHandler handler, LlmOptions? options = null, LlmOptions? crossCheck = null)
    {
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var llm = options ?? new LlmOptions
        {
            Endpoint = "https://llm.test/v1",
            Model = "test-model",
            ApiKey = "test-key",
            TimeoutSeconds = 5
        };

        var primary = Options.Create(llm);
        var monitor = new Mock<IOptionsMonitor<LlmOptions>>();
        monitor.Setup(value => value.Get(LlmOptions.CrossCheckSectionName)).Returns(crossCheck ?? new LlmOptions());
        var transport = new LlmTransport(http, TimeProvider.System, Mock.Of<ILogger<LlmTransport>>());
        var pipeline = new LabelingPipeline(transport, new LlmConfigStore(primary, monitor.Object),
            Mock.Of<ILogger<LabelingPipeline>>());
        return new LabelingService(transport, Mock.Of<ILogger<LabelingService>>(), pipeline);
    }

    private static string ChatResponse(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });

    private static HttpResponseMessage Ok(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(params Func<HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;
        public string LastBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            var index = Math.Min(_calls++, responses.Length - 1);
            return responses[index]();
        }
    }
}
