namespace D3Fragments.Tests;

public class TypeSafeEnumBaseTests
{
    [Fact]
    public void Values_定義順ですべての値を返す()
    {
        Assert.Equal([Currency.Jpy, Currency.Usd], Currency.Values);
        Assert.Equal(["JPY", "USD"], Currency.Keys);
    }

    [Fact]
    public void Values_値をprivateフィールドで定義していても初期化される()
    {
        // 値へ一度もアクセスしていない状態でも取得できること
        Assert.Equal(2, Priority.Count);
        Assert.Same(Priority.High, Priority.Parse(2));
    }

    [Fact]
    public void Values_読み取り専用で変更できない()
    {
        Assert.False(Currency.Values is List<Currency>);
    }

    [Fact]
    public void Parse_キーに対応する同一インスタンスを返す()
    {
        Assert.Same(Currency.Usd, Currency.Parse("USD"));
        Assert.True(Currency.Parse("JPY") == Currency.Jpy);
    }

    [Fact]
    public void Parse_未定義のキーは例外になる()
    {
        Assert.Throws<ArgumentException>(() => Currency.Parse("EUR"));
    }

    [Fact]
    public void ParseAsResult_未定義のキーはバリデーションエラーを返す()
    {
        var result = Currency.ParseAsResult("EUR");

        Assert.Equal(ErrorType.Validation, Assert.Single(result.Errors).Type);
    }

    [Fact]
    public void 値ごとに異なる振る舞いを持てる()
    {
        Assert.Equal(500, Shipping.Parse(1).Fee(10));
        Assert.Equal(600, Shipping.Express.Fee(10));
        Assert.Equal("2", Shipping.Express.Name);
    }

    [Fact]
    public void キーが重複する定義は初期化時に例外になる()
    {
        var exception = Assert.Throws<TypeInitializationException>(() => DuplicatedKey.Values);

        Assert.Equal("key", Assert.IsType<ArgumentException>(exception.InnerException).ParamName);
    }

    [Fact]
    public void 名前が重複する定義は初期化時に例外になる()
    {
        var exception = Assert.Throws<TypeInitializationException>(() => DuplicatedName.Values);

        Assert.Equal("name", Assert.IsType<ArgumentException>(exception.InnerException).ParamName);
    }

    [Fact]
    public void 空の名前の定義は初期化時に例外になる()
    {
        var exception = Assert.Throws<TypeInitializationException>(() => EmptyName.Values);

        Assert.IsType<ArgumentException>(exception.InnerException);
    }

    [Fact]
    public void ParseAsResult_定義済みのキーは成功結果を返す()
    {
        var result = Currency.ParseAsResult("JPY");

        Assert.True(result.IsSuccess);
        Assert.Same(Currency.Jpy, result.Value);
    }

    [Fact]
    public void TryParse_nullのキーは例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => Currency.TryParse(null!, out _));
    }

    [Fact]
    public void ToString_名前を返す()
    {
        Assert.Equal("US Dollar", Currency.Usd.ToString());
        Assert.Equal("1", Shipping.Standard.ToString());
    }
}
