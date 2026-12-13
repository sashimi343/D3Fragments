namespace D3Fragments.Tests;

public class ResultTests
{
    [Fact]
    public void GetValueOrThrow_失敗結果の場合は例外をスローする()
    {
        var result = Result<int>.Failure(Error.Validation("invalid"));

        Assert.Throws<DomainException>(() => result.GetValueOrThrow());
    }

    [Fact]
    public void Merge_両方成功の場合は成功を返す()
    {
        var merged = Result.Success().Merge(Result.Success());

        Assert.True(merged.IsSuccess);
    }

    [Fact]
    public void Merge_一方が失敗の場合はエラーをマージした失敗を返す()
    {
        var merged = Result.Success().Merge(Result.Failure(Error.Validation("ng")));

        Assert.True(merged.IsFailure);
        Assert.Single(merged.Errors);
    }

    private static readonly Error First = Error.Validation("first");
    private static readonly Error Second = Error.Conflict("second");

    private sealed class CustomException(IReadOnlyList<Error> errors) : Exception
    {
        public IReadOnlyList<Error> Errors { get; } = errors;
    }

    [Fact]
    public void Merge_両方失敗の場合は自身のエラーに続けて相手のエラーを並べる()
    {
        var merged = Result.Failure(First).Merge(Result.Failure(Second));

        Assert.Equal([First, Second], merged.Errors);
    }

    [Fact]
    public void Merge_自身のみ失敗の場合は自身のエラーを返す()
    {
        Assert.Equal([First], Result.Failure(First).Merge(Result.Success()).Errors);
    }

    [Fact]
    public void CombineErrors_失敗した結果のエラーだけを順に集める()
    {
        IEnumerable<Result> results = [Result.Failure(First), Result.Success(), Result.Failure(Second)];

        Assert.Equal([First, Second], Result.CombineErrors(results));
    }

    [Fact]
    public void GetFirstErrorMessage_成功の場合は空文字で失敗の場合は先頭のメッセージを返す()
    {
        Assert.Equal(string.Empty, Result.Success().GetFirstErrorMessage());
        Assert.Equal("first", Result.Failure(First, Second).GetFirstErrorMessage());
    }

    [Fact]
    public void ToResult_成功の場合は値を生成した成功結果を返す()
    {
        var result = Result.Success().ToResult(() => 42);

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public void ToResult_失敗の場合は値を生成せずにエラーを引き継ぐ()
    {
        var result = Result.Failure(First).ToResult<int>(() => throw new InvalidOperationException());

        Assert.Equal([First], result.Errors);
    }

    [Fact]
    public void ThrowIfFailure_成功の場合は自身を返す()
    {
        var result = Result.Success();

        Assert.Same(result, result.ThrowIfFailure());
        Assert.Same(result, result.ThrowIfFailure("E001"));
        Assert.Same(result, result.ThrowIfFailure(errors => new CustomException(errors)));
    }

    [Fact]
    public void ThrowIfFailure_失敗の場合はエラー一覧を持つ例外をスローする()
    {
        var exception = Assert.Throws<DomainException>(() => Result.Failure(First, Second).ThrowIfFailure());

        Assert.Equal([First, Second], exception.Errors);
    }

    [Fact]
    public void ThrowIfFailure_例外ファクトリにエラー一覧を渡してスローする()
    {
        var exception = Assert.Throws<CustomException>(() => Result.Failure(First).ThrowIfFailure(errors => new CustomException(errors)));

        Assert.Equal([First], exception.Errors);
    }
}
