using System.Globalization;

using D3Fragments.Validations;

namespace D3Fragments.Tests;

public class StringValidatorTests
{
    [Fact]
    public void Check_必須でnullの場合は必須エラーのみを返す()
    {
        var validator = new StringValidator("Name", target: "name").Required().MinLength(3);

        var result = validator.Check(null);

        var error = Assert.Single(result.Errors);
        Assert.Equal("name", error.Target);
        Assert.Equal(ErrorType.Validation, error.Type);
    }

    [Fact]
    public void Check_必須で空白のみの場合は失敗する()
    {
        Assert.True(new StringValidator("Name").Required().Check("  ").IsFailure);
    }

    [Fact]
    public void Check_任意項目でnullの場合はルールをスキップする()
    {
        Assert.True(new StringValidator("Name").MinLength(3).Check(null).IsSuccess);
    }

    [Fact]
    public void Check_違反したルールのエラーをすべて返す()
    {
        var validator = new StringValidator("Code").MinLength(3).OnlyCharacters(CharacterKinds.AsciiDigit);

        Assert.Equal(2, validator.Check("a").Errors.Count);
    }

    [Theory]
    [InlineData(StringLengthUnit.Utf16CodeUnit, "𠮷", false)]
    [InlineData(StringLengthUnit.CodePoint, "𠮷", true)]
    [InlineData(StringLengthUnit.CodePoint, "👨‍👩‍👧", false)]
    [InlineData(StringLengthUnit.TextElement, "👨‍👩‍👧", true)]
    public void MaxLength_指定した単位で文字数を数える(StringLengthUnit unit, string value, bool expected)
    {
        var validator = new StringValidator("Name", lengthUnit: unit).MaxLength(1);

        Assert.Equal(expected, validator.Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("あいう123", true)]
    [InlineData("らーめん", true)]
    [InlineData("abc", false)]
    [InlineData("カタカナ", false)]
    public void OnlyCharacters_いずれかの文字種に該当すれば成功する(string value, bool expected)
    {
        var validator = new StringValidator("Name").OnlyCharacters(CharacterKinds.Hiragana | CharacterKinds.AsciiDigit);

        Assert.Equal(expected, validator.Check(value).IsSuccess);
    }

    [Theory]
    [InlineData(CharacterKinds.HalfWidthKatakana, "ｶﾞｰﾙ･ﾌﾚﾝﾄﾞ", true)]
    [InlineData(CharacterKinds.HalfWidthKatakana, "ガール", false)]
    public void OnlyCharacters_追加した文字種を判定する(CharacterKinds kinds, string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").OnlyCharacters(kinds).Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("user@example.com", true)]
    [InlineData("user@localhost", false)]
    [InlineData("user example@example.com", false)]
    public void Email_メールアドレス形式を検証する(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Email").Email().Check(value).IsSuccess);
    }

    [Fact]
    public void Check_カスタムメッセージに表示名と引数を埋め込む()
    {
        var validator = new StringValidator("氏名").MaxLength(2, "{0}は{1}文字まで");

        Assert.Equal("氏名は2文字まで", validator.Check("abc").GetFirstErrorMessage());
    }

    [Fact]
    public void Check_既定メッセージは検証時のUIカルチャで取得する()
    {
        var validator = new StringValidator("Name").Required();
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ja-JP");
            Assert.Equal("Nameは必須です。", validator.Check(null).GetFirstErrorMessage());

            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            Assert.Equal("Name is required.", validator.Check(null).GetFirstErrorMessage());
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public void Constructor_未定義の長さ単位は例外になる()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StringValidator("Name", lengthUnit: (StringLengthUnit)99));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    public void NotNull_nullのみを未入力として扱う(string? value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").NotNull().Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("a", true)]
    public void Required_空文字は未入力として扱う(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").Required().Check(value).IsSuccess);
    }

    [Fact]
    public void Required_カスタムメッセージと検証時の表示名を使う()
    {
        var validator = new StringValidator("Name", target: "name").Required("{0}がありません");

        var error = Assert.Single(validator.Check(null, "氏名").Errors);

        Assert.Equal("氏名がありません", error.Message);
        Assert.Equal("name", error.Target);
    }

    [Theory]
    [InlineData("ab", false)]
    [InlineData("abc", true)]
    public void MinLength_最小文字数以上であることを検証する(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").MinLength(3).Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("abc", true)]
    [InlineData("abcd", false)]
    public void MaxLength_最大文字数以下であることを検証する(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").MaxLength(3).Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("ab", false)]
    [InlineData("abc", true)]
    [InlineData("abcd", false)]
    public void Length_文字数が一致することを検証する(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").Length(3).Check(value).IsSuccess);
    }

    [Fact]
    public void 文字数ルール_負の文字数は例外になり0は許可する()
    {
        var validator = new StringValidator("Name");

        Assert.Throws<ArgumentOutOfRangeException>(() => validator.MinLength(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => validator.MaxLength(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => validator.Length(-1));
        Assert.True(validator.MinLength(0).MaxLength(0).Length(0).Check(string.Empty).IsSuccess);
    }

    [Theory]
    [InlineData("123", true)]
    [InlineData("12a", false)]
    public void Matches_パターン文字列に一致することを検証する(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Code").Matches("^[0-9]+$").Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("123", true)]
    [InlineData("12a", false)]
    public void Matches_正規表現に一致することを検証する(string value, bool expected)
    {
        var regex = new System.Text.RegularExpressions.Regex("^[0-9]+$");

        Assert.Equal(expected, new StringValidator("Code").Matches(regex).Check(value).IsSuccess);
    }

    [Fact]
    public void Matches_タイムアウトした場合は失敗として扱う()
    {
        // 指数的なバックトラックを起こすパターンで、1ms のタイムアウトを確実に超えさせる
        var regex = new System.Text.RegularExpressions.Regex("^(a+)+$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(1));

        Assert.True(new StringValidator("Code").Matches(regex).Check(new string('a', 40) + "!").IsFailure);
    }

    [Fact]
    public void Matches_nullの正規表現は例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => new StringValidator("Code").Matches((System.Text.RegularExpressions.Regex)null!));
    }

    [Theory]
    [InlineData("a@b.c", true)]
    [InlineData("first.last@sub.example.co.jp", true)]
    [InlineData("@example.com", false)]
    [InlineData("user@@example.com", false)]
    [InlineData("user@example.", false)]
    [InlineData("user@.example.com", false)]
    [InlineData("user@example..com", false)]
    public void Email_ドメイン部の構成を検証する(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Email").Email().Check(value).IsSuccess);
    }

    [Theory]
    [InlineData(CharacterKinds.AsciiDigit, "0", true)]
    [InlineData(CharacterKinds.AsciiDigit, "9", true)]
    [InlineData(CharacterKinds.AsciiDigit, "/", false)]
    [InlineData(CharacterKinds.AsciiDigit, ":", false)]
    [InlineData(CharacterKinds.AsciiUppercase, "A", true)]
    [InlineData(CharacterKinds.AsciiUppercase, "Z", true)]
    [InlineData(CharacterKinds.AsciiUppercase, "@", false)]
    [InlineData(CharacterKinds.AsciiUppercase, "[", false)]
    [InlineData(CharacterKinds.AsciiLowercase, "a", true)]
    [InlineData(CharacterKinds.AsciiLowercase, "z", true)]
    [InlineData(CharacterKinds.AsciiLowercase, "`", false)]
    [InlineData(CharacterKinds.AsciiLowercase, "{", false)]
    [InlineData(CharacterKinds.AsciiSymbol, "!", true)]
    [InlineData(CharacterKinds.AsciiSymbol, "/", true)]
    [InlineData(CharacterKinds.AsciiSymbol, ":", true)]
    [InlineData(CharacterKinds.AsciiSymbol, "@", true)]
    [InlineData(CharacterKinds.AsciiSymbol, "[", true)]
    [InlineData(CharacterKinds.AsciiSymbol, "`", true)]
    [InlineData(CharacterKinds.AsciiSymbol, "{", true)]
    [InlineData(CharacterKinds.AsciiSymbol, "~", true)]
    [InlineData(CharacterKinds.AsciiSymbol, " ", false)]
    [InlineData(CharacterKinds.AsciiSymbol, "0", false)]
    [InlineData(CharacterKinds.AsciiSymbol, "A", false)]
    [InlineData(CharacterKinds.AsciiSymbol, "a", false)]
    [InlineData(CharacterKinds.AsciiSymbol, "\u007F", false)]
    [InlineData(CharacterKinds.AsciiSpace, " ", true)]
    [InlineData(CharacterKinds.AsciiSpace, "\t", false)]
    [InlineData(CharacterKinds.AsciiSpace, "　", false)]
    [InlineData(CharacterKinds.Hiragana, "ぁ", true)]
    [InlineData(CharacterKinds.Hiragana, "ゖ", true)]
    [InlineData(CharacterKinds.Hiragana, "ゝ", true)]
    [InlineData(CharacterKinds.Hiragana, "ゟ", true)]
    [InlineData(CharacterKinds.Hiragana, "ー", true)]
    [InlineData(CharacterKinds.Hiragana, "぀", false)]
    [InlineData(CharacterKinds.Hiragana, "゗", false)]
    [InlineData(CharacterKinds.Hiragana, "゜", false)]
    [InlineData(CharacterKinds.Hiragana, "゠", false)]
    [InlineData(CharacterKinds.FullWidthKatakana, "ァ", true)]
    [InlineData(CharacterKinds.FullWidthKatakana, "ヿ", true)]
    [InlineData(CharacterKinds.FullWidthKatakana, "゠", false)]
    [InlineData(CharacterKinds.FullWidthKatakana, "ゖ", false)]
    [InlineData(CharacterKinds.HalfWidthKatakana, "･", true)]
    [InlineData(CharacterKinds.HalfWidthKatakana, "ﾟ", true)]
    [InlineData(CharacterKinds.HalfWidthKatakana, "､", false)]
    [InlineData(CharacterKinds.HalfWidthKatakana, "ﾠ", false)]
    [InlineData(CharacterKinds.AsciiPrintable, "Hello, World!", true)]
    [InlineData(CharacterKinds.AsciiPrintable, "", true)]
    public void OnlyCharacters_文字種の範囲の境界を判定する(CharacterKinds kinds, string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").OnlyCharacters(kinds).Check(value).IsSuccess);
    }

    [Theory]
    [InlineData("\uD842")]
    [InlineData("a\uDFB7")]
    public void OnlyCharacters_ペアになっていないサロゲートは失敗する(string value)
    {
        var all = CharacterKinds.AsciiPrintable | CharacterKinds.Hiragana | CharacterKinds.FullWidthKatakana | CharacterKinds.HalfWidthKatakana;

        Assert.True(new StringValidator("Name").OnlyCharacters(all).Check(value).IsFailure);
    }

    [Fact]
    public void OnlyCharacters_Noneは例外になる()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StringValidator("Name").OnlyCharacters(CharacterKinds.None));
    }

    [Theory]
    [InlineData("ok", true)]
    [InlineData("ng", false)]
    public void Must_述語の結果で検証する(string value, bool expected)
    {
        Assert.Equal(expected, new StringValidator("Name").Must(x => x == "ok").Check(value).IsSuccess);
    }

    [Fact]
    public void Must_nullの述語は例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => new StringValidator("Name").Must(null!));
    }

    [Fact]
    public void Check_ルール違反はValidationエラーとしてTargetを設定する()
    {
        var error = Assert.Single(new StringValidator("Name", target: "name").MaxLength(1).Check("ab").Errors);

        Assert.Equal(ErrorType.Validation, error.Type);
        Assert.Equal("name", error.Target);
    }
}
