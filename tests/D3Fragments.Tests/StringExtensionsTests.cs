using D3Fragments.Extensions;

namespace D3Fragments.Tests;

public class StringExtensionsTests
{
    [Theory]
    [InlineData("UserName", "user_name")]
    [InlineData("HTMLParser", "html_parser")]
    [InlineData("userID", "user_id")]
    [InlineData("Address1", "address1")]
    public void ToSnakeCase_連続する大文字を1単語として変換する(string value, string expected)
    {
        Assert.Equal(expected, value.ToSnakeCase());
    }

    [Fact]
    public void ToSnakeCase_nullは例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => ((string)null!).ToSnakeCase());
    }
}
