using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class SourceVideoSegmentTests
{
    [Fact]
    public void BuildSegments_RejectsTimestampsOutsideVideoDuration()
    {
        var exception = Assert.Throws<UnprocessableException>(() =>
            SourceVideoService.BuildSegments(
                new AsrTranscript("hello", "whisper", [new AsrSegment(3, 4, "hello")]),
                duration: 2));

        Assert.Equal("source_timestamp_invalid", exception.Code);
    }

    [Fact]
    public void BuildSegments_RejectsOverlappingAsrSegments()
    {
        var exception = Assert.Throws<UnprocessableException>(() =>
            SourceVideoService.BuildSegments(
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
            SourceVideoService.BuildSegments(
                new AsrTranscript("hello world", "whisper", []),
                duration: 4));

        Assert.Equal("source_timed_transcript_missing", exception.Code);
    }

    [Fact]
    public void BuildSegments_WithoutWords_JoinsSentenceAcrossCues()
    {
        var segments = SourceVideoService.BuildSegments(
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
        var segments = SourceVideoService.BuildSegments(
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
        var segments = SourceVideoService.BuildSegments(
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
    public void BuildSegments_SentenceCanSpanAsrSegments()
    {
        var segments = SourceVideoService.BuildSegments(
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
        var segments = SourceVideoService.BuildSegments(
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
        var segments = SourceVideoService.BuildSegments(
            new AsrTranscript("“Hello.”", "whisper",
            [new AsrSegment(0, 1, "“Hello.”")],
            [new AsrWord(0, 1, "“Hello.”")]),
            duration: 2);

        Assert.Equal(["“Hello.”"], segments.Select(s => s.Text));
    }

    [Fact]
    public void BuildSegments_WithoutWords_SplitsCueTextBySentence()
    {
        var segments = SourceVideoService.BuildSegments(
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
        var segments = SourceVideoService.BuildSegments(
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
