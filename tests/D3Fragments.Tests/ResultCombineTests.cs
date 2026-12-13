using D3Fragments.Validations;

namespace D3Fragments.Tests;

public class ResultCombineTests
{
    [Fact]
    public void Combine_すべてのエラーをまとめる()
    {
        var result = Result.Combine(
            new StringValidator("Name").Required().Check(null),
            new NumberValidator<int>("Age").Min(0).Check(-1),
            Result.Success());

        Assert.Equal(2, result.Errors.Count);
    }

    [Fact]
    public void ThrowIfFailure_ErrorのCodeとTargetを例外に引き継ぐ()
    {
        var result = Result.Failure(Error.Validation("invalid", code: "E001", target: "name"));

        var exception = Assert.Throws<DomainException>(() => result.ThrowIfFailure());

        Assert.Equal("E001", exception.ErrorCode);
        Assert.Equal("name", exception.Target);
        Assert.Equal("name", exception.GetDomainError().Target);
    }

    [Fact]
    public void ThrowIfFailure_全エラーを例外に引き継ぎ代表値は先頭エラーとする()
    {
        var result = Result.Failure(
            Error.Validation("first", target: "name"),
            Error.Conflict("second", code: "E002", target: "email"));

        var exception = Assert.Throws<DomainException>(() => result.ThrowIfFailure("E999"));

        Assert.Equal(["name", "email"], exception.Errors.Select(x => x.Target));
        Assert.Equal("E002", exception.Errors[1].Code);
        Assert.Equal("first", exception.Message);
        Assert.Equal(ErrorType.Validation, exception.ErrorType);
        Assert.Equal("E999", exception.ErrorCode);
    }

    [Fact]
    public void Errors_エラー一覧なしで生成した例外は後から設定した値を反映する()
    {
        var exception = new ConflictOccurredException("duplicated") { Target = "email" };

        Assert.Equal("email", Assert.Single(exception.Errors).Target);
    }

    [Fact]
    public void Combine_すべて成功なら成功を返す()
    {
        Assert.True(Result.Combine(Result.Success(), Result.Success()).IsSuccess);
    }
}
