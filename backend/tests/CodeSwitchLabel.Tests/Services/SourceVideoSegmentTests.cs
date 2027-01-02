using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class SourceVideoSegmentTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingOrUnusableWordTimesPreserveAllCueText(bool missing)
    {
        var words = new List<AsrWord> { new(0, 2, "Hello.") };
        if (!missing) words.Add(new(6, 7, "Chào."));
        var result = TranscriptSegmenter.BuildSegments(new AsrTranscript("Hello. Chào.", "test",
            [new(0, 2, "Hello."), new(3, 5, "Chào.")], words), 5);
        Assert.Equal(["Hello.", "Chào."], result.Select(s => s.Text));
        Assert.Equal(3m, result[1].StartSec);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LongSilenceSplitsUnpunctuatedSpeech(bool timed)
    {
        var result = TranscriptSegmenter.BuildSegments(new AsrTranscript("Hello Chào", "test",
            [new(0, 0.4m, "Hello"), new(12, 12.4m, "Chào")],
            timed ? [new(0, 0.4m, "Hello"), new(12, 12.4m, "Chào")] : null), 13);
        Assert.Equal(["Hello", "Chào"], result.Select(s => s.Text));
        Assert.Equal(0.4m, result[0].EndSec);
        Assert.Equal(12m, result[1].StartSec);
    }

    [Fact]
    public void FinalSegmentCountMustFitReviewLimit()
    {
        var cues = Enumerable.Range(0, 5001).Select(i => new AsrSegment(i, i + 1, "Hello.")).ToList();
        var ex = Assert.Throws<UnprocessableException>(() =>
            TranscriptSegmenter.BuildSegments(new AsrTranscript("", "test", cues), 5001));
        Assert.Equal("source_segments_too_many", ex.Code);
        cues.RemoveAt(5000);
        Assert.Equal(5000, TranscriptSegmenter.BuildSegments(new AsrTranscript("", "test", cues), 5000).Count);
    }

    [Fact]
    public void ShortFragmentsStaySeparateAcrossSilenceAndKeepTheirPositions()
    {
        var segments = TranscriptSegmenter.BuildSegments(new AsrTranscript("", "test",
            [new(0, 0.4m, "Hello!"), new(1, 1.4m, "Chào!")]), 1.4m);
        Assert.Equal([1, 2], segments.Select(s => s.Position));
        Assert.Equal(["Hello!", "Chào!"], segments.Select(s => s.Text));
        Assert.Equal(0.4m, segments[0].EndSec);
        Assert.Equal(1m, segments[1].StartSec);
    }

    [Theory]
    [InlineData(328, true)]
    [InlineData(295, false)]
    public void LongSpeech_KeepsAllWordsAndBoundsEverySegment(int seconds, bool timed)
    {
        var words = Enumerable.Range(0, seconds)
            .Select(i => new AsrWord(i, i + 1, $"word{i}")).ToList();
        var text = string.Join(" ", words.Select(w => w.Text));
        var segments = TranscriptSegmenter.BuildSegments(new AsrTranscript(text, "test",
            [new(0, seconds, text)], timed ? words : null), seconds);
        Assert.Equal(text, string.Join(" ", segments.Select(s => s.Text)));
        Assert.Equal(seconds, segments[^1].EndSec);
        decimal cursor = 0;
        foreach (var segment in segments)
        {
            Assert.Equal(cursor, segment.StartSec);
            Assert.InRange(segment.EndSec - cursor, 1m, 15m);
            cursor = segment.EndSec;
        }
    }

    [Fact]
    public void TimedSpeech_PrefersCommaAndPauseAndJoinsTinyTail()
    {
        var result = TranscriptSegmenter.BuildSegments(new AsrTranscript("", "test",
            [new(0, 24, "one, two three. Yes.")],
            [new(0, 10, "one,"), new(10, 20, "two"), new(21, 23, "three."), new(23, 23.2m, "Yes.")]), 24);
        Assert.Equal(["one,", "two", "three. Yes."], result.Select(s => s.Text));
        Assert.Equal([0m, 10m, 21m], result.Select(s => s.StartSec));
        Assert.Equal([1, 2, 3], result.Select(s => s.Position));
    }

    [Theory]
    [InlineData(1200, 2)]
    [InlineData(1327, 3)]
    public async Task LongVideo_UsesSequentialWindowsAndAbsoluteTimes(int duration, int count)
    {
        var audio = new Mock<IAudioProcessor>(MockBehavior.Strict);
        var asr = new Mock<ITimedAsrClient>(MockBehavior.Strict);
        var path = Path.Combine("job", "audio.wav");
        var clip = Path.Combine("job", "recognition.wav");
        int calls = 0;
        audio.Setup(a => a.CutAsync(path, clip, It.IsAny<decimal>(), It.IsAny<decimal>(), TestContext.Current.CancellationToken))
            .Callback<string, string, decimal, decimal, CancellationToken>((_, _, start, end, _) =>
            {
                Assert.Equal(calls * 600m, start);
                Assert.Equal(Math.Min(start + 600, duration), end);
            }).Returns(Task.CompletedTask);
        asr.Setup(a => a.TranscribeFileAsync(clip, TestContext.Current.CancellationToken)).ReturnsAsync(() =>
        {
            calls++;
            return new AsrTranscript("Hello.", "test", [new(0, 601, "Hello.")], [new(1, 2, "Hello.")]);
        });

        var result = await SourceVideoService.TranscribeSourceAsync(audio.Object, asr.Object,
            path, duration, 900, TestContext.Current.CancellationToken);
        Assert.Equal(count, calls);
        Assert.Equal(duration, result.Segments[^1].EndSec);
        Assert.Equal(600, result.Segments[0].EndSec);
        Assert.Equal(601, result.Words![1].StartSec);
        Assert.Equal(string.Join(" ", Enumerable.Repeat("Hello.", count)), result.Text);
        Assert.NotEmpty(TranscriptSegmenter.BuildSegments(result, duration));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task TatCuaSo_VideoDaiVanDiTronMotLuot(int windowSeconds)
    {
        // Cắt làm bộ nhận dạng mất ngữ cảnh của câu bắc qua mép cửa sổ, nên khi ASR chạy
        // trên dịch vụ ngoài thì không cần cắt. Đặt 0 phải gửi trọn cả video 22 phút trong
        // MỘT lượt — đây chính là video dài nhất đang có trong kho (1326 giây).
        var audio = new Mock<IAudioProcessor>(MockBehavior.Strict);
        var asr = new Mock<ITimedAsrClient>(MockBehavior.Strict);
        var path = Path.Combine("job", "audio.wav");
        var mp3 = Path.Combine("job", "recognition.mp3");

        audio.Setup(a => a.ConvertToMp3Async(path, mp3, TestContext.Current.CancellationToken, 900))
            .Returns(Task.CompletedTask);
        asr.Setup(a => a.TranscribeFileAsync(mp3, TestContext.Current.CancellationToken))
            .ReturnsAsync(new AsrTranscript("Trọn một lượt.", "test",
                [new(0, 1326, "Trọn một lượt.")], [new(0, 1326, "Trọn một lượt.")]));

        var result = await SourceVideoService.TranscribeSourceAsync(audio.Object, asr.Object,
            path, 1326, 900, TestContext.Current.CancellationToken, windowSeconds);

        Assert.Equal("Trọn một lượt.", result.Text);
        Assert.Equal(1326, result.Segments[^1].EndSec);
        asr.Verify(a => a.TranscribeFileAsync(mp3, TestContext.Current.CancellationToken), Times.Once);

        // MockBehavior.Strict nên CutAsync chưa khai báo: code mà còn cắt là hỏng ngay ở trên.
        audio.Verify(a => a.CutAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<decimal>(),
            It.IsAny<decimal>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SilentWindow_PreservesOffsetAndMissingWordsUseSegments()
    {
        var asr = new Mock<ITimedAsrClient>();
        asr.SetupSequence(a => a.TranscribeFileAsync(It.IsAny<string>(), TestContext.Current.CancellationToken))
            .ReturnsAsync(new AsrTranscript("First.", "test", [new(0, 2, "First.")], [new(0, 2, "First.")]))
            .ReturnsAsync(new AsrTranscript("", "test", []))
            .ReturnsAsync(new AsrTranscript("Last.", "test", [new(1, 3, "Last.")]));
        var result = await SourceVideoService.TranscribeSourceAsync(Mock.Of<IAudioProcessor>(),
            asr.Object, "audio.wav", 245, 900, TestContext.Current.CancellationToken, windowSeconds: 120);
        Assert.Null(result.Words);
        Assert.Equal("First. Last.", result.Text);
        Assert.Equal(241, result.Segments[^1].StartSec);
    }

    [Fact]
    public void BuildSegments_RejectsTimestampsOutsideVideoDuration()
    {
        var exception = Assert.Throws<UnprocessableException>(() =>
            TranscriptSegmenter.BuildSegments(
                new AsrTranscript("hello", "whisper", [new AsrSegment(3, 4, "hello")]),
                duration: 2));

        Assert.Equal("source_timestamp_invalid", exception.Code);
    }

    [Fact]
    public void BuildSegments_RejectsOverlappingAsrSegments()
    {
        var exception = Assert.Throws<UnprocessableException>(() =>
            TranscriptSegmenter.BuildSegments(
                new AsrTranscript(
                    "hello world",
                    "whisper",
                    [new AsrSegment(0, 2, "hello"), new AsrSegment(1, 3, "world")]),
                duration: 4));

        Assert.Equal("source_segments_overlap", exception.Code);
    }

    [Fact]
    public void BuildSegments_RejectsTranscriptWithoutTimedSegments()
    {
        var exception = Assert.Throws<UnprocessableException>(() =>
            TranscriptSegmenter.BuildSegments(
                new AsrTranscript("hello world", "whisper", []),
                duration: 4));

        Assert.Equal("source_timed_transcript_missing", exception.Code);
    }

    [Fact]
    public void BuildSegments_WithoutWords_JoinsSentenceAcrossCues()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("I think we should go now.", "whisper",
            [
                new AsrSegment(2, 4, "go now."),
                new AsrSegment(0, 2, "I think we should")
            ]),
            duration: 5);

        var segment = Assert.Single(segments);
        Assert.Equal("I think we should go now.", segment.Text);
        Assert.Equal(0m, segment.StartSec);
        Assert.Equal(4m, segment.EndSec);
    }

    [Fact]
    public void BuildSegments_WithoutWords_CapsCueGroupAtFifteenSeconds()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("first second", "whisper",
            [
                new AsrSegment(0, 15, "first"),
                new AsrSegment(15, 20, "second")
            ]),
            duration: 21);

        Assert.Equal(["first", "second"], segments.Select(s => s.Text));
    }

    [Fact]
    public void BuildSegments_SplitsOneCueAtWordTimestamps()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("first. second still going.", "whisper",
            [new AsrSegment(0, 5, "first. second still going.")],
            [
                new AsrWord(0, 1, "first."),
                new AsrWord(1, 2, "second"),
                new AsrWord(2, 3, "still"),
                new AsrWord(3, 5, "going.")
            ]),
            duration: 6);

        Assert.Equal(["first.", "second still going."], segments.Select(s => s.Text));
        Assert.Equal([0m, 1m], segments.Select(s => s.StartSec));
        Assert.Equal([1m, 5m], segments.Select(s => s.EndSec));
    }

    [Fact]
    public void BuildSegments_PunctuationOnlyDifferenceStillUsesWordTimestamps()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("first second still going", "whisper",
            [new AsrSegment(0, 10, "first second still going")],
            [
                new AsrWord(0, 1, "first."),
                new AsrWord(2, 3, "second"),
                new AsrWord(3, 4, "still"),
                new AsrWord(4, 6, "going.")
            ]),
            duration: 11);

        Assert.Equal(["first.", "second still going."], segments.Select(s => s.Text));
        Assert.Equal([0m, 2m], segments.Select(s => s.StartSec));
        Assert.Equal([1m, 6m], segments.Select(s => s.EndSec));
    }

    [Fact]
    public void BuildSegments_SentenceCanSpanAsrSegments()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("first. second still going.", "whisper",
            [
                new AsrSegment(0, 2, "first."),
                new AsrSegment(2, 4, "second still"),
                new AsrSegment(4, 6, "going.")
            ],
            [
                new AsrWord(0, 2, "first."),
                new AsrWord(2, 4, "second"),
                new AsrWord(4, 4.5m, "still"),
                new AsrWord(4.5m, 6, "going.")
            ]),
            duration: 7);

        Assert.Equal(["first.", "second still going."], segments.Select(s => s.Text));
        Assert.Equal(2m, segments[1].StartSec);
        Assert.Equal(6m, segments[1].EndSec);
    }

    [Fact]
    public void BuildSegments_KeepsAbbreviationInSameSentence()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("Mr. Smith left.", "whisper",
            [new AsrSegment(0, 3, "Mr. Smith left.")],
            [
                new AsrWord(0, 1, "Mr."),
                new AsrWord(1, 2, "Smith"),
                new AsrWord(2, 3, "left.")
            ]),
            duration: 4);

        Assert.Equal(["Mr. Smith left."], segments.Select(s => s.Text));
    }

    [Fact]
    public void BuildSegments_ClosingQuoteStaysWithSentence()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("“Hello.”", "whisper",
            [new AsrSegment(0, 1, "“Hello.”")],
            [new AsrWord(0, 1, "“Hello.”")]),
            duration: 2);

        Assert.Equal(["“Hello.”"], segments.Select(s => s.Text));
    }

    [Fact]
    public void BuildSegments_WithoutWords_SplitsCueTextBySentence()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("first. second.", "whisper",
            [new AsrSegment(0, 17, "first. second.")]),
            duration: 20);

        Assert.Equal(["first.", "second."], segments.Select(s => s.Text));
        Assert.Equal(0m, segments[0].StartSec);
        Assert.Equal(17m, segments[1].EndSec);
        Assert.True(segments[1].StartSec >= segments[0].EndSec);
    }

    [Fact]
    public void BuildSegments_WithoutWords_MergesAbbreviationAcrossSentences()
    {
        var segments = TranscriptSegmenter.BuildSegments(
            new AsrTranscript("Mr. Smith left. Bye.", "whisper",
            [new AsrSegment(0, 5, "Mr. Smith left. Bye.")]),
            duration: 6);

        Assert.Equal(["Mr. Smith left.", "Bye."], segments.Select(s => s.Text));
    }

    [Fact]
    public void SourceSegmentDto_SupportsAlignmentItems()
    {
        var dto = new CodeSwitchLabel.Services.Dtos.CombinedSourceSegmentInput
        {
            Position = 1,
            StartSec = 0m,
            EndSec = 2m,
            Text = "Tôi build app.",
            TaggedText = "[vi]Tôi [en]build [vi]app.",
            Alignment =
            [
                new CodeSwitchLabel.Services.Dtos.AlignmentItem
                {
                    Source = "build",
                    SourceLang = "en",
                    Target = "xây dựng",
                    TargetLang = "vi",
                    Relation = "semantic_equivalent"
                }
            ]
        };

        var item = Assert.Single(dto.Alignment!);
        Assert.Equal("build", item.Source);
        Assert.Equal("xây dựng", item.Target);
    }
}
