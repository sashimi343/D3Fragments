using System.Globalization;

namespace D3Fragments.Tests;

public class AggregateRootTests
{
    private sealed class TestAggregate : AggregateRoot
    {
    }

    private static TestAggregate CreateWithVersion(int version)
    {
        var aggregate = new TestAggregate();
        for (var i = 0; i < version; i++)
        {
            ((IUpdateTrackable)aggregate).MarkUpdated();
        }

        return aggregate;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void EnsureVersion_バージョン番号が一致すれば例外をスローしない(int version)
    {
        var aggregate = CreateWithVersion(version);

        var exception = Record.Exception(() => aggregate.EnsureVersion(version));

        Assert.Null(exception);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void EnsureVersion_バージョン番号が一致しなければConflictOccurredExceptionをスローする(long expectedVersion)
    {
        var aggregate = CreateWithVersion(2);

        // 派生クラスのConcurrencyConflictOccurredExceptionではないことも確認する（Assert.Throwsは型の完全一致で判定する）
        var exception = Assert.Throws<ConflictOccurredException>(() => aggregate.EnsureVersion(expectedVersion));

        Assert.Equal(ErrorType.Conflict, exception.ErrorType);
    }

    [Theory]
    [InlineData("en", "The data has been updated by another process. Reload the data and try again.")]
    [InlineData("ja", "データは他の処理によって更新されています。データを再読み込みしてから再度実行してください。")]
    public void EnsureVersion_例外メッセージは言語に応じて切り替わる(string culture, string expected)
    {
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

            var exception = Assert.Throws<ConflictOccurredException>(() => new TestAggregate().EnsureVersion(1));

            Assert.Equal(expected, exception.Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }
}
