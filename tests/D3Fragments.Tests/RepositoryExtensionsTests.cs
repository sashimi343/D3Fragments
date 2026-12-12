using System.Globalization;

namespace D3Fragments.Tests;

public class RepositoryExtensionsTests
{
    private sealed class Book : AggregateRoot { }

    private interface IBookRepository : IRepository<Book> { }

    // FindAsync だけを使うため、ほかのメンバーは呼ばれない
    private sealed class FakeBookRepository(params Book[] books) : IBookRepository
    {
        public Task<Book?> FindAsync(UuidV7 id, CancellationToken cancellationToken) =>
            Task.FromResult(books.SingleOrDefault(x => x.Id == id));

        public void Add(Book aggregate) => throw new NotSupportedException();

        public void Delete(DeletionToken<Book> token) => throw new NotSupportedException();

        public Task<int> CountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> ExistsAsync(UuidV7 id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task FindOrThrowAsync_存在する集約を返す()
    {
        var book = new Book();
        IBookRepository repository = new FakeBookRepository(book);

        var found = await repository.FindOrThrowAsync(book.Id, TestContext.Current.CancellationToken);

        Assert.Same(book, found);
    }

    [Fact]
    public async Task FindOrThrowAsync_存在しなければ型名とIDを含むEntityNotFoundExceptionをスローする()
    {
        IBookRepository repository = new FakeBookRepository();
        var id = UuidV7.NewUuidV7();
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            var en = await Assert.ThrowsAsync<EntityNotFoundException>(() => repository.FindOrThrowAsync(id, TestContext.Current.CancellationToken));
            Assert.Equal(ErrorType.NotFound, en.ErrorType);
            Assert.Equal($"The specified Book is not found. (ID: {id})", en.Message);

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ja-JP");
            var ja = await Assert.ThrowsAsync<EntityNotFoundException>(() => repository.FindOrThrowAsync(id, TestContext.Current.CancellationToken));
            Assert.Equal($"指定されたBookが見つかりません。（ID: {id}）", ja.Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public async Task FindOrThrowAsync_リポジトリがnullなら例外をスローする()
    {
        IBookRepository repository = null!;

        await Assert.ThrowsAsync<ArgumentNullException>(() => repository.FindOrThrowAsync(UuidV7.NewUuidV7(), TestContext.Current.CancellationToken));
    }
}
