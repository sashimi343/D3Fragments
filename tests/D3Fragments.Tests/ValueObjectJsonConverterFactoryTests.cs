using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace D3Fragments.Tests;

public class ValueObjectJsonConverterFactoryTests
{
    public sealed class PositiveNumber : ValueObjectBase<PositiveNumber, int>, IValueObject<PositiveNumber, int>
    {
        private PositiveNumber(int value) : base(value)
        {
        }

        public static PositiveNumber Create(int value) => new(value);

        public static bool ValidateValue(int value, [NotNullWhen(false)] out string? errorMessage)
        {
            errorMessage = value > 0 ? null : "must be positive";
            return value > 0;
        }
    }

    private static readonly JsonSerializerOptions Options = new() { Converters = { new ValueObjectJsonConverterFactory() } };

    [Fact]
    public void プリミティブ値として相互変換できる()
    {
        Assert.Equal("{\"Number\":3}", JsonSerializer.Serialize(new { Number = PositiveNumber.Create(3) }, Options));
        Assert.Equal(PositiveNumber.Create(3), JsonSerializer.Deserialize<PositiveNumber>("3", Options));
        Assert.Null(JsonSerializer.Deserialize<PositiveNumber>("null", Options));
    }

    [Fact]
    public void バリデーション失敗時はそのメッセージを持つJsonExceptionになる()
    {
        var ex = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PositiveNumber>("-1", Options));

        Assert.Contains("must be positive", ex.Message);
    }

    // TSelf 以外の派生型（ValueObject を継承したクラス）は変換対象外であることの確認用
    public class Code : ValueObjectBase<Code, string>, IValueObject<Code, string>
    {
        protected Code(string value) : base(value)
        {
        }

        public static Code Create(string value) => new(value);

        public static bool ValidateValue(string value, [NotNullWhen(false)] out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }
    }

    public sealed class ProductCode(string value) : Code(value);

    [Fact]
    public void CanConvert_ValueObjectの定義型のみ変換対象とする()
    {
        var factory = new ValueObjectJsonConverterFactory();

        Assert.True(factory.CanConvert(typeof(PositiveNumber)));
        Assert.True(factory.CanConvert(typeof(Code)));
        Assert.False(factory.CanConvert(typeof(ProductCode)));
        Assert.False(factory.CanConvert(typeof(int)));
    }

    [Fact]
    public void CreateConverter_変換対象外の型は例外になる()
    {
        Assert.Throws<ArgumentException>(() => new ValueObjectJsonConverterFactory().CreateConverter(typeof(int), JsonSerializerOptions.Default));
    }

    [Fact]
    public void プリミティブ型に変換できない値はJsonExceptionになる()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PositiveNumber>("\"abc\"", Options));
    }
}
