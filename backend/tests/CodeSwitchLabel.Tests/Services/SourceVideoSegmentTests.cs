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
    public void BuildSegments_SortsValidTimestampedSegments()
    {
        var segments = SourceVideoService.BuildSegments(
            new AsrTranscript("hello world", "whisper",
            [
                new AsrSegment(2, 3, "world"),
                new AsrSegment(0, 1, "hello")
            ]),
            duration: 4);

        Assert.Equal(["hello world"], segments.Select(s => s.Text));
        Assert.Equal([1], segments.Select(s => s.Position));
    }

    [Fact]
    public void BuildSegments_ClosesAtSentenceEndAfterFifteenSeconds()
    {
        var segments = SourceVideoService.BuildSegments(
            new AsrTranscript("first. second.", "whisper",
            [
                new AsrSegment(0, 8, "first."),
                new AsrSegment(8, 17, "second.")
            ]),
            duration: 20);

        Assert.Equal(["first. second."], segments.Select(s => s.Text));
        Assert.Equal(17m, segments[0].EndSec);
    }

    [Fact]
    public void BuildSegments_AllowsOverTwentySecondsToFinishSentence()
    {
        var segments = SourceVideoService.BuildSegments(
            new AsrTranscript("first. second still going.", "whisper",
            [
                new AsrSegment(0, 16, "first."),
                new AsrSegment(16, 27, "second still"),
                new AsrSegment(27, 42, "going.")
            ]),
            duration: 45);

        Assert.Equal(["first.", "second still going."], segments.Select(s => s.Text));
        Assert.Equal(42m, segments[1].EndSec);
    }

}
