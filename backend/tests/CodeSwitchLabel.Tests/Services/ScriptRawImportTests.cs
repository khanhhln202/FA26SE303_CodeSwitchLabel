using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task JsonImport_AcceptsObjectOrArrayWithOptionalBom(bool array, bool bom)
    {
        var (service, _, _) = CreateService(Db);
        const string row = """
            {"id":"1","domain":"ItTechnology","cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu.","vi_equivalent":"[vi]Em nên quét tài liệu.","alignment":[{"source":"SCAN","target":"quét"}]}
            """;
        using var stream = Of((bom ? "\uFEFF" : "") + "  " + (array ? $"[{row}]" : row));
        var result = await service.ImportAsync(stream, "test.json", AdminUserId, TestContext.Current.CancellationToken);
        Assert.Equal(1, result.Imported);
    }

    [Theory]
    [InlineData("null", "alignment_word_missing")]
    [InlineData("wrong", "alignment_source_mismatch")]
    [InlineData("longSource", "alignment_word_too_long")]
    [InlineData("longTarget", "alignment_word_too_long")]
    public async Task InvalidWordDoesNotBlockCorrectedRow(string issue, string code)
    {
        var (service, repo, _) = CreateService(Db);
        var saved = CaptureAddedWords(repo);
        var row = new ImportScriptItem
        {
            Id = "ok", Domain = "ItTechnology",
            CsTranscript = "[vi]Em nên [en]scan [vi]tài liệu.",
            ViEquivalent = "[vi]Em nên quét tài liệu.",
            Alignment = [new AlignmentItem { Source = "scan", Target = "quét" }]
        };
        var invalid = issue switch
        {
            "null" => null,
            "wrong" => new AlignmentItem { Source = "print", Target = "in" },
            "longSource" => new AlignmentItem { Source = new string('x', 101), Target = "quét" },
            _ => new AlignmentItem { Source = "scan", Target = new string('x', 101) }
        };
        using var stream = Of(System.Text.Json.JsonSerializer.Serialize(new[] { row with { Id = "bad", Alignment = [invalid!] }, row }));
        var result = await service.ImportAsync(stream, "rows.json", AdminUserId, TestContext.Current.CancellationToken);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal(("bad", code), (skipped.Id, skipped.Code));
        Assert.Equal(1, result.Imported);
        Assert.Equal("quét", Assert.Single(saved).ViWord);
    }

    [Fact]
    public async Task Import_InvalidAlignmentDoesNotReserveSentence()
    {
        var (service, repo, _) = CreateService(Db);
        var words = CaptureAddedWords(repo);
        using var stream = Of("""
            [
              {"id":"bad","domain":"IT/Technology","cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu này.","vi_equivalent":"[vi]Em nên quét tài liệu này.","alignment":[]},
              {"id":"ok","domain":"IT/Technology","cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu này.","vi_equivalent":"[vi]Em nên quét tài liệu này.","alignment":[{"source":"scan","target":"quét"}]}
            ]
            """);
        var result = await service.ImportAsync(stream, "corrected.json", AdminUserId, TestContext.Current.CancellationToken);
        Assert.Equal(1, result.Imported);
        var rejected = Assert.Single(result.Skipped);
        Assert.Equal("bad", rejected.Id);
        Assert.Equal("alignment_incomplete", rejected.Code);
        var word = Assert.Single(words);
        Assert.Equal(Assert.Single(result.ScriptIds), word.ScriptId);
        Assert.Equal("quét", word.ViWord);
    }

    [Fact]
    public async Task Import_PostgresUsesOneDomainReadAndTwoIdCommandsFor1001ValidScripts()
    {
        var ct = TestContext.Current.CancellationToken;
        await CommitTestTransactionAsync();
        var commands = 0;
        var idQueries = 0;
        var domainQueries = 0;
        var domainLocks = 0;
        var options = new DbContextOptionsBuilder<CodeSwitchLabelDbContext>(
            Services.GetRequiredService<DbContextOptions<CodeSwitchLabelDbContext>>())
            .LogTo((id, _) => id == RelationalEventId.CommandExecuted, entry =>
            {
                var sql = ((CommandExecutedEventData)entry).Command.CommandText;
                commands++;
                if (sql.Contains("fn_generate_script_id", StringComparison.Ordinal)) idQueries++;
                if (sql.Contains("FROM domain ", StringComparison.OrdinalIgnoreCase))
                {
                    if (sql.Contains("FOR SHARE", StringComparison.Ordinal)) domainLocks++;
                    else domainQueries++;
                }
            }).Options;
        await using var db = new CodeSwitchLabelDbContext(options);
        var service = ActivatorUtilities.CreateInstance<ScriptService>(Services, db,
            new ScriptRepository(db), new DomainService(db));
        var token = Guid.NewGuid().ToString("N");
        var rows = Enumerable.Range(1, 1001).Select(i => new
        {
            id = i.ToString(), domain = i % 2 == 0 ? "ItTechnology" : "Education",
            cs_transcript = $"[vi]Em nên [en]scan [vi]tài liệu số {i} mã {token}.",
            vi_equivalent = $"[vi]Em nên quét tài liệu số {i} mã {token}.",
            alignment = new[] { new { source = "scan", target = "quét" } }
        });
        using var stream = Of(System.Text.Json.JsonSerializer.Serialize(rows));
        var result = await service.ImportAsync(stream, "valid.json", AdminUserId, ct);
        try
        {
            Assert.Empty(result.Skipped);
            Assert.Equal(1001, result.ScriptIds.Distinct().Count());
            Assert.Equal(1, domainQueries);
            Assert.Equal(1, domainLocks);
            Assert.Equal(2, idQueries);
            // Allow provider-dependent write batching, but never a command per row.
            Assert.InRange(commands, 3, 100);
            Assert.Equal(1001, await Db.Scripts.CountAsync(s => s.ImportBatchId == result.BatchId &&
                s.Status == ScriptStatus.Validated, ct));
        }
        finally
        {
            if (result.BatchId is long batchId)
            {
                var scripts = Db.Scripts.Where(s => s.ImportBatchId == batchId);
                var ids = scripts.Select(s => s.ScriptId);
                await Db.ScriptReviews.Where(r => ids.Contains(r.ScriptId)).ExecuteDeleteAsync(ct);
                await scripts.ExecuteDeleteAsync(ct);
                await Db.ImportBatches.Where(b => b.BatchId == batchId).ExecuteDeleteAsync(ct);
            }
        }
    }

    [Fact]
    public async Task Import_BatchesUniqueRowsAcrossChunkBoundary()
    {
        var domains = TestDomains();
        var (service, repo, _) = CreateService(Db, domains: domains);
        var rows = Enumerable.Range(1, 1001).Select(i => new
        {
            id = i.ToString(), domain = "IT/Technology",
            cs_transcript = $"[vi]Em nên [en]scan [vi]tài liệu số {i}.",
            vi_equivalent = $"[vi]Em nên quét tài liệu số {i}.",
            alignment = new[] { new { source = "scan", target = "quét" } }
        });
        using var stream = Of(System.Text.Json.JsonSerializer.Serialize(rows));
        var result = await service.ImportAsync(stream, "batch.json", AdminUserId, TestContext.Current.CancellationToken);
        Assert.Equal(1001, result.ScriptIds.Distinct().Count());
        Mock.Get(domains).Verify(d => d.ListAsync(true, It.IsAny<CancellationToken>()), Times.Once);
        repo.Verify(r => r.GenerateIdsAsync(It.IsAny<int[]>(), It.IsAny<string[]>(), It.IsAny<int[]>(),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportRaw_HaiCapHopLe_NhapCaHai(bool manager)
    {
        var importer = manager ? ManagerUserId : AdminUserId;
        var domains = TestDomains();
        var (service, repo, labeling) = CreateService(Db, domains: domains);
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
            stream, "raw.txt", importedById: importer, domain: "IT/Technology",
            TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Imported);
        Assert.Empty(result.Skipped);
        Mock.Get(domains).Verify(d => d.ResolveActiveAsync("IT/Technology", It.IsAny<CancellationToken>(), null), Times.Once);
        Mock.Get(domains).VerifyNoOtherCalls();
        Assert.All(added, script => Assert.Equal("ItTechnology", script.Domain));
        Assert.All(added, script => Assert.Equal(ScriptStatus.Validated, script.Status));
        repo.Verify(r => r.AddReview(It.Is<ScriptReview>(review =>
            review.UserId == importer && review.Action == ScriptReviewAction.Accepted)), Times.Exactly(2));
        Assert.Equal(2, added.Count);
        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu này.", added[0].CsContent);
        Assert.Equal("[vi]Em nên quét tài liệu này.", added[0].ViContent);
    }

    [Fact]
    public async Task JsonOverride_ResolvesOnceAndIgnoresIndividualDomains()
    {
        var ct = TestContext.Current.CancellationToken;
        var domains = TestDomains();
        var (service, repo, _) = CreateService(Db, domains: domains);
        var added = CaptureAdded(repo);
        using var stream = Of("""
            [
              {"id":"1","domain":"unknown","cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu này.","vi_equivalent":"[vi]Em nên quét tài liệu này.","alignment":[{"source":"scan","target":"quét"}]},
              {"id":"2","cs_transcript":"[vi]Em nên [en]scan [vi]hợp đồng.","vi_equivalent":"[vi]Em nên quét hợp đồng.","alignment":[{"source":"scan","target":"quét"}]}
            ]
            """);
        var result = await service.ImportAsync(stream, "override.json", AdminUserId, ct: ct, domain: "IT/Technology");
        Assert.Equal(2, result.Imported);
        Assert.All(added, script => Assert.Equal("ItTechnology", script.Domain));
        Mock.Get(domains).Verify(d => d.ResolveActiveAsync("IT/Technology", ct, null), Times.Once);
        Mock.Get(domains).VerifyNoOtherCalls();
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
    public async Task ImportRaw_Manager_NghiaRong_BoQua()
    {
        var (service, repo, labeling) = CreateService(Db, configured: true);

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

        Assert.Equal(0, result.Imported);
        Assert.Single(result.Skipped);
        repo.Verify(r => r.AddReview(It.IsAny<ScriptReview>()), Times.Never);
    }

    [Theory]
    [InlineData("db_error", "Không lưu được câu này.")]
    [InlineData("duplicate_content", "Câu này đã tồn tại trong kho.")]
    [InlineData("invalid_row", "Invalid script")]
    public async Task BulkFailure_RetriesOnlyEachRowsWordsAndReleasesEachSavepoint(string code, string reason)
    {
        var ct = TestContext.Current.CancellationToken;
        var (service, repo, _) = CreateService(Db);
        var tx = new Mock<IDbContextTransaction>();
        repo.Setup(r => r.BeginTransactionAsync(ct)).ReturnsAsync(tx.Object);
        var depth = 0;
        var peak = 0;
        tx.Setup(t => t.CreateSavepointAsync(It.IsAny<string>(), ct))
            .Callback(() => peak = Math.Max(peak, ++depth)).Returns(Task.CompletedTask);
        tx.Setup(t => t.ReleaseSavepointAsync(It.IsAny<string>(), ct))
            .Callback(() => depth--).Returns(Task.CompletedTask);

        var groups = new List<IEnumerable<ScriptWord>>();
        repo.Setup(r => r.AddWords(It.IsAny<IEnumerable<ScriptWord>>()))
            .Callback<IEnumerable<ScriptWord>>(groups.Add);
        var saves = 0;
        repo.Setup(r => r.SaveChangesAsync(ct)).ReturnsAsync(() =>
        {
            // Batch creation, failed bulk, three writes for row one, then row two fails.
            if (++saves == 2) throw new DbUpdateException("bulk failed");
            if (saves == 6)
                throw code switch
                {
                    "duplicate_content" => new DbUpdateException("conflict",
                        new Npgsql.PostgresException("duplicate", "ERROR", "ERROR", Npgsql.PostgresErrorCodes.UniqueViolation)),
                    "invalid_row" => new UnprocessableException(code, reason),
                    _ => new DbUpdateException("write failed")
                };
            return 1;
        });
        using var stream = Of("""
            [
              {"id":"first","domain":"ItTechnology","cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu này.","vi_equivalent":"[vi]Em nên quét tài liệu này.","alignment":[{"source":"scan","target":"quét"}]},
              {"id":"bad","domain":"ItTechnology","cs_transcript":"[vi]Em nên [en]scan [vi]hợp đồng.","vi_equivalent":"[vi]Em nên quét hợp đồng.","alignment":[{"source":"scan","target":"quét"}]},
              {"id":"last","domain":"ItTechnology","cs_transcript":"[vi]Em nên [en]scan [vi]hóa đơn.","vi_equivalent":"[vi]Em nên quét hóa đơn.","alignment":[{"source":"scan","target":"quét"}]}
            ]
            """);
        var result = await service.ImportAsync(stream, "retry.json", AdminUserId, ct);
        Assert.Equal(new ImportSkippedDto("bad", code, reason), Assert.Single(result.Skipped));
        repo.Verify(r => r.ClearTracked(), Times.Exactly(2));
        Assert.Equal(2, result.Imported);
        Assert.Equal(4, groups.Count);
        var bulk = groups[0].ToArray();
        for (var i = 0; i < 3; i++)
        {
            // A deferred Where over every word would scan the entire batch on each retry.
            var words = Assert.IsAssignableFrom<IReadOnlyCollection<ScriptWord>>(groups[i + 1]);
            Assert.Same(bulk[i], Assert.Single(words));
        }
        Assert.Equal([bulk[0].ScriptId, bulk[2].ScriptId], result.ScriptIds);
        Assert.Equal(0, depth);
        Assert.Equal(2, peak);
        tx.Verify(t => t.RollbackToSavepointAsync(It.IsAny<string>(), ct), Times.Exactly(2));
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
        CodeSwitchLabelDbContext db, bool configured = true, int cap = 100_000,
        IDomainService? domains = null)
    {
        var repo = new Mock<IScriptRepository>();
        var databaseRepository = new ScriptRepository(db);
        repo.Setup(r => r.GetImporterRoleAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .Returns((long userId, CancellationToken ct) => databaseRepository.GetImporterRoleAsync(userId, ct));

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
        repo.Setup(r => r.GenerateIdsAsync(It.IsAny<int[]>(), It.IsAny<string[]>(), It.IsAny<int[]>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((int[] counts, string[] _, int[] _, CancellationToken _) =>
                counts.Select(_ => $"s_111{nextId++:D6}").ToList());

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
            domains ?? TestDomains(),
            config.Object,
            Mock.Of<ITaskProgressTracker>(),
            Mock.Of<ITaskRepository>(),
            Mock.Of<IWaveRepository>(),
            labeling.Object,
            TimeProvider.System,
            Mock.Of<ILogger<ScriptService>>());

        return (service, repo, labeling);
    }

    private static IDomainService TestDomains()
    {
        var domains = new Mock<IDomainService>();
        domains.Setup(d => d.ResolveActiveAsync("IT/Technology", It.IsAny<CancellationToken>(), null))
            .ReturnsAsync("ItTechnology");
        domains.Setup(d => d.ListAsync(true, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new CodeSwitchLabel.Services.Dtos.TopicDto("ItTechnology", "IT/Technology", true)]);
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
