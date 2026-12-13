using Xunit.Sdk;

namespace D3Fragments.Testing.Tests;

public class ResultAssertTests
{
    [Fact]
    public void IsSuccess_成功の場合は値を返す()
    {
        Assert.Equal(1, ResultAssert.IsSuccess(Result<int>.Success(1)));
    }

    [Fact]
    public void IsSuccess_失敗の場合はエラー内容を含めて失敗する()
    {
        var ex = Assert.ThrowsAny<XunitException>(() => ResultAssert.IsSuccess(Result.Failure(Error.Validation("名前は必須です"))));

        Assert.Contains("名前は必須です", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IsFailure_失敗の場合はエラーを返し_成功の場合は失敗する()
    {
        Assert.Single(ResultAssert.IsFailure(Result.Failure(Error.Validation("e"))));
        Assert.ThrowsAny<XunitException>(() => ResultAssert.IsFailure(Result.Success()));
    }

    [Fact]
    public void HasError_指定した種類のエラーを返す()
    {
        var result = Result.Failure(Error.Validation("v"), Error.NotFound("n"));

        Assert.Equal("n", ResultAssert.HasError(result, ErrorType.NotFound).Message);
        Assert.ThrowsAny<XunitException>(() => ResultAssert.HasError(result, ErrorType.Conflict));
    }

    [Fact]
    public void ContainsError_メッセージの部分一致でエラーを返す()
    {
        var result = Result.Failure(Error.Validation("名前は必須です"));

        Assert.Equal(ErrorType.Validation, ResultAssert.ContainsError(result, "必須").Type);
        Assert.ThrowsAny<XunitException>(() => ResultAssert.ContainsError(result, "長すぎます"));
    }

    [Fact]
    public void IsSuccess_値を持つ結果が失敗の場合は失敗する()
    {
        Assert.ThrowsAny<XunitException>(() => ResultAssert.IsSuccess(Result<int>.Failure(Error.Validation("e"))));
    }

    [Fact]
    public void 各アサーション_nullの結果は例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => ResultAssert.IsSuccess(null!));
        Assert.Throws<ArgumentNullException>(() => ResultAssert.IsSuccess<int>(null!));
        Assert.Throws<ArgumentNullException>(() => ResultAssert.IsFailure(null!));
        Assert.Throws<ArgumentNullException>(() => ResultAssert.HasError(null!, ErrorType.Validation));
        Assert.Throws<ArgumentNullException>(() => ResultAssert.ContainsError(null!, "e"));
    }
}
