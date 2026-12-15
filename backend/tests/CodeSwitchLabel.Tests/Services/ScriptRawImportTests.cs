using System.Text;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.WorkTasks;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Tests.Services;

/// <summary>Import .txt: LLM gán nhãn từng cặp, cặp hỏng bị bỏ qua, phần còn lại vào đúng luồng import.</summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class ScriptRawImportTests : IntegrationTestBase
{
    public ScriptRawImportTests(DatabaseFixture fixture) : base(fixture) { }

    [Fact]
    public async Task Import_RejectsBothFormatsOverThePairLimitBeforeLabeling()
    {
        var ct = TestContext.Current.CancellationToken;
        var (service, _, labeling) = CreateService(Db, cap: 1);
        using var text = Of("Câu một.\nBản dịch một.\nCâu hai.\nBản dịch hai.");
        using var json = Of("[{\"id\":\"1\"},{\"id\":\"2\"}]");

        var textError = await Assert.ThrowsAsync<UnprocessableException>(() =>
            service.ImportRawAsync(text, "raw.txt", AdminUserId, "IT/Technology", ct));
        var jsonError = await Assert.ThrowsAsync<UnprocessableException>(() =>
            service.ImportAsync(json, "raw.json", AdminUserId, ct: ct));

        Assert.Equal("import_too_large", textError.Code);
        Assert.Equal(textError.Code, jsonError.Code);
        labeling.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ImportRaw_HaiCapHopLe_NhapCaHai()
    {
        var (service, repo, labeling) = CreateService(Db);
        var added = CaptureAdded(repo);

        labeling.Setup(l => l.AutoLabelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string cs, string vi, CancellationToken _, IReadOnlyDictionary<string, LearnedWordRole>? _, CancellationToken _) => new LabeledPair(
                "[vi]" + cs.Replace("scan ", "[en]scan [vi]"),
                [new AlignmentItem { Source = "scan", Target = "quét" }]));

        using var stream = Of("""
            Em nên scan tài liệu này.
            Em nên quét tài liệu này.
            Em nên scan hợp đồng.
            Em nên quét hợp đồng.
            """);

        var result = await service.ImportRawAsync(
            stream, "raw.txt", importedById: AdminUserId, domain: "IT/Technology",
            TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Imported);
        Assert.Empty(result.Skipped);
        Assert.All(added, script => Assert.Equal(ScriptStatus.Validated, script.Status));
        repo.Verify(r => r.AddReview(It.Is<ScriptReview>(review =>
            review.UserId == AdminUserId && review.Action == ScriptReviewAction.Accepted)), Times.Exactly(2));
        Assert.Equal(2, added.Count);
        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu này.", added[0].CsContent);
        Assert.Equal("[vi]Em nên quét tài liệu này.", added[0].ViContent);
    }

    [Fact]
    public async Task ImportRaw_BaoTienDoTrongLucGanNhan()
    {
        var (service, _, labeling) = CreateService(Db);
        labeling.Setup(l => l.AutoLabelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LabeledPair(
                "[vi]Em nên [en]scan [vi]tài liệu này.",
                [new AlignmentItem { Source = "scan", Target = "quét" }]));

        using var stream = Of("Em nên scan tài liệu này.\nEm nên quét tài liệu này.\nEm nên scan hợp đồng.\nEm nên quét hợp đồng.");
        var progress = new List<(int Processed, int Total)>();

        await service.ImportRawAsync(stream, "raw.txt", 1, "IT/Technology", ct: TestContext.Current.CancellationToken,
            progress: (processed, total, _) =>
            {
                progress.Add((processed, total));
                return Task.CompletedTask;
            });

        Assert.Equal([(0, 2), (1, 2), (2, 2)], progress);
    }

    [Fact]
    public async Task ImportJson_BaoTienDoTheoTungMuc()
    {
        var (service, _, _) = CreateService(Db);
        using var stream = Of("""
            [
              {"id":"1","domain":"IT/Technology","cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu này.","vi_equivalent":"[vi]Em nên quét tài liệu này.","alignment":[{"source":"scan","target":"quét"}]},
              {"id":"2","domain":"IT/Technology","cs_transcript":"[vi]Em nên [en]scan [vi]hợp đồng.","vi_equivalent":"[vi]Em nên quét hợp đồng.","alignment":[{"source":"scan","target":"quét"}]}
            ]
            """);
        var progress = new List<(int Processed, int Total)>();

        var result = await service.ImportAsync(stream, "input.json", 1,
            ct: TestContext.Current.CancellationToken,
            progress: (processed, total, _) =>
            {
                progress.Add((processed, total));
                return Task.CompletedTask;
            });

        Assert.Equal(2, result.Imported);
        Assert.Equal([(0, 2), (1, 2), (2, 2)], progress);
    }

    [Fact]
    public async Task ImportRaw_MotCapLoiLlm_VanNhapCapConLai()
    {
        var (service, repo, labeling) = CreateService(Db);
        var added = CaptureAdded(repo);

        labeling.SetupSequence(l => l.AutoLabelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnprocessableException("llm_parse_error", "LLM trả về sai."))
            .ReturnsAsync(new LabeledPair(
                "[vi]Em nên [en]scan [vi]hợp đồng.",
                [new AlignmentItem { Source = "scan", Target = "quét" }]));

        using var stream = Of("""
            Em nên scan tài liệu này.
            Em nên quét tài liệu này.
            Em nên scan hợp đồng.
            Em nên quét hợp đồng.
            """);

        var result = await service.ImportRawAsync(
            stream, "raw.txt", importedById: 1, domain: "IT/Technology",
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal("pair-1", skipped.Id);
        Assert.Equal("llm_parse_error", skipped.Code);
        var only = Assert.Single(added);
        Assert.Equal("[vi]Em nên [en]scan [vi]hợp đồng.", only.CsContent);
    }

    [Fact]
    public async Task ImportRaw_KhongCoLlm_TuGanNhanVaLayNghiaTheoViTri()
    {
        var (service, repo, labeling) = CreateService(Db, configured: false);
        var added = CaptureAdded(repo);
        var words = CaptureAddedWords(repo);

        labeling.Setup(l => l.AutoLabelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string cs, string vi, CancellationToken _, IReadOnlyDictionary<string, LearnedWordRole>? learnedWords, CancellationToken _) =>
                RuleBasedLabeler.Label(cs, vi, learnedWords));

        using var stream = Of("""
            Em nên scan tài liệu này.
            Em nên quét tài liệu này.
            """);

        var result = await service.ImportRawAsync(
            stream, "raw.txt", importedById: 1, domain: "IT/Technology",
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
        Assert.Empty(result.Skipped);

        var script = Assert.Single(added);
        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu này.", script.CsContent);

        var word = Assert.Single(words);
        Assert.Equal("scan", word.EnWord);
        Assert.Equal("quét", word.ViWord);

        labeling.Verify(l => l.AutoLabelAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
            It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ImportRaw_AppliesLearnedWordRoles()
    {
        var ct = TestContext.Current.CancellationToken;
        Db.LearnedWords.Add(new LearnedWord
        {
            Word = "ship",
            ViVotes = 2,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);

        var (service, repo, labeling) = CreateService(Db, configured: false);
        var added = CaptureAdded(repo);
        labeling.Setup(l => l.AutoLabelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string cs, string vi, CancellationToken _, IReadOnlyDictionary<string, LearnedWordRole>? learnedWords, CancellationToken _) =>
                RuleBasedLabeler.Label(cs, vi, learnedWords));

        using var stream = Of("Mình cần ship package.\nMình cần ship package.");
        var result = await service.ImportRawAsync(
            stream, "learned.txt", importedById: 1, domain: "IT/Technology", ct);

        Assert.Equal(1, result.Imported);
        Assert.Equal("[vi]Mình cần ship [en]package.", Assert.Single(added).CsContent);
        labeling.Verify(l => l.AutoLabelAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
            It.Is<IReadOnlyDictionary<string, LearnedWordRole>?>(words =>
                words != null && words.ContainsKey("ship") &&
                words["ship"] == LearnedWordRole.Vietnamese), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ImportRaw_LlmDaCauHinhNhungTraNghiaRong_VanNhap()
    {
        // LLM lỗi thì AutoLabelAsync rơi về luật; luật có thể để trống nghĩa tiếng Việt.
        // Trước đây IsConfigured vẫn true nên cặp này bị bỏ, dù đường luật vẫn cho qua.
        var (service, repo, labeling) = CreateService(Db, configured: true);
        var added = CaptureAdded(repo);
        var words = CaptureAddedWords(repo);

        labeling.Setup(l => l.AutoLabelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LabeledPair(
                "[vi]Em nên [en]scan [vi]tài liệu này.",
                [new AlignmentItem { Source = "scan", Target = "" }]));

        using var stream = Of("""
            Em nên scan tài liệu này.
            Em nên quét tài liệu này.
            """);

        var result = await service.ImportRawAsync(
            stream, "raw.txt", importedById: ManagerUserId, domain: "IT/Technology",
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
        Assert.Empty(result.Skipped);
        Assert.Equal(ScriptStatus.PendingValidation, Assert.Single(added).Status);

        var word = Assert.Single(words);
        Assert.Equal("scan", word.EnWord);
        Assert.Equal("", word.ViWord);
    }

    [Fact]
    public async Task ImportRaw_BulkSaveLoi_FallbackVanLuuScriptCount()
    {
        var (service, repo, labeling) = CreateService(Db);
        CaptureAdded(repo);

        var updated = new List<ImportBatch>();
        repo.Setup(r => r.UpdateBatch(It.IsAny<ImportBatch>()))
            .Callback<ImportBatch>(updated.Add);

        // Lần 1 là tạo batch, lần 2 là bulk insert (cố ý lỗi), lần 3 là retry từng câu,
        // lần 4 là lưu ScriptCount. Lỗi lần 2 buộc code đi qua ClearTracked().
        var saves = 0;
        repo.Setup(r => r.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                if (++saves == 2) throw new DbUpdateException("bulk insert lỗi");
                return 1;
            });

        labeling.Setup(l => l.AutoLabelAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LabeledPair(
                "[vi]Em nên [en]scan [vi]tài liệu này.",
                [new AlignmentItem { Source = "scan", Target = "quét" }]));

        using var stream = Of("""
            Em nên scan tài liệu này.
            Em nên quét tài liệu này.
            """);

        var result = await service.ImportRawAsync(
            stream, "raw.txt", importedById: 1, domain: "IT/Technology",
            TestContext.Current.CancellationToken);

        Assert.Equal(1, result.Imported);
        var batch = Assert.Single(updated);
        Assert.Equal(1, batch.ScriptCount);
    }

    [Fact]
    public async Task ImportRaw_ThieuChuDe_ThiBaoLoiTruocKhiGoiLlm()
    {
        var (service, _, labeling) = CreateService(Db);

        using var stream = Of("Em nên scan tài liệu này.\nEm nên quét tài liệu này.");

        var ex = await Assert.ThrowsAsync<UnprocessableException>(() => service.ImportRawAsync(
            stream, "raw.txt", importedById: 1, domain: " ",
            TestContext.Current.CancellationToken));

        Assert.Equal("domain_required", ex.Code);
        labeling.Verify(l => l.AutoLabelAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(),
            It.IsAny<IReadOnlyDictionary<string, LearnedWordRole>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static (
        ScriptService Service,
        Mock<IScriptRepository> Repository,
        Mock<ILabelingService> Labeling) CreateService(
        CodeSwitchLabelDbContext db, bool configured = true, int cap = 100_000)
    {
        var repo = new Mock<IScriptRepository>();
        var databaseRepository = new ScriptRepository(db);
        repo.Setup(r => r.IsAdminImporterAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns((long userId, CancellationToken ct) => databaseRepository.IsAdminImporterAsync(userId, ct));

        var transaction = new Mock<IDbContextTransaction>();
        transaction.Setup(t => t.CommitAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        transaction.Setup(t => t.DisposeAsync()).Returns(ValueTask.CompletedTask);

        repo.Setup(r => r.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(transaction.Object);
        repo.Setup(r => r.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        repo.Setup(r => r.FindExistingContentsAsync(
                It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>(StringComparer.Ordinal));

        var nextId = 1;
        repo.Setup(r => r.GenerateIdAsync(
                It.IsAny<int>(), It.IsAny<string>(), It.IsAny<ScriptRelation>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => $"s_11100000{nextId++}");

        var labeling = new Mock<ILabelingService>();
        labeling.SetupGet(l => l.IsConfigured).Returns(configured);

        var config = new Mock<ISystemConfigService>();
        config.Setup(c => c.GetIntAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(cap);

        var service = new ScriptService(
            db,
            repo.Object,
            Mock.Of<IScriptQueueService>(),
            Mock.Of<IReasonRepository>(),
            Mock.Of<IUserDomainRepository>(),
            DomainPassThrough(),
            config.Object,
            Mock.Of<ITaskProgressTracker>(),
            Mock.Of<ITaskRepository>(),
            Mock.Of<IWaveRepository>(),
            labeling.Object,
            TimeProvider.System,
            Mock.Of<ILogger<ScriptService>>());

        return (service, repo, labeling);
    }

    /// <summary>Chủ đề nào gửi lên cũng giữ nguyên — test này không kiểm danh mục chủ đề.</summary>
    private static IDomainService DomainPassThrough()
    {
        var domains = new Mock<IDomainService>();
        domains.Setup(d => d.ResolveActiveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyCollection<string>?>()))
            .ReturnsAsync((string value, CancellationToken _, IReadOnlyCollection<string>? _) => value);
        return domains.Object;
    }

    private static List<Script> CaptureAdded(Mock<IScriptRepository> repo)
    {
        var added = new List<Script>();
        repo.Setup(r => r.Add(It.IsAny<Script>())).Callback<Script>(added.Add);
        return added;
    }

    private static List<ScriptWord> CaptureAddedWords(Mock<IScriptRepository> repo)
    {
        var added = new List<ScriptWord>();
        repo.Setup(r => r.AddWords(It.IsAny<IEnumerable<ScriptWord>>()))
            .Callback<IEnumerable<ScriptWord>>(added.AddRange);
        return added;
    }

    private static MemoryStream Of(string text) =>
        new(Encoding.UTF8.GetBytes(text));
}
