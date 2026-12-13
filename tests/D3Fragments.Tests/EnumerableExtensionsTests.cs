using D3Fragments.Extensions;

namespace D3Fragments.Tests;

public class EnumerableExtensionsTests
{
    [Fact]
    public void SelectWhere_成功した要素のみ変換して返す()
    {
        var result = new[] { "1", "x", "3" }.SelectWhere(x => (int.TryParse(x, out var n), n));

        Assert.Equal([1, 3], result);
    }

    [Fact]
    public void SelectWhere_引数がnullの場合は列挙前に例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => new[] { 1 }.SelectWhere<int, int>(null!));
        Assert.Throws<ArgumentNullException>(() => ((IEnumerable<int>)null!).SelectWhere(x => (true, x)));
    }
}
