using D3Fragments.Extensions;

namespace D3Fragments.Tests;

public class TimeProviderExtensionsTests
{
    private sealed class FixedTimeProvider(DateTimeOffset utcNow, TimeZoneInfo localTimeZone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;

        public override TimeZoneInfo LocalTimeZone => localTimeZone;
    }

    [Fact]
    public void GetLocalToday_ローカルタイムゾーンの日付を返す()
    {
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("UTC+9", TimeSpan.FromHours(9), "UTC+9", "UTC+9");
        var provider = new FixedTimeProvider(new DateTimeOffset(2026, 1, 10, 20, 0, 0, TimeSpan.Zero), tokyo);

        Assert.Equal(new DateOnly(2026, 1, 11), provider.GetLocalToday());
    }

    [Fact]
    public void GetLocalToday_nullは例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => ((TimeProvider)null!).GetLocalToday());
    }
}
