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
    public void BuildSegments_UsesFullVideoWhenAsrHasNoTimedSegments()
    {
        var segments = SourceVideoService.BuildSegments(
            new AsrTranscript("hello world", "whisper", []),
            duration: 4);

        var segment = Assert.Single(segments);
        Assert.Equal(0m, segment.StartSec);
        Assert.Equal(4m, segment.EndSec);
        Assert.Equal("hello world", segment.Text);
    }
}
