using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.WorkTasks;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class MeetingRegressionTests
{
    [Fact]
    public void HumanQuotasAndProgress()
    {
        Assert.Equal([1000, 1000], TaskService.ReviewShares(1000, 2, 2));
        Assert.Equal([667, 667, 666], TaskService.ReviewShares(1000, 3, 2));
        Assert.Equal([500, 500, 500, 500], TaskService.ReviewShares(1000, 4, 2));
        Assert.Equal([1, 1, 0], TaskService.ReviewShares(1, 3, 2));
        Assert.Equal([8, 8, 7, 7], TaskService.ReviewShares(10, 4, 3));
        var idle = new AssignmentQuotaRequest { UserId = 3, TargetQty = 0 };
        Validator.ValidateObject(idle, new ValidationContext(idle), validateAllProperties: true);
        Assert.Equal(150, TaskStateMachine.ReviewerPercent(300, 200));
        Assert.Equal(0, TaskStateMachine.ReviewerPercent(1, 0));
        Assert.Equal(100, TaskStateMachine.Percent(300, 200));
    }

    [Theory]
    [InlineData("we need coffee", "coffee today", "we need coffee today", "we need coffee today")]
    [InlineData("it is very", "very good", "it is very very good", "it is very very good")]
    [InlineData("we need", "today please", "we need coffee today please", "we need coffee today please")]
    [InlineData("we need", "today please", "unrelated words", "we need today please")]
    [InlineData("we need", "today please", null, "we need today please")]
    public async Task DifficultCutUsesOneBoundedRetry(string left, string right, string? retry, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var asr = new Mock<ITimedAsrClient>();
        var calls = asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript(left, "mock", [new(115, 120, left)]))
            .ReturnsAsync(new AsrTranscript(right, "mock", [new(0, 6, right)]));
        if (retry == null) calls.ThrowsAsync(new IOException());
        else calls.ReturnsAsync(new AsrTranscript(retry, "mock", [new(0, 11, retry)]));
        var result = await SourceVideoService.TranscribeSourceAsync(Mock.Of<IAudioProcessor>(), asr.Object,
            "sample.wav", 130, 900, ct, 120);
        Assert.Equal(expected, result.Text);
        Assert.Equal(retry != expected, result.UncertainCuts.Count > 0);
        Assert.Equal(115, result.Segments[0].StartSec);
        Assert.Equal(126, result.Segments[^1].EndSec);
        asr.Verify(a => a.TranscribeFileAsync(It.IsAny<string>(), ct), Times.Exactly(3));
    }

    [Fact]
    public void ApprovalRequiresEveryDistinctTranslation()
    {
        const string tagged = "[en]scan [vi]rồi [en]scan file";
        List<AlignmentItem> draft = [new() { Source = "scan", Target = "quét" }, new() { Source = "file" }];
        Assert.Equal(3, ScriptPairRules.BuildWords(draft, tagged, true).Count);
        Assert.Contains("file", Assert.Throws<UnprocessableException>(() =>
            ScriptPairRules.RequireTranslations(tagged, draft, "script")).Message);
        draft[1] = draft[1] with { Target = "tệp" };
        ScriptPairRules.RequireTranslations(tagged, draft, "script");
        Assert.Throws<UnprocessableException>(() => ScriptPairRules.RequireTranslations("[en]scan file",
            [new() { Source = "scan file", Target = "quét" }], "video"));
        Assert.Throws<UnprocessableException>(() => ScriptPairRules.RequireTranslations("[en]scan",
            [new() { Source = "scan", Relation = "improper" }], "video"));
        ScriptPairRules.RequireTranslations("[en]Hanoi", [new() { Source = "Hanoi", Relation = "proper_noun" }], "script");
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(1, 4, 0, false)]
    [InlineData(2, 12, 10, true)]
    [InlineData(10, 0, 0, false)]
    public void JoiningTimeExcludesEarlierWork(int own, int a, int b, bool flagged)
    {
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset[] Events(int n) => [now.AddDays(-1), .. Enumerable.Repeat(now, n)];
        var stats = Participation.Measure(new() { [1] = Events(own), [2] = Events(a), [3] = Events(b) }, 1, now);
        Assert.Equal(own, stats.Count);
        Assert.Equal(0.2m * (a + b + own), stats.Minimum);
        Assert.Equal(flagged, stats.Count < stats.Minimum);
    }

    [Fact]
    public void LabelsKeepFirstTranslationAndResetPerSentence()
    {
        AlignmentItem first = new() { Source = "coffee", Target = "coffee one" };
        var original = new[] { first, first with { Source = "COFFEE", Target = "second" }, first with { Source = "shop" } };
        var result = SourceVideoService.UniqueLabels(original)!;
        Assert.Equal(2, result.Count);
        Assert.Same(first, result[0]);
        Assert.Equal(3, original.Length);
        Assert.Single(SourceVideoService.UniqueLabels([first])!);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void OnlyOneRecoveryProbeCanRun()
    {
        var clock = new Clock();
        var gate = new AsrCooldown(clock);
        gate.Pause(TimeSpan.FromSeconds(30));
        Assert.Throws<AsrCooldownException>(() => gate.Enter());
        clock.Now = clock.Now.AddSeconds(30);
        using (gate.Enter())
            Assert.Throws<AsrCooldownException>(() => gate.Enter());
        Assert.Null(gate.Enter());
    }

    [Fact]
    public async Task ContinuousSpeechReplaysFromWordBoundary()
    {
        var ct = TestContext.Current.CancellationToken;
        var asr = new Mock<ITimedAsrClient>();
        asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript("keep replay", "mock",
                [new(109, 120, "keep replay")], [new(109, 110, "keep"), new(115, 119, "replay")]))
            .ReturnsAsync(new AsrTranscript("replay end", "mock",
                [new(0, 8, "replay end")], [new(0, 4, "replay"), new(5, 8, "end")]));
        var result = await SourceVideoService.TranscribeSourceAsync(Mock.Of<IAudioProcessor>(), asr.Object,
            "sample.wav", 130, 900, ct, 120);
        Assert.Equal("keep replay end", result.Text);
        Assert.Equal(new decimal[] { 109, 115, 120 }, result.Words!.Select(w => w.StartSec));
    }

    [Theory]
    [InlineData("today", "please scan file today")]
    [InlineData("", "please scan file")]
    public async Task ReplayOmissionRetainsOriginalAndFlagsCut(string replay, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var asr = new Mock<ITimedAsrClient>();
        asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript("please scan file", "mock", [new(115, 120, "please scan file")],
                [new(115, 116, "please"), new(116, 117, "scan"), new(117, 120, "file")]))
            .ReturnsAsync(new AsrTranscript(replay, "mock", replay.Length == 0 ? [] : [new(0, 2, replay)]));
        var result = await SourceVideoService.TranscribeSourceAsync(Mock.Of<IAudioProcessor>(), asr.Object,
            "sample.wav", 130, 900, ct, 120);
        Assert.Equal(expected, result.Text);
        Assert.Equal(expected, string.Join(" ", result.Segments.Select(s => s.Text)));
        Assert.Equal(117m, Assert.Single(result.UncertainCuts));
        Assert.Null(result.Words);
    }

    [Theory]
    [InlineData("scan today")]
    [InlineData("file today")]
    public async Task SentenceReplayRestoresOnlyMissingWords(string replay)
    {
        var ct = TestContext.Current.CancellationToken;
        var asr = new Mock<ITimedAsrClient>();
        asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript("Start. scan file", "mock",
                [new(110, 115, "Start."), new(117, 120, "scan file")]))
            .ReturnsAsync(new AsrTranscript(replay, "mock", [new(1, 6, replay)]));
        var result = await SourceVideoService.TranscribeSourceAsync(Mock.Of<IAudioProcessor>(), asr.Object,
            "sample.wav", 130, 900, ct, 120);
        Assert.Equal("Start. scan file today", result.Text);
        Assert.Equal(116m, Assert.Single(result.UncertainCuts));
    }

    [Fact]
    public async Task MissingWordTimestampPreservesOriginalCueAndWindowEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        var asr = new Mock<ITimedAsrClient>();
        asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript("keep this replay", "mock",
                [new(109, 120, "keep this replay")], [new(109, 110, "keep"), new(115, 119, "replay")]))
            .ReturnsAsync(new AsrTranscript("end", "mock", [new(0, 4, "end")], [new(0, 4, "end")]))
            .ReturnsAsync(new AsrTranscript("uncertain", "mock", []));
        var result = await SourceVideoService.TranscribeSourceAsync(Mock.Of<IAudioProcessor>(), asr.Object,
            "sample.wav", 130, 900, ct, 120);
        Assert.Equal("keep this replay end", result.Text);
        Assert.Equal("keep this replay", result.Segments[0].Text);
        Assert.Equal(120, result.Segments[1].StartSec);
        Assert.Null(result.Words);
    }

    [Fact]
    public async Task SentenceSpanningBoundaryIsDecodedOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var audio = new Mock<IAudioProcessor>();
        var asr = new Mock<ITimedAsrClient>();
        asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript("Start. coffee", "mock",
                [new(0, 116, "Start."), new(118, 120, "coffee")],
                [new(0, 1, "Start."), new(118, 119, "coffee")]))
            .ReturnsAsync(new AsrTranscript("coffee coffee.", "mock",
                [new(1, 5, "coffee coffee.")], [new(1, 2, "coffee"), new(4, 5, "coffee.")]));
        var result = await SourceVideoService.TranscribeSourceAsync(audio.Object, asr.Object,
            "sample.wav", 130, 900, ct, 120);
        Assert.Equal("Start. coffee coffee.", result.Text);
        Assert.Equal(new decimal[] { 0, 118, 121 }, result.Words!.Select(w => w.StartSec));
    }
}
