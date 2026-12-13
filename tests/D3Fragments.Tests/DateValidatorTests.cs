using D3Fragments.Validations;

namespace D3Fragments.Tests;

public class DateValidatorTests
{
    private sealed class FixedTimeProvider(DateTimeOffset now, TimeZoneInfo? localTimeZone = null) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => localTimeZone ?? TimeZoneInfo.Utc;
    }

    private static readonly FixedTimeProvider Clock = new(new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public void DateOnlyPast_今日より前であることを検証する(int day, bool expected)
    {
        var validator = new DateOnlyValidator("BirthDate").Past(Clock);

        Assert.Equal(expected, validator.Check(new DateOnly(2026, 1, day)).IsSuccess);
    }

    [Fact]
    public void DateTimeOffsetFuture_現在時刻より後であることを検証する()
    {
        var validator = new DateTimeOffsetValidator("ExpiresAt").Future(Clock);

        Assert.True(validator.Check(Clock.GetUtcNow().AddSeconds(1)).IsSuccess);
        Assert.True(validator.Check(Clock.GetUtcNow()).IsFailure);
    }

    private static DateOnly Jan(int day) => new(2026, 1, day);

    private static readonly DateTimeOffset Now = Clock.GetUtcNow();

    [Theory]
    [InlineData(10, false)]
    [InlineData(11, true)]
    public void DateOnlyFuture_今日より後であることを検証する(int day, bool expected)
    {
        Assert.Equal(expected, new DateOnlyValidator("StartDate").Future(Clock).Check(Jan(day)).IsSuccess);
    }

    [Fact]
    public void DateOnlyPastFuture_今日はTimeProviderのローカル時刻の日付で判定する()
    {
        // UTC では 1/10 だが、UTC+9 では 1/11 になる時刻
        var jst = TimeZoneInfo.CreateCustomTimeZone("UTC+9", TimeSpan.FromHours(9), "UTC+9", "UTC+9");
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 1, 10, 20, 0, 0, TimeSpan.Zero), jst);

        Assert.True(new DateOnlyValidator("BirthDate").Past(clock).Check(Jan(10)).IsSuccess);
        Assert.True(new DateOnlyValidator("StartDate").Future(clock).Check(Jan(11)).IsFailure);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void DateOnlyMin_最小日付以降であることを検証する(int day, bool expected)
    {
        Assert.Equal(expected, new DateOnlyValidator("Date").Min(Jan(10)).Check(Jan(day)).IsSuccess);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void DateOnlyMax_最大日付以前であることを検証する(int day, bool expected)
    {
        Assert.Equal(expected, new DateOnlyValidator("Date").Max(Jan(10)).Check(Jan(day)).IsSuccess);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void DateOnlyRange_範囲内であることを検証する(int day, bool expected)
    {
        Assert.Equal(expected, new DateOnlyValidator("Date").Range(Jan(10), Jan(20)).Check(Jan(day)).IsSuccess);
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void DateOnlyMust_述語の結果で検証する(int day, bool expected)
    {
        Assert.Equal(expected, new DateOnlyValidator("Date").Must(x => x.Day % 2 == 0).Check(Jan(day)).IsSuccess);
    }

    [Fact]
    public void DateOnly_必須でnullの場合は失敗し任意項目ならルールをスキップする()
    {
        Assert.True(new DateOnlyValidator("Date").Required().Check(null).IsFailure);
        Assert.True(new DateOnlyValidator("Date").Min(Jan(10)).Check(null).IsSuccess);
    }

    [Fact]
    public void DateOnly_不正な引数は例外になる()
    {
        var validator = new DateOnlyValidator("Date");

        Assert.Throws<ArgumentOutOfRangeException>(() => validator.Range(Jan(20), Jan(10)));
        Assert.Throws<ArgumentNullException>(() => validator.Past(null!));
        Assert.Throws<ArgumentNullException>(() => validator.Future(null!));
        Assert.Throws<ArgumentNullException>(() => validator.Must(null!));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    public void DateTimeOffsetPast_現在時刻より前であることを検証する(int seconds, bool expected)
    {
        Assert.Equal(expected, new DateTimeOffsetValidator("At").Past(Clock).Check(Now.AddSeconds(seconds)).IsSuccess);
    }

    [Fact]
    public void DateTimeOffsetPastFuture_オフセットが異なっても同じ時点として比較する()
    {
        var sameInstant = Now.ToOffset(TimeSpan.FromHours(9));

        Assert.True(new DateTimeOffsetValidator("At").Past(Clock).Check(sameInstant).IsFailure);
        Assert.True(new DateTimeOffsetValidator("At").Future(Clock).Check(sameInstant).IsFailure);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public void DateTimeOffsetMin_最小日時以降であることを検証する(int ticks, bool expected)
    {
        Assert.Equal(expected, new DateTimeOffsetValidator("At").Min(Now).Check(Now.AddTicks(ticks)).IsSuccess);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void DateTimeOffsetMax_最大日時以前であることを検証する(int ticks, bool expected)
    {
        Assert.Equal(expected, new DateTimeOffsetValidator("At").Max(Now).Check(Now.AddTicks(ticks)).IsSuccess);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void DateTimeOffsetRange_範囲内であることを検証する(int ticks, bool expected)
    {
        var validator = new DateTimeOffsetValidator("At").Range(Now, Now.AddTicks(10));

        Assert.Equal(expected, validator.Check(Now.AddTicks(ticks)).IsSuccess);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void DateTimeOffsetMust_述語の結果で検証する(int seconds, bool expected)
    {
        Assert.Equal(expected, new DateTimeOffsetValidator("At").Must(x => x == Now).Check(Now.AddSeconds(seconds)).IsSuccess);
    }

    [Fact]
    public void DateTimeOffset_必須でnullの場合は失敗し任意項目ならルールをスキップする()
    {
        Assert.True(new DateTimeOffsetValidator("At").Required().Check(null).IsFailure);
        Assert.True(new DateTimeOffsetValidator("At").Min(Now).Check(null).IsSuccess);
    }

    [Fact]
    public void DateTimeOffset_不正な引数は例外になる()
    {
        var validator = new DateTimeOffsetValidator("At");

        Assert.Throws<ArgumentOutOfRangeException>(() => validator.Range(Now, Now.AddTicks(-1)));
        Assert.Throws<ArgumentNullException>(() => validator.Past(null!));
        Assert.Throws<ArgumentNullException>(() => validator.Future(null!));
        Assert.Throws<ArgumentNullException>(() => validator.Must(null!));
    }
}
