using System.Globalization;

using D3Fragments.Validations;

namespace D3Fragments.Tests;

public class NumberValidatorTests
{
    [Fact]
    public void Check_必須でnullの場合は失敗する()
    {
        Assert.True(new NumberValidator<int>("Age").Required().Check(null).IsFailure);
    }

    [Fact]
    public void Range_最小値が最大値より大きい場合は例外になる()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NumberValidator<int>("Age").Range(10, 1));
    }

    [Fact]
    public void Min_NaNは失敗する()
    {
        Assert.True(new NumberValidator<double>("Rate").Min(0).Check(double.NaN).IsFailure);
    }

    [Theory]
    [InlineData("123.45", true)]
    [InlineData("0.5", true)]
    [InlineData("1.50", true)]
    [InlineData("1234", false)]
    [InlineData("1.234", false)]
    public void Digits_整数部と小数部の桁数を検証する(string value, bool expected)
    {
        var validator = new NumberValidator<decimal>("Price").Digits(3, 2);

        Assert.Equal(expected, validator.Check(decimal.Parse(value, CultureInfo.InvariantCulture)).IsSuccess);
    }

    [Fact]
    public void Digits_decimalに変換できない値は失敗する()
    {
        Assert.True(new NumberValidator<double>("Rate").Digits(3, 2).Check(double.NaN).IsFailure);
    }

    [Fact]
    public void Check_任意項目でnullの場合はルールをスキップする()
    {
        Assert.True(new NumberValidator<int>("Age").Min(0).Check(null).IsSuccess);
    }

    [Fact]
    public void Required_カスタムメッセージと検証時の表示名を使う()
    {
        var validator = new NumberValidator<int>("Age", target: "age").Required("{0}がありません");

        var error = Assert.Single(validator.Check(null, "年齢").Errors);

        Assert.Equal("年齢がありません", error.Message);
        Assert.Equal("age", error.Target);
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void Min_最小値以上であることを検証する(int value, bool expected)
    {
        Assert.Equal(expected, new NumberValidator<int>("Age").Min(10).Check(value).IsSuccess);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void Max_最大値以下であることを検証する(int value, bool expected)
    {
        Assert.Equal(expected, new NumberValidator<int>("Age").Max(10).Check(value).IsSuccess);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void Range_範囲内であることを検証する(int value, bool expected)
    {
        Assert.Equal(expected, new NumberValidator<int>("Age").Range(1, 10).Check(value).IsSuccess);
    }

    [Fact]
    public void Range_最小値と最大値が同じ場合はその値のみ許可する()
    {
        var validator = new NumberValidator<int>("Age").Range(5, 5);

        Assert.True(validator.Check(5).IsSuccess);
        Assert.True(validator.Check(4).IsFailure);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Positive_0より大きいことを検証する(int value, bool expected)
    {
        Assert.Equal(expected, new NumberValidator<int>("Age").Positive().Check(value).IsSuccess);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public void NonNegative_0以上であることを検証する(int value, bool expected)
    {
        Assert.Equal(expected, new NumberValidator<int>("Age").NonNegative().Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("-123.45", true)]
    [InlineData("-1234", false)]
    [InlineData("0", true)]
    public void Digits_負の値は絶対値の桁数で検証する(string value, bool expected)
    {
        var validator = new NumberValidator<decimal>("Price").Digits(3, 2);

        Assert.Equal(expected, validator.Check(decimal.Parse(value, CultureInfo.InvariantCulture)).IsSuccess);
    }

    [Theory]
    [InlineData("0.5", 0, 1, true)]
    [InlineData("1", 0, 1, false)]
    [InlineData("1.0", 1, 0, true)]
    [InlineData("1.5", 1, 0, false)]
    public void Digits_整数部の0と小数部末尾の0は桁数に数えない(string value, int integerDigits, int fractionDigits, bool expected)
    {
        var validator = new NumberValidator<decimal>("Price").Digits(integerDigits, fractionDigits);

        Assert.Equal(expected, validator.Check(decimal.Parse(value, CultureInfo.InvariantCulture)).IsSuccess);
    }

    [Fact]
    public void Digits_decimalの範囲を超える値は失敗する()
    {
        Assert.True(new NumberValidator<double>("Rate").Digits(30, 0).Check(double.MaxValue).IsFailure);
    }

    [Fact]
    public void Digits_負の桁数は例外になる()
    {
        var validator = new NumberValidator<decimal>("Price");

        Assert.Throws<ArgumentOutOfRangeException>(() => validator.Digits(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => validator.Digits(0, -1));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void Must_述語の結果で検証する(int value, bool expected)
    {
        Assert.Equal(expected, new NumberValidator<int>("Age").Must(x => x % 2 == 0).Check(value).IsSuccess);
    }

    [Fact]
    public void Must_nullの述語は例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => new NumberValidator<int>("Age").Must(null!));
    }
}
