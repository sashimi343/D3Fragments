using System.Text.Json;

namespace D3Fragments.Tests;

public class TypeSafeEnumJsonConverterFactoryTests
{
    private static JsonSerializerOptions Options(TypeSafeEnumJsonFormat format) =>
        new() { Converters = { new TypeSafeEnumJsonConverterFactory(format) } };

    [Fact]
    public void 既定ではキーで相互変換する()
    {
        var options = Options(TypeSafeEnumJsonFormat.Key);

        var json = JsonSerializer.Serialize(new Order(Currency.Usd, Shipping.Express), options);

        Assert.Equal("""{"Currency":"USD","Shipping":2}""", json);
        Assert.Equal(new Order(Currency.Usd, Shipping.Express), JsonSerializer.Deserialize<Order>(json, options));
    }

    [Fact]
    public void 名前指定時は名前で相互変換する()
    {
        var options = Options(TypeSafeEnumJsonFormat.Name);

        var json = JsonSerializer.Serialize(new Order(Currency.Jpy, Shipping.Standard), options);

        Assert.Equal("""{"Currency":"Japanese Yen","Shipping":"1"}""", json);
        Assert.Equal(new Order(Currency.Jpy, Shipping.Standard), JsonSerializer.Deserialize<Order>(json, options));
    }

    [Theory]
    [InlineData(TypeSafeEnumJsonFormat.Key, """{"Currency":"EUR","Shipping":1}""")]
    [InlineData(TypeSafeEnumJsonFormat.Name, """{"Currency":"Euro","Shipping":"1"}""")]
    public void 未定義の値はJsonExceptionになる(TypeSafeEnumJsonFormat format, string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Order>(json, Options(format)));
    }

    [Fact]
    public void nullはnullとして変換する()
    {
        var options = Options(TypeSafeEnumJsonFormat.Key);

        Assert.Null(JsonSerializer.Deserialize<Currency>("null", options));
    }

    [Fact]
    public void Constructor_既定はキー形式で未定義の形式は例外になる()
    {
        Assert.Equal(TypeSafeEnumJsonFormat.Key, new TypeSafeEnumJsonConverterFactory().Format);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TypeSafeEnumJsonConverterFactory((TypeSafeEnumJsonFormat)99));
    }

    [Fact]
    public void CanConvert_TypeSafeEnumの定義型のみ変換対象とする()
    {
        var factory = new TypeSafeEnumJsonConverterFactory();

        Assert.True(factory.CanConvert(typeof(Currency)));
        Assert.True(factory.CanConvert(typeof(Shipping)));
        Assert.False(factory.CanConvert(Shipping.Express.GetType()));
        Assert.False(factory.CanConvert(typeof(string)));
    }

    [Fact]
    public void CreateConverter_変換対象外の型は例外になる()
    {
        Assert.Throws<ArgumentException>(() => new TypeSafeEnumJsonConverterFactory().CreateConverter(typeof(string), JsonSerializerOptions.Default));
    }

    [Fact]
    public void 名前指定時は文字列以外のトークンはJsonExceptionになる()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Currency>("1", Options(TypeSafeEnumJsonFormat.Name)));
    }
}
