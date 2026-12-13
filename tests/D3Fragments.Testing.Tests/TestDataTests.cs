namespace D3Fragments.Testing.Tests;

public class TestDataTests
{
    [Fact]
    public void Unique_呼び出しごとに異なる値を返す()
    {
        var values = Enumerable.Range(0, 100).Select(_ => TestData.Unique("DEV")).ToList();

        Assert.All(values, x => Assert.StartsWith("DEV-", x, StringComparison.Ordinal));
        Assert.Equal(values.Count, values.Distinct().Count());
    }

    [Fact]
    public void CreateProvider_基準時刻を現在時刻とする()
    {
        Assert.Equal(TestTime.Now, TestTime.CreateProvider().GetUtcNow());
    }
}
