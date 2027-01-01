using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class LabelingPipelineTests
{
    private static readonly Dictionary<string, LearnedWordRole> EmptyDictionary = [];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryPreservesCorrectedOccurrenceAgainstLearnedRule(bool repairTranslation)
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            calls.Add(model);
            Assert.Equal("en", batch[0].GetProperty("proposedLabels")[1].GetString());
            Assert.Equal(calls.Count == 3 ? "vận chuyển" : "giao",
                batch[0].GetProperty("proposedAlignment")[0].GetProperty("target").GetString());
            return Task.FromResult(repairTranslation
                ? """[{"id":1,"labels":["vi","en","vi"],"alignment":[{"source":"ship","target":"vận chuyển"}]}]"""
                : """[{"id":1,"labels":["vi","en","vi"],"alignment":[{"source":"ship","target":"giao"}]}]""");
        }));
        var draft = new LabelingPipeline.SavedDraft("[vi]Mình [en]ship [vi]ship", [new() { Source = "ship", Target = "giao" }]);
        var result = await Create(http).SuggestAsync([(1, "Mình ship ship")],
            new Dictionary<string, LearnedWordRole> { ["ship"] = LearnedWordRole.Vietnamese },
            TestContext.Current.CancellationToken, savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft> { [1] = draft });
        Assert.Equal(repairTranslation ? new[] { "cross", "initial", "cross" } : ["cross"], calls);
        Assert.Equal(draft.TaggedText, result[1].TaggedText);
        Assert.Equal(repairTranslation ? "vận chuyển" : "giao", Assert.Single(result[1].Alignment).Target);
        Assert.Equal(LabelingPipeline.Verified, result[1].Source);
    }

    [Fact]
    public async Task TimedOutFinalCheckDoesNotRepeatCorrection()
    {
        var calls = new List<string>();
        using var budget = new CancellationTokenSource();
        using var http = new HttpClient(new ModelHandler((model, _, ct) =>
        {
            calls.Add(model);
            if (calls.Count == 4)
            {
                budget.Cancel();
                return Task.FromCanceled<string>(ct);
            }
            return Task.FromResult(calls.Count is 1 or 5
                ? """[{"id":1,"labels":["en"],"alignment":[{"source":"scan","target":"rà"}]}]"""
                : """[{"id":1,"labels":["en"],"alignment":[{"source":"scan","target":"quét"}]}]""");
        }));
        var ct = TestContext.Current.CancellationToken;
        var first = (await Create(http).SuggestAsync([(1, "scan")], EmptyDictionary, ct, budget.Token))[1];
        Assert.Equal("crossCheck", first.PendingStage);
        Assert.Equal(LabelingPipeline.Revised, first.Source);
        var retry = await Create(http).SuggestAsync([(1, "scan")], EmptyDictionary, ct,
            savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft>
            {
                [1] = new(first.TaggedText, first.Alignment, first.LabelModels, IsRevision: true)
            });
        Assert.Equal(["initial", "cross", "initial", "cross", "cross"], calls);
        Assert.True(retry[1].NeedsReview);
        Assert.Null(retry[1].PendingStage);
        Assert.Equal("quét", Assert.Single(retry[1].Alignment).Target);
    }

    [Fact]
    public async Task IncompleteScriptDisagreementWaitsForBackup()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "cross"
            ? """[{"id":1,"labels":["vi","en"]}]"""
            : """[{"id":1,"labels":["vi","en"],"alignment":[{"source":"file","target":"tệp"}]}]""")));
        var check = await Create(http, backup: true).CheckScriptAsync("[en]scan file", "scan tệp",
            [new() { Source = "scan", Target = "quét" }, new() { Source = "file", Target = "tệp" }],
            TestContext.Current.CancellationToken, default, null);
        Assert.NotNull(check);
        Assert.Contains(0, check.DisputedPositions);
        Assert.Equal("tệp", Assert.Single(check.Alignment).Target);
    }

    [Fact]
    public async Task OmittedNameCheckTriesBackupWithoutRepair()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, _, _) =>
        {
            calls.Add(model);
            return Task.FromResult(model == "cross"
                ? """[{"id":1,"labels":["vi"]}]"""
                : """[{"id":1,"labels":["vi"],"alignment":[{"source":"Lan","target":"Lan","relation":"proper_noun"}]}]""");
        }));
        var result = await Create(http, backup: true).SuggestAsync([(1, "Lan")], EmptyDictionary, TestContext.Current.CancellationToken);
        Assert.Equal(["initial", "cross", "other"], calls);
        Assert.Equal("Lan", Assert.Single(result[1].Alignment).Target);
        Assert.Equal(LabelingPipeline.Verified, result[1].Source);
    }

    [Fact]
    public async Task EmptyCheckCanDisputeVietnameseName()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, _, _) =>
        {
            calls.Add(model);
            return Task.FromResult(calls.Count == 1
                ? """[{"id":1,"labels":["vi"],"alignment":[{"source":"Lan","target":"Lan","relation":"proper_noun"}]}]"""
                : """[{"id":1,"labels":["vi"],"alignment":[]}]""");
        }));
        var result = await Create(http).SuggestAsync([(1, "Lan")], EmptyDictionary, TestContext.Current.CancellationToken);
        Assert.Equal(["initial", "cross", "initial", "cross"], calls);
        Assert.Empty(result[1].Alignment);
        Assert.Equal(LabelingPipeline.Verified, result[1].Source);
    }

    [Fact]
    public async Task PrefersDifferentModelSizeBeforeReusingDraftModel()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, _, _) =>
        {
            calls.Add(model);
            return Task.FromResult("""[{"id":1,"labels":["en"],"alignment":[{"source":"scan","target":"quét"}]}]""");
        }));
        var monitor = new Mock<IOptionsMonitor<LlmOptions>>();
        monitor.Setup(x => x.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions
        {
            Endpoint = "https://cross.example/v1", Model = "qwen:7b",
            Fallbacks = [new() { Name = "backup", Endpoint = "https://cross.example/v1", Model = "qwen:32b" }]
        });
        var pipeline = new LabelingPipeline(new LlmTransport(http, TimeProvider.System,
            NullLogger<LlmTransport>.Instance), new LlmConfigStore(Options.Create(new LlmOptions()), monitor.Object),
            NullLogger<LabelingPipeline>.Instance);
        await pipeline.CheckScriptAsync("[en]scan", "quét", [new() { Source = "scan", Target = "quét" }],
            TestContext.Current.CancellationToken, default, ["qwen:7b"]);

        Assert.Equal(["qwen:32b"], calls);
    }

    [Fact]
    public async Task ChangedScriptNameTriesBackupBeforeRepair()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "cross"
            ? """[{"id":1,"labels":["en"],"alignment":[{"source":"Paris","target":"London","relation":"proper_noun"}]}]"""
            : """[{"id":1,"labels":["en"],"alignment":[{"source":"Paris","target":"Paris","relation":"proper_noun"}]}]""")));
        var check = await Create(http, backup: true).CheckScriptAsync("[en]Paris", "Paris",
            [new() { Source = "Paris", Target = "Paris", Relation = "proper_noun" }],
            TestContext.Current.CancellationToken, default, null);

        Assert.True(check?.AlignmentConfirmed);
    }

    [Fact]
    public async Task MissingProperNameTargetTriesBackupBeforeNormalizing()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "cross"
            ? """[{"id":1,"labels":["en"],"alignment":[{"source":"Paris","relation":"proper_noun"}]}]"""
            : """[{"id":1,"labels":["en"],"alignment":[{"source":"Paris","target":"Paris","relation":"proper_noun"}]}]""")));
        var draft = new LabelingPipeline.SavedDraft("[en]Paris",
            [new() { Source = "Paris", Target = "Paris", Relation = "proper_noun" }]);
        var result = await Create(http, useInitial: false, backup: true).SuggestAsync([(1, "Paris")],
            EmptyDictionary, TestContext.Current.CancellationToken,
            savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft> { [1] = draft });

        Assert.Equal(LabelingPipeline.Verified, result[1].Source);
    }

    [Fact]
    public async Task EmptyCheckForPartialDraftTriesBackupAndKeepsBothTranslations()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, _, _) =>
        {
            calls.Add(model);
            return Task.FromResult(model == "cross"
                ? """[{"id":1,"labels":["en","en"],"alignment":[]}]"""
                : """[{"id":1,"labels":["en","en"],"alignment":[{"source":"scan","target":"quét"},{"source":"file","target":"tệp"}]}]""");
        }));
        var draft = new LabelingPipeline.SavedDraft("[en]scan file", [new() { Source = "scan", Target = "quét" }]);
        var result = await Create(http, useInitial: false, backup: true).SuggestAsync([(1, "scan file")],
            EmptyDictionary, TestContext.Current.CancellationToken,
            savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft> { [1] = draft });

        Assert.Equal(["cross", "other"], calls);
        Assert.Equal(["quét", "tệp"], result[1].Alignment.Select(a => a.Target));
    }

    [Fact]
    public async Task NumericTagDifferenceStillRequiresTranslationCoverage()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "cross"
            ? """[{"id":1,"labels":["en","vi"],"alignment":[]}]"""
            : """[{"id":1,"labels":["en","en"],"alignment":[{"source":"scan","target":"quét"}]}]""")));
        var draft = new LabelingPipeline.SavedDraft("[en]scan 2", [new() { Source = "scan", Target = "quét" }]);
        var result = await Create(http, useInitial: false, backup: true).SuggestAsync([(1, "scan 2")],
            EmptyDictionary, TestContext.Current.CancellationToken,
            savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft> { [1] = draft });

        Assert.Equal(LabelingPipeline.Verified, result[1].Source);
    }

    [Fact]
    public async Task PartialVideoCheckFallsBackToCompleteAnswer()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "cross"
            ? """[{"id":1,"labels":["en","en"],"alignment":[{"source":"scan","target":"quét"}]}]"""
            : """[{"id":1,"labels":["en","en"],"alignment":[{"source":"scan","target":"quét"},{"source":"file","target":"tệp"}]}]""")));
        var draft = new LabelingPipeline.SavedDraft("[en]scan file",
            [new() { Source = "scan", Target = "quét" }, new() { Source = "file", Target = "tệp" }]);
        var result = await Create(http, useInitial: false, backup: true).SuggestAsync([(1, "scan file")],
            EmptyDictionary, TestContext.Current.CancellationToken,
            savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft> { [1] = draft });

        Assert.Equal(LabelingPipeline.Verified, result[1].Source);
    }

    [Fact]
    public async Task MatchingUppercaseProperNamesCannotChangeTarget()
    {
        using var http = new HttpClient(new ModelHandler((_, _, _) => Task.FromResult(
            """[{"id":1,"labels":["en"],"alignment":[{"source":"Paris","target":"London","relation":"PROPER_NOUN"}]}]""")));
        var check = await Create(http).CheckScriptAsync("[en]Paris", "Paris",
            [new() { Source = "Paris", Target = "London", Relation = "PROPER_NOUN" }],
            TestContext.Current.CancellationToken, default, null);
        Assert.Null(check);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialScriptCheckFallsBackToCompleteAnswer(bool missingTarget)
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, _, _) =>
        {
            calls.Add(model);
            return Task.FromResult(model == "cross"
                ? missingTarget
                    ? """[{"id":1,"labels":["en","en"],"alignment":[{"source":"scan","target":"quét"},{"source":"file"}]}]"""
                    : """[{"id":1,"labels":["en","en"],"alignment":[{"source":"scan","target":"quét"}]}]"""
                : """[{"id":1,"labels":["en","en"],"alignment":[{"source":"scan","target":"quét"},{"source":"file","target":"tệp"}]}]""");
        }));
        var check = await Create(http, backup: true).CheckScriptAsync("[en]scan file", "quét tệp",
            [new() { Source = "scan", Target = "quét" }, new() { Source = "file", Target = "tệp" }],
            TestContext.Current.CancellationToken, default, null);
        Assert.Equal(["cross", "other"], calls);
        Assert.True(check?.AlignmentConfirmed);
    }

    [Fact]
    public async Task PreviewTranslationChecksSeparateSynonymsFromDisagreementsAndMissingEvidence()
    {
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            Assert.Equal("cross", model);
            Assert.Equal(2, batch[0].GetProperty("contexts").GetArrayLength());
            Assert.Equal("agenda", batch[1].GetProperty("source").GetString());
            return Task.FromResult("""
                [{"id":0,"fits":true},{"id":1,"fits":false,"alternative":"lịch trình"},
                 {"id":2,"fits":true},{"id":2,"fits":false},{"id":3,"fits":false,"alternative":"ca nô"}]
                """);
        }));
        var pipeline = Create(http);
        await pipeline.LoadAsync(TestContext.Current.CancellationToken);
        var result = await pipeline.CheckTranslationsAsync("travel light và travel theo agenda đi cano",
            [new("travel", "du lịch"), new("gender", "giới tính", "ở gender", "agenda"), new("light", "gọn nhẹ"), new("cano", "ca nô")],
            TestContext.Current.CancellationToken);
        Assert.True(result[0].FitsContext);
        Assert.False(result[1].FitsContext);
        Assert.Equal("lịch trình", result[1].Alternative);
        Assert.Null(result[2].FitsContext);
        Assert.Null(result[3].FitsContext);
    }

    [Fact]
    public async Task CopiedEnglishTermsAreNotVerifiedAsNamesEvenWhenTheTwoModelsAgree()
    {
        using var http = new HttpClient(new ModelHandler((_, _, _) => Task.FromResult("""
            [{"id":1,"labels":["vi","en","en"],"alignment":[
              {"source":"review","target":"review","relation":"proper_noun"},
              {"source":"Paris","target":"Paris","relation":"proper_noun"}]}]
            """)));
        var result = await Create(http).SuggestAsync([(1, "đọc review Paris")], EmptyDictionary,
            TestContext.Current.CancellationToken);
        var suggestion = result[1];
        Assert.Equal("bài đánh giá", suggestion.Alignment[0].Target);
        Assert.Equal("semantic_equivalent", suggestion.Alignment[0].Relation);
        Assert.Equal("proper_noun", suggestion.Alignment[1].Relation);
        Assert.True(suggestion.NeedsReview);
        Assert.NotEqual(LabelingPipeline.Verified, suggestion.Source);
    }

    [Fact]
    public void PreviewGroupsCopiedPhrasesWithoutLosingStandaloneWordsOrChangingTranslations()
    {
        string[] words = ["summer", "camp", "travel", "light", "New", "York", "check", "in"];
        var draft = words.Select(x => new CodeSwitchLabel.Services.Dtos.AlignmentItem
            { Source = x, Target = x, Relation = "proper_noun" }).ToArray();
        const string tagged = "[en]travel [vi]và [en]travel light [vi]đi [en]summer camp [vi]ở [en]New York [vi]và [en]check in";
        var grouped = VideoTranslations.GroupCopied(tagged, draft);
        var hints = VideoTranslations.Suggest("check in ở những địa điểm nổi tiếng", grouped);
        Assert.Equal(["travel light", "summer camp", "New York", "check in", "travel"], grouped.Select(x => x.Source));
        Assert.Equal(["đi du lịch với hành lý gọn nhẹ", "trại hè", "chụp ảnh đánh dấu sự có mặt", "đi du lịch"], hints.Select(x => x.Target));
        var activities = VideoTranslations.Suggest("đi zip line phát triển thành phố với một planning trong đầu",
            [new() { Source = "zip line", Target = "zip line" }, new() { Source = "planning", Target = "planning" }]);
        Assert.Equal(["trượt dây cáp mạo hiểm", "quy hoạch"], activities.Select(x => x.Target));
        Assert.Equal(words, draft.Select(x => x.Source));
        Assert.Equal(draft, VideoTranslations.GroupCopied("[en]summer [vi]và [en]camp", draft));
        draft[1] = draft[1] with { Target = "trại", Relation = "semantic_equivalent" };
        Assert.DoesNotContain(VideoTranslations.GroupCopied(tagged, draft), x => x.Source == "summer camp");
    }

    [Fact]
    public void ContextHintsProtectNamesAndTranslationsAndSeparateTranscriptCorrections()
    {
        string[] words = ["relax", "review", "travel", "light", "gender", "chill", "planning", "Mary", "New York"];
        var draft = words.Select(x => new CodeSwitchLabel.Services.Dtos.AlignmentItem
            { Source = x, Target = x, Relation = "proper_noun" }).ToArray();
        var hints = VideoTranslations.Suggest(
            "relax đọc review travel light hành trình ở gender chill quy hoạch planning Mary New York", draft);
        Assert.Equal(["thư giãn", "bài đánh giá", "đi du lịch", "gọn nhẹ", "lịch trình", "thư thái", "quy hoạch"],
            hints.Select(h => h.Target));
        Assert.Equal("agenda", Assert.Single(hints, h => h.Replacement != null).Replacement);
        var preview = VideoTranslations.Apply(draft, hints);
        Assert.Equal("gender", draft[4].Source);
        Assert.Equal("agenda", preview[4].Source);
        Assert.All(preview.Take(7), x => Assert.Equal("semantic_equivalent", x.Relation));
        Assert.All(preview.Skip(7), x => Assert.Equal("proper_noun", x.Relation));
        Assert.Empty(VideoTranslations.Suggest("đèn light", [draft[3], draft[1] with { Target = "nhận xét" }]));
        Assert.Equal("giới tính", Assert.Single(VideoTranslations.Suggest("gender", [draft[4]])).Target);
    }

    [Fact]
    public async Task CrossCheckAcceptsDistinctEntriesForRepeatedSpansInSavedDraft()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) =>
        {
            Assert.Equal("cross", model);
            return Task.FromResult("""[{"id":62,"labels":["en","en","vi","en","en"],"alignment":[{"source":"New York","relation":"proper_noun","target":"New York"},{"source":"New York","relation":"proper_noun","target":"New York"}]}]""");
        }));
        var result = await Create(http).SuggestAsync([(62, "New York rồi New York")], EmptyDictionary,
            TestContext.Current.CancellationToken, savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft>
            {
                [62] = new("[en]New York [vi]rồi [en]New York",
                    [new() { Source = "New York", Relation = "proper_noun", Target = "New York" }])
            });
        Assert.Equal(LabelingPipeline.Verified, result[62].Source);
        Assert.False(result[62].NeedsReview);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewRequiresExplicitPhraseAgreement(bool fits)
    {
        using var http = new HttpClient(new ModelHandler((_, _, _) =>
            Task.FromResult(JsonSerializer.Serialize(new[] { new { id = 62, labels = new[] { "en", "en" },
                verdicts = new[] { new { source = "summer camp", fits } } } }))));
        var draft = new LabelingPipeline.SavedDraft("[en]summer camp",
            [new() { Source = "summer camp", Target = "trại hè" }]);
        var result = await Create(http).AuditSegmentAsync(145, 62, "summer camp", draft,
            TestContext.Current.CancellationToken, phrasePreview: true);
        Assert.Equal(fits, result.Confirmed);
        Assert.Equal(!fits, result.DisputedSources.Contains("SUMMER CAMP"));
    }

    [Theory]
    [InlineData("tệp", true)]
    [InlineData("hồ sơ", false)]
    public async Task AuditChecksEachRepeatedIndexAndKeepsTranslationDisagreements(string translation, bool confirmed)
    {
        var prefix = string.Join(' ', Enumerable.Repeat("hôm", 1160));
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            Assert.Equal("cross", model);
            Assert.Equal([1160, 1162], batch[0].GetProperty("proposedEnglish").EnumerateArray().Select(x => x.GetInt32()));
            return Task.FromResult(JsonSerializer.Serialize(new[] { new { id = 62, english = new[] { 1160, 1162 },
                alignment = new[] { new { source = "file", target = translation } } } }));
        }));
        var draft = new LabelingPipeline.SavedDraft($"[vi]{prefix} [en]file [vi]và [en]file",
            [new() { Source = "file", Target = "tệp" }]);
        var result = await Create(http).AuditSegmentAsync(145, 62, $"{prefix} file và file", draft,
            TestContext.Current.CancellationToken);
        Assert.Equal(2, result.EnglishOccurrences);
        Assert.Equal(1, result.DistinctEnglishWords);
        Assert.True(result.SavedAlignmentComplete);
        Assert.True(result.CheckedAlignmentComplete);
        Assert.Equal(confirmed, result.Confirmed);
        Assert.Equal(confirmed, result.DisputedSources.Length == 0);
        Assert.Equal("tệp", Assert.Single(draft.Alignment).Target);
    }

    [Fact]
    public async Task ConflictingDuplicateTranslationRequiresReview()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "initial"
            ? """[{"id":1,"labels":["en"],"alignment":[{"source":"bank","target":"ngân hàng"}]}]"""
            : """[{"id":1,"labels":["en"],"alignment":[{"source":"bank","target":"ngân hàng"},{"source":"bank","target":"bờ sông"}]}]""")));
        var result = await Create(http).SuggestAsync([(1, "bank")], EmptyDictionary, TestContext.Current.CancellationToken);

        Assert.True(result[1].NeedsReview);
    }

    [Fact]
    public async Task SavedTranslationGetsCheckedWhenRulesCoverLabelsAndOnlyInitialModelExists()
    {
        using var http = new HttpClient(new ModelHandler((_, _, _) => Task.FromResult("""
            [{"id":1,"labels":["vi","en"],"alignment":[{"source":"scan","target":"quét"}]}]
            """)));
        var draft = new LabelingPipeline.SavedDraft("[vi]Thử [en]scan", [new() { Source = "scan", Target = "quét" }]);
        var result = await Create(http, useCross: false).SuggestAsync([(1, "Thử scan")],
            new Dictionary<string, LearnedWordRole> { ["scan"] = LearnedWordRole.English },
            TestContext.Current.CancellationToken,
            savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft> { [1] = draft });

        Assert.False(result[1].NeedsReview);
        Assert.Null(result[1].PendingStage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScriptRejectsReversedEntriesOrChangedProperName(bool reversed)
    {
        var response = reversed
            ? """[{"id":1,"labels":["en","en"],"alignment":[{"source":"file","target":"tệp"},{"source":"Paris","target":"Paris","relation":"proper_noun"}]}]"""
            : """[{"id":1,"labels":["en","en"],"alignment":[{"source":"Paris","target":"Paris","relation":"proper_noun"},{"source":"file","target":"tệp"}]}]""";
        using var http = new HttpClient(new ModelHandler((_, _, _) => Task.FromResult(response)));
        var check = await Create(http).CheckScriptAsync("[en]Paris file", "Paris tệp",
            [new() { Source = "Paris", Target = reversed ? "Paris" : "London", Relation = "proper_noun" },
             new() { Source = "file", Target = "tệp" }], TestContext.Current.CancellationToken, default, null);

        Assert.False(check?.AlignmentConfirmed ?? false);
    }

    [Fact]
    public async Task SameModelAndKeyStillReceiveASeparateCheckWithAlignment()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            calls.Add(model);
            if (calls.Count == 2)
            {
                Assert.Equal("en", batch[0].GetProperty("proposedLabels")[0].GetString());
                Assert.Equal("xin chào thế giới", batch[0].GetProperty("proposedAlignment")[0].GetProperty("target").GetString());
            }
            return Task.FromResult("""[{"id":1,"labels":["en","en"],"alignment":[{"source":"Hello world","target":"xin chào thế giới"}]}]""");
        }));
        var transport = new LlmTransport(http, TimeProvider.System, NullLogger<LlmTransport>.Instance);
        var initial = Options.Create(new LlmOptions
        {
            Fallbacks = [new() { Name = "backup", Endpoint = "https://initial.example/v1", Model = "shared" }]
        });
        var cross = new Mock<IOptionsMonitor<LlmOptions>>();
        cross.Setup(options => options.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions
        {
            Endpoint = "https://cross.example/v1", Model = "SHARED"
        });
        var pipeline = new LabelingPipeline(transport, new LlmConfigStore(initial, cross.Object), NullLogger<LabelingPipeline>.Instance);

        var labels = await pipeline.SuggestAsync([(1, "Hello world")], EmptyDictionary,
            TestContext.Current.CancellationToken);

        Assert.True(pipeline.CanCrossCheck);
        Assert.Equal(["shared", "SHARED"], calls);
        Assert.Equal(LabelingPipeline.Verified, labels[1].Source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, true)]
    public async Task PrefersAnotherModelPerDraftAndFallsBackToTheOriginal(bool unavailable, bool omitted = false)
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            var item = Assert.Single(batch.EnumerateArray());
            var id = item.GetProperty("id").GetInt32();
            calls.Add($"{model}:{id}");
            Assert.Equal("quét", item.GetProperty("proposedAlignment")[0].GetProperty("target").GetString());
            if (unavailable && model == "other")
                return Task.FromResult(omitted ? """[{"id":1,"labels":["en"]}]"""
                    : """[{"id":1,"labels":["en"],"alignment":"invalid"}]""");
            return Task.FromResult(JsonSerializer.Serialize(new[] { new
            {
                id, labels = new[] { "en" }, alignment = new[] { new { source = "scan", target = "quét" } }
            } }));
        }));
        var monitor = new Mock<IOptionsMonitor<LlmOptions>>();
        monitor.Setup(x => x.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions
        {
            Endpoint = "https://cross.example/v1", Model = "gemini",
            Fallbacks = [new() { Name = "backup", Endpoint = "https://cross.example/v1", Model = "other" }]
        });
        var pipeline = new LabelingPipeline(new LlmTransport(http, TimeProvider.System,
            NullLogger<LlmTransport>.Instance), new LlmConfigStore(Options.Create(new LlmOptions()), monitor.Object),
            NullLogger<LabelingPipeline>.Instance);
        var results = await pipeline.SuggestAsync([(1, "scan"), (2, "scan")], EmptyDictionary,
            TestContext.Current.CancellationToken, savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft>
            {
                [1] = new("[en]scan", [new() { Source = "scan", Target = "quét" }], ["openrouter/free", "google/Gemini:free"]),
                [2] = new("[en]scan", [new() { Source = "scan", Target = "quét" }], ["other"])
            });
        Assert.Equal(unavailable ? new[] { "gemini:2", "other:1", "gemini:1" } : ["gemini:2", "other:1"], calls);
        Assert.All(results.Values, r => Assert.Equal(LabelingPipeline.Verified, r.Source));
    }

    [Fact]
    public async Task AuditUsesSeparateKeyForSharedModelAndReportsMissingAnswers()
    {
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            Assert.Equal("shared", model);
            Assert.Equal("Theo dõi", batch[0].GetProperty("vietnameseReference").GetString());
            Assert.Equal("Không", batch[1].GetProperty("vietnameseReference").GetString());
            Assert.Equal("vi", batch[0].GetProperty("proposedLabels")[0].GetString());
            return Task.FromResult("""[{"id":1,"labels":["en"]},{"id":2,"labels":["vi"]},{"id":3,"labels":[]}]""");
        }));
        var initial = Options.Create(new LlmOptions
        {
            Endpoint = "https://example.org/v1", Model = "shared", ApiKey = "first"
        });
        var cross = new Mock<IOptionsMonitor<LlmOptions>>();
        cross.Setup(o => o.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions
        {
            Endpoint = "https://example.org/v1", Model = "shared", ApiKey = "second"
        });
        var pipeline = new LabelingPipeline(new LlmTransport(http, TimeProvider.System,
            NullLogger<LlmTransport>.Instance), new LlmConfigStore(initial, cross.Object),
            NullLogger<LabelingPipeline>.Instance);
        var result = await pipeline.AuditAsync([("a", "[vi]track.", "Theo dõi"),
            ("b", "[vi]không", "Không"), ("c", "[vi]thử", "Thử")], TestContext.Current.CancellationToken);
        Assert.Equal(new LabelingPipeline.LabelDifference(1, "track", "vi", "en"),
            Assert.Single(result[0].Differences));
        Assert.True(result[1].Checked);
        Assert.Empty(result[1].Differences);
        Assert.False(result[2].Checked);
    }

    [Fact]
    public async Task CombinesSpansAndKeepsVietnameseEvidenceThroughBothModels()
    {
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            Assert.Equal(["Sao", "bên", "y", "tế", "dùng", "machine", "learning", "2026"],
                batch[0].GetProperty("tokens").EnumerateArray().Select(token => token.GetString()));
            if (model == "cross")
            {
                Assert.Equal(["vi", "vi", "vi", "vi", "vi", "en", "en", "en"],
                    batch[0].GetProperty("proposedLabels").EnumerateArray().Select(label => label.GetString()));
                return Task.FromResult("""
                    [{"id":5,"labels":["vi","vi","vi","vi","vi","en","en","vi"],"alignment":[{"source":"machine learning","target":"học máy"}]},
                     {"id":6,"labels":["en","en"]}]
                    """);
            }
            return Task.FromResult("""
                [{"id":5,"labels":["en","en","en","en","en","en","en","vi"],"alignment":[{"source":"machine learning","target":"học máy"}]},
                 {"id":6,"labels":["en","en"]}]
                """);
        }));
        var labels = await Create(http).SuggestAsync(
            [(5, "Sao bên y tế dùng machine，learning? 2026."), (6, "Hello world!"), (7, "？！…")],
            EmptyDictionary, TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Sao bên y tế dùng [en]machine learning 2026", labels[5].TaggedText);
        Assert.Equal("vi", labels[5].Language);
        Assert.Equal("[en]Hello world", labels[6].TaggedText);
        Assert.Equal("en", labels[6].Language);
        Assert.Equal(LabelingPipeline.Verified, labels[5].Source);
        Assert.False(labels[5].NeedsReview);
        Assert.False(labels.ContainsKey(7));
    }

    [Fact]
    public async Task DoesNotVerifyLabelsOverruledByRules()
    {
        using var http = new HttpClient(new ModelHandler((_, _, _) =>
            Task.FromResult("""[{"id":1,"labels":["en","en","en","en","en"]}]""")));
        var result = await Create(http).SuggestAsync([(1, "meet me at the café")], EmptyDictionary,
            TestContext.Current.CancellationToken);

        Assert.Equal("[en]meet me at the [vi]café", result[1].TaggedText);
        Assert.Equal(LabelingPipeline.InitialOnly, result[1].Source);
        Assert.True(result[1].NeedsReview);
    }

    [Fact]
    public async Task RetriesCrossCheckWithSavedDraftBeforeRequestingNewDrafts()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            calls.Add(model);
            return Task.FromResult(model == "cross" && batch[0].GetProperty("id").GetInt32() == 2
                ? """[{"id":2,"labels":["vi","en"],"alignment":[{"source":"upload","target":"tải lên"}]}]""" : "[]");
        }));
        var result = await Create(http).SuggestAsync([(1, "Hello"), (2, "Thử upload!")], EmptyDictionary,
            TestContext.Current.CancellationToken, savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft>
            {
                [2] = new("[vi]Thử [en]upload", [new() { Source = "upload", Target = "tải lên" }])
            });

        Assert.Equal(["cross", "initial", "cross"], calls);
        Assert.Equal(LabelingPipeline.Verified, result[2].Source);
    }

    [Fact]
    public async Task RepairsVideoTranslationAndVerifiesItOnce()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            calls.Add(model);
            if (calls.Count == 3)
                Assert.Equal("quét", batch[0].GetProperty("crossCheckAlignment")[0].GetProperty("target").GetString());
            var translation = calls.Count == 1 ? "sao chép" : "quét";
            return Task.FromResult(JsonSerializer.Serialize(new[] { new
            {
                id = 1, labels = new[] { "en" }, alignment = new[] { new { source = "scan", target = translation } }
            } }));
        }));
        var result = await Create(http).SuggestAsync([(1, "scan")], EmptyDictionary, TestContext.Current.CancellationToken);
        Assert.Equal(["initial", "cross", "initial", "cross"], calls);
        Assert.Equal(LabelingPipeline.Verified, result[1].Source);
        Assert.Equal("quét", Assert.Single(result[1].Alignment).Target);
    }

    [Fact]
    public async Task KeepsValidSubspanTranslationsAndFillsGapsFromCrossCheck()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "initial"
            ? """
              [{"id":1,"labels":["vi","vi","en","en","en","en","en","vi","en"],
                "alignment":[{"source":"scan","target":"quét","relation":"semantic_equivalent"},
                             {"source":"scanner","target":"máy quét","relation":"semantic_equivalent"},
                             {"source":"JIRA","target":"dịch sai","relation":"proper_noun"},
                             {"source":"dùng scan","target":"quét","relation":"semantic_equivalent"},
                             {"source":123,"target":"lỗi"}]},
               {"id":2,"labels":["vi","en"]}]
              """
            : """
              [{"id":1,"labels":["vi","vi","en","en","en","en","en","vi","en"],
                "alignment":[{"source":"scan","target":"rà soát","relation":"semantic_equivalent"},
                             {"source":"source code","target":"mã nguồn","relation":"semantic_equivalent"},
                             {"source":"ACME","target":"ACME","relation":"proper_noun"}]},
               {"id":2,"labels":["vi","en"],"alignment":[{"source":"other","target":"khác"}]}]
              """)));

        var labels = await Create(http).SuggestAsync(
            [(1, "Acme dùng Scan source code Jira now rồi deploy"), (2, "Thử upload")],
            EmptyDictionary, TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Acme dùng [en]Scan source code Jira now [vi]rồi [en]deploy", labels[1].TaggedText);
        Assert.Equal(
            [("Acme", "Acme", "proper_noun"), ("Scan", "quét", "semantic_equivalent"),
             ("source code", "mã nguồn", "semantic_equivalent"), ("Jira", "Jira", "proper_noun")],
            labels[1].Alignment.Select(pair => (pair.Source, pair.Target, pair.Relation)));
        Assert.Empty(labels[2].Alignment);
        Assert.Equal("[vi]Thử [en]upload", labels[2].TaggedText);
    }

    [Fact]
    public async Task RetainsDraftOnDisagreementAndIsolatesInvalidSegments()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "initial"
            ? """
              [{"id":1,"labels":["vi","en","en"]},{"id":2,"labels":["en"]},{"id":3,"labels":[]},
               {"id":4,"labels":["vi","en"]},{"id":5,"labels":["en"]}]
              """
            : """
              [{"id":1,"labels":["vi","vi","vi"]},{"id":2,"labels":["en"]},{"id":3,"labels":["en"]},
               {"id":4,"labels":["en"]},{"id":99,"labels":["en"]}]
              """)));
        var labels = await Create(http).SuggestAsync(
            [(1, "Bên ban Anna"), (2, "Hello"), (3, "Upload"), (4, "sao nay"), (5, "World")],
            EmptyDictionary, TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Bên [en]ban Anna", labels[1].TaggedText);
        Assert.True(labels[1].NeedsReview);
        Assert.True(labels[2].NeedsReview); // Both answers omit the English alignment.
        Assert.Equal(LabelingPipeline.CrossCheckOnly, labels[3].Source);
        Assert.Equal("[en]Upload", labels[3].TaggedText);
        Assert.Equal("[vi]sao [en]nay", labels[4].TaggedText);
        Assert.True(labels[4].NeedsReview);
        Assert.Equal(LabelingPipeline.InitialOnly, labels[5].Source);
    }

    [Fact]
    public async Task KeepsCrossCheckCorrectionWhenInitialModelReturnsNoDraft()
    {
        using var http = new HttpClient(new ModelHandler((model, _, _) => Task.FromResult(model == "initial"
            ? "[]"
            : """
              [{"id":1,"labels":["en","vi","en"],
                "alignment":[{"source":"scan","target":"quét","relation":"semantic_equivalent"}]}]
              """)));
        var labels = await Create(http).SuggestAsync(
            [(1, "Thử Upload scan")], EmptyDictionary, TestContext.Current.CancellationToken);

        var suggestion = labels[1];
        Assert.Equal("[vi]Thử Upload [en]scan", suggestion.TaggedText);
        Assert.Equal(LabelingPipeline.CrossCheckOnly, suggestion.Source);
        Assert.True(suggestion.NeedsReview);
        Assert.Equal("quét", Assert.Single(suggestion.Alignment).Target);
    }

    [Fact]
    public async Task CrossChecksCompleteRulesWithoutAnInitialRequestAndReusesSavedAlignments()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            requests.Add(model);
            if (model == "cross")
                Assert.Equal([1, 2, 3, 4], batch.EnumerateArray().Select(item => item.GetProperty("id").GetInt32()));
            else
                Assert.Equal([3, 4], batch.EnumerateArray().Select(item => item.GetProperty("id").GetInt32()));
            return Task.FromResult("""
                [{"id":1,"labels":["vi","vi","vi"]},{"id":2,"labels":["vi","en"],"alignment":[{"source":"scan","target":"quét"}]},
                 {"id":3,"labels":["vi","en"],"alignment":[{"source":"scan","target":"quét"}]},{"id":4,"labels":["vi","vi"]}]
                """);
        }));
        var learned = new Dictionary<string, LearnedWordRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["ko"] = LearnedWordRole.Vietnamese,
            ["scan"] = LearnedWordRole.English,
            ["jira"] = LearnedWordRole.Name
        };
        var draft = new LabelingPipeline.SavedDraft("[vi]Thử [en]scan",
            [new() { Source = "scan", Target = "quét", Relation = "semantic_equivalent" }]);

        var labels = await Create(http).SuggestAsync(
            [(1, "Mình KO rảnh."), (2, "Thử scan"), (3, "Thử scan"), (4, "Thử Jira")],
            learned, TestContext.Current.CancellationToken,
            savedDrafts: new Dictionary<int, LabelingPipeline.SavedDraft> { [2] = draft });

        Assert.Equal(["initial", "cross"], requests);
        Assert.Equal("[vi]Mình KO rảnh", labels[1].TaggedText);
        Assert.Equal("quét", Assert.Single(labels[2].Alignment).Target);
        Assert.All(new[] { labels[1], labels[2] }, label =>
        {
            Assert.Equal(LabelingPipeline.RulesComplete, label.Source);
            Assert.False(label.NeedsReview);
        });
        Assert.Equal(LabelingPipeline.Verified, labels[3].Source);
        Assert.Equal(LabelingPipeline.Verified, labels[4].Source);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"id":1,"labels":["vi","en","vi"]}]""")]
    public async Task FlagsCompleteRulesWhenCrossCheckDoesNotConfirmThem(string answer)
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, _, _) =>
        {
            calls.Add(model);
            return Task.FromResult(model == "cross" ? answer : "[]");
        }));
        var learned = new Dictionary<string, LearnedWordRole> { ["ko"] = LearnedWordRole.Vietnamese };
        var labels = await Create(http).SuggestAsync([(1, "Mình ko rảnh")], learned,
            TestContext.Current.CancellationToken);

        Assert.Equal(answer == "[]" ? new[] { "cross" } : ["cross", "initial"], calls);
        Assert.Equal("[vi]Mình ko rảnh", labels[1].TaggedText);
        Assert.Equal(LabelingPipeline.RulesUnchecked, labels[1].Source);
        Assert.True(labels[1].NeedsReview);
    }

    [Fact]
    public async Task RedoesOnlyDisputedSegmentsAndOverridesOnlyDisputedLearnedPositions()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, batch, _) =>
        {
            calls.Add(model);
            if (model == "cross")
                return Task.FromResult("""
                    [{"id":1,"labels":["vi","en","vi"]},{"id":2,"labels":["vi","vi"]}]
                    """);
            var disputed = Assert.Single(batch.EnumerateArray());
            Assert.Equal(1, disputed.GetProperty("id").GetInt32());
            Assert.Equal("vi", disputed.GetProperty("proposedLabels")[1].GetString());
            Assert.Equal("en", disputed.GetProperty("crossCheckLabels")[1].GetString());
            return Task.FromResult("""
                [{"id":1,"labels":["vi","en","en"],
                  "alignment":[{"source":"ship","target":"giao","relation":"semantic_equivalent"}]}]
                """);
        }));
        var learned = new Dictionary<string, LearnedWordRole> { ["ship"] = LearnedWordRole.Vietnamese };
        var labels = await Create(http).SuggestAsync([(1, "Mình ship ship"), (2, "Mình ship")], learned,
            TestContext.Current.CancellationToken);

        Assert.Equal(["cross", "initial", "cross"], calls);
        Assert.Equal("[vi]Mình [en]ship [vi]ship", labels[1].TaggedText);
        Assert.Equal("giao", Assert.Single(labels[1].Alignment).Target);
        Assert.Equal(LabelingPipeline.Revised, labels[1].Source);
        Assert.Equal("crossCheck", labels[1].PendingStage);
        Assert.True(labels[1].NeedsReview);
        Assert.Equal(LabelingPipeline.RulesComplete, labels[2].Source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FallsBackWhenModelIsUnavailable(bool timeout)
    {
        using var http = new HttpClient(new ModelHandler(async (_, _, ct) =>
        {
            Assert.True(timeout);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return "";
        }));
        var pipeline = Create(http, useInitial: timeout, useCross: false);
        var labels = await pipeline.SuggestAsync(
            [(1, "Y te, sao xyz"), (2, "123 WiFi"), (3, "Y tế dùng machine, learning."),
             (4, "toi hoc machine learning hom nay")],
            EmptyDictionary, TestContext.Current.CancellationToken);

        Assert.Equal("[vi]Y te sao xyz", labels[1].TaggedText);
        Assert.Equal("[vi]123 WiFi", labels[2].TaggedText);
        Assert.Equal("[vi]Y tế dùng [en]machine learning", labels[3].TaggedText);
        Assert.Equal("[vi]toi hoc [en]machine learning [vi]hom nay", labels[4].TaggedText);
        Assert.All(labels.Values, label =>
        {
            Assert.Equal(LabelingPipeline.Fallback, label.Source);
            Assert.True(label.NeedsReview);
        });
    }

    [Fact]
    public async Task ModelBudgetPreservesDraftAndFallsBackForLaterBatches()
    {
        using var modelBudget = new CancellationTokenSource();
        var calls = new List<string>();
        using var http = new HttpClient(new ModelHandler((model, _, ct) =>
        {
            calls.Add(model);
            if (model == "initial") return Task.FromResult("""[{"id":1,"labels":["en"]}]""");
            modelBudget.Cancel();
            return Task.FromCanceled<string>(ct);
        }));
        var labels = await Create(http).SuggestAsync(
            Enumerable.Range(1, 17).Select(id => (id, "Hello")),
            EmptyDictionary, TestContext.Current.CancellationToken,
            modelBudget.Token);

        Assert.Equal(["initial", "cross"], calls);
        Assert.Equal(LabelingPipeline.InitialOnly, labels[1].Source);
        Assert.Equal(LabelingPipeline.Fallback, labels[17].Source);
    }

    [Fact]
    public async Task LongTranscriptDoesNotTakeShortNeighboursDownOrLoseTokenPositions()
    {
        var ct = TestContext.Current.CancellationToken;
        var text = string.Join(' ', Enumerable.Repeat("hôm", 1274).Append("email"));
        var calls = new List<int>();
        using var http = new HttpClient(new ModelHandler((_, batch, _) =>
        {
            var row = Assert.Single(batch.EnumerateArray());
            var id = row.GetProperty("id").GetInt32();
            calls.Add(id);
            if (id == 18)
            {
                Assert.Equal("1274:email", row.GetProperty("tokens")[1274].GetString());
                return Task.FromResult("""[{"id":18,"english":[1274],"alignment":[{"source":"email","target":"thư","relation":"semantic_equivalent"}]}]""");
            }
            return Task.FromResult(JsonSerializer.Serialize(new[] { new { id, labels = new[] { "vi" } } }));
        }));
        var result = await Create(http).SuggestAsync([(17, "xin"), (18, text), (19, "xin")], EmptyDictionary, ct);
        Assert.Equal([17, 17, 18, 18, 19, 19], calls);
        Assert.Equal("[vi]" + text.Replace("email", "[en]email"), result[18].TaggedText);
        Assert.Equal(LabelingPipeline.Verified, result[18].Source);
        Assert.All(result.Values, row => Assert.Null(row.PendingStage));
    }

    [Theory]
    [InlineData("[1,1]")]
    [InlineData("[-1]")]
    [InlineData("[100]")]
    [InlineData("null")]
    public async Task InvalidEnglishIndicesLeaveOnlyTheInvalidSegmentPending(string indices)
    {
        using var http = new HttpClient(new ModelHandler((_, _, _) =>
            Task.FromResult($$"""[{"id":1,"english":{{indices}}},{"id":2,"english":[]}]""")));
        var text = string.Join(' ', Enumerable.Repeat("hello", 100));
        var result = await Create(http).SuggestAsync([(1, text), (2, "xin")], EmptyDictionary,
            TestContext.Current.CancellationToken);
        Assert.Equal("initial", result[1].PendingStage);
        Assert.Equal("[vi]xin", result[2].TaggedText);
        Assert.Null(result[2].PendingStage);
    }

    [Fact]
    public void CanonicalizesLegacyPunctuationSpansAndRepeatedTags()
    {
        Assert.Equal("[vi]Mình [en]machine learning [vi]đây",
            LabelingPipeline.Canonicalize("[vi]Mình [en]machine[vi], [en]learning [vi]đây!"));
        Assert.Equal("one two", LabelingPipeline.Normalize("one\U00010100two"));
    }

    private static LabelingPipeline Create(HttpClient http, bool useInitial = true, bool useCross = true, bool backup = false)
    {
        var cross = new Mock<IOptionsMonitor<LlmOptions>>();
        cross.Setup(options => options.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions
        {
            Endpoint = useCross ? "https://cross.example/v1" : "", Model = "cross",
            Fallbacks = backup ? [new() { Name = "backup", Endpoint = "https://other.example/v1", Model = "other" }] : []
        });
        var transport = new LlmTransport(http, TimeProvider.System, NullLogger<LlmTransport>.Instance);
        return new LabelingPipeline(transport, new LlmConfigStore(Options.Create(new LlmOptions
        {
            Endpoint = useInitial ? "https://initial.example/v1" : "", Model = "initial", TimeoutSeconds = 1
        }), cross.Object), NullLogger<LabelingPipeline>.Instance);
    }

    private sealed class ModelHandler(Func<string, JsonElement, CancellationToken, Task<string>> respond)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = payload.RootElement;
            using var batch = JsonDocument.Parse(root.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var content = await respond(root.GetProperty("model").GetString()!, batch.RootElement, ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } })
            };
        }
    }
}
