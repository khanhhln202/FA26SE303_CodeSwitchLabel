using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.WorkTasks;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class MeetingRegressionTests
{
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

    [Fact]
    public async Task MissingWordTimestampPreservesOriginalCueAndWindowEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        var asr = new Mock<ITimedAsrClient>();
        asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript("keep this replay", "mock",
                [new(109, 120, "keep this replay")], [new(109, 110, "keep"), new(115, 119, "replay")]))
            .ReturnsAsync(new AsrTranscript("end", "mock", [new(0, 4, "end")], [new(0, 4, "end")]));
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
