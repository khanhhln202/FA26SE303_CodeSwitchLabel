using CodeSwitchLabel.Services.Common;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class VietnamTimeTests
{
    [Fact]
    public void Today_UtcMorningBeforeVietnamMidnight_UsesPreviousUtcDate()
    {
        var utcNow = new DateTimeOffset(2026, 12, 31, 20, 30, 0, TimeSpan.Zero);

        Assert.Equal(new DateOnly(2027, 1, 1), VietnamTime.Today(utcNow));
    }

    [Fact]
    public void Today_UtcEveningBeforeVietnamMidnight_UsesVietnamDate()
    {
        var utcNow = new DateTimeOffset(2026, 12, 31, 12, 30, 0, TimeSpan.Zero);

        Assert.Equal(new DateOnly(2026, 12, 31), VietnamTime.Today(utcNow));
    }
}
