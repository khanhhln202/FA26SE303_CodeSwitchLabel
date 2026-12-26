namespace CodeSwitchLabel.Services.Common;

/// <summary>Ngày làm việc của hệ thống theo giờ Việt Nam (UTC+7).</summary>
public static class VietnamTime
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(7);

    public static DateTimeOffset StartOfDay(DateOnly day) =>
        new(day.ToDateTime(TimeOnly.MinValue), Offset);

    public static DateOnly Today(DateTimeOffset utcNow) =>
        DateOnly.FromDateTime(utcNow.ToOffset(Offset).DateTime);
}
