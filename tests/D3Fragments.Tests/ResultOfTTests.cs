namespace D3Fragments.Tests;

public class ResultOfTTests
{
    private static readonly Error First = Error.Validation("first");
    private static readonly Error Second = Error.Conflict("second");

    private sealed class CustomException(IReadOnlyList<Error> errors) : Exception
    {
        public IReadOnlyList<Error> Errors { get; } = errors;
    }

    [Fact]
    public void 暗黙変換_値から成功結果を生成する()
    {
        Result<string> result = "value";

        Assert.True(result.IsSuccess);
        Assert.Equal("value", result.Value);
    }

    [Fact]
    public void Failure_値は既定値になる()
    {
        Assert.Null(Result<string>.Failure(First).Value);
        Assert.Null(Result<string>.Failure(new List<Error> { First }).Value);
    }

    [Fact]
    public void FailIfNull_値がある場合は成功を返す()
    {
        var result = Result<string>.FailIfNull("value", First);

        Assert.True(result.IsSuccess);
        Assert.Equal("value", result.Value);
    }

    [Fact]
    public void FailIfNull_nullの場合は指定したエラーを順に持つ失敗を返す()
    {
        var result = Result<string>.FailIfNull(null, First, Second);

        Assert.Equal([First, Second], result.Errors);
    }

    [Fact]
    public void ToResult_成功の場合は変換関数の結果を返す()
    {
        var result = Result<int>.Success(2).ToResult(x => Result<string>.Failure(Error.Validation($"{x}")));

        Assert.Equal("2", result.GetFirstErrorMessage());
    }

    [Fact]
    public void ToResult_失敗の場合は変換せずにエラーを引き継ぐ()
    {
        var result = Result<int>.Failure(First).ToResult<string>(_ => throw new InvalidOperationException());

        Assert.Equal([First], result.Errors);
    }

    [Fact]
    public void GetValueOrThrow_成功の場合は値を返す()
    {
        var result = Result<int>.Success(42);

        Assert.Equal(42, result.GetValueOrThrow());
        Assert.Equal(42, result.GetValueOrThrow("E001"));
        Assert.Equal(42, result.GetValueOrThrow(errors => new CustomException(errors)));
    }

    [Fact]
    public void GetValueOrThrow_失敗の場合はエラー一覧を持つ例外をスローする()
    {
        var exception = Assert.Throws<DomainException>(() => Result<int>.Failure(First, Second).GetValueOrThrow());

        Assert.Equal([First, Second], exception.Errors);
    }

    [Fact]
    public void GetValueOrThrow_エラーコードを指定した場合は例外に設定する()
    {
        var exception = Assert.Throws<DomainException>(() => Result<int>.Failure(First).GetValueOrThrow("E999"));

        Assert.Equal("E999", exception.ErrorCode);
        Assert.Equal([First], exception.Errors);
    }

    [Fact]
    public void GetValueOrThrow_例外ファクトリにエラー一覧を渡してスローする()
    {
        var exception = Assert.Throws<CustomException>(() => Result<int>.Failure(First).GetValueOrThrow(errors => new CustomException(errors)));

        Assert.Equal([First], exception.Errors);
    }

    [Fact]
    public void ThrowIfFailure_成功の場合は自身を返す()
    {
        var result = Result<int>.Success(42);

        Assert.Same(result, result.ThrowIfFailure());
        Assert.Same(result, result.ThrowIfFailure("E001"));
        Assert.Same(result, result.ThrowIfFailure(errors => new CustomException(errors)));
    }

    [Fact]
    public void ThrowIfFailure_失敗の場合は各オーバーロードの方法でスローする()
    {
        var result = Result<int>.Failure(First, Second);

        Assert.Equal([First, Second], Assert.Throws<DomainException>(() => result.ThrowIfFailure()).Errors);
        Assert.Equal("E999", Assert.Throws<DomainException>(() => result.ThrowIfFailure("E999")).ErrorCode);
        Assert.Equal([First, Second], Assert.Throws<CustomException>(() => result.ThrowIfFailure(errors => new CustomException(errors))).Errors);
    }
}
