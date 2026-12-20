using D3Fragments.Application;
using D3Fragments.EFCore.DomainEvents;
using D3Fragments.Testing;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace D3Fragments.EFCore.Tests;

internal sealed class Choice : Entity;

internal sealed class Question : Entity
{
    private readonly List<Choice> _choices = [];

    public IReadOnlyList<Choice> Choices => _choices;

    public static Question CreateWithChoice()
    {
        var question = new Question();
        question._choices.Add(new Choice());
        return question;
    }
}

internal sealed class Survey : AggregateRoot
{
    private readonly List<Question> _questions = [];

    public IReadOnlyList<Question> Questions => _questions;

    public static Survey CreateWithQuestions()
    {
        var survey = new Survey();
        survey._questions.AddRange([Question.CreateWithChoice(), Question.CreateWithChoice()]);
        return survey;
    }

    public void Raise(IDomainEvent domainEvent) => AddDomainEvent(domainEvent);
}

// 他の集約（Survey）をIDのみで参照する集約
internal sealed class SurveyReport(UuidV7 surveyId) : AggregateRoot
{
    public UuidV7 SurveyId { get; private set; } = surveyId;

    public string Memo { get; private set; } = string.Empty;

    public void ChangeSurvey(UuidV7 surveyId) => SurveyId = surveyId;

    public void ChangeMemo(string memo) => Memo = memo;
}

internal sealed class SurveyDbContext(DbContextOptions<SurveyDbContext> options) : D3DbContext(options)
{
    public DbSet<Survey> Surveys => Set<Survey>();

    public DbSet<SurveyReport> Reports => Set<SurveyReport>();

    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Survey>().HasMany(x => x.Questions).WithOne().HasForeignKey("SurveyId").IsRequired();
        modelBuilder.Entity<Question>().HasMany(x => x.Choices).WithOne().HasForeignKey("QuestionId").IsRequired();
        modelBuilder.Entity<SurveyReport>().HasOne<Survey>().WithMany().HasForeignKey(x => x.SurveyId).IsRequired();
    }
}

internal sealed class SurveyRepository(SurveyDbContext dbContext) : RepositoryBase<SurveyDbContext, Survey>(dbContext)
{
    public Task AddAllAsync(IEnumerable<Survey> surveys, CancellationToken cancellationToken) =>
        AddRangeImmediateAsync(surveys, cancellationToken);
}

public sealed class AddRangeImmediateTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public AddRangeImmediateTests()
    {
        _connection.Open();
        using var dbContext = CreateContext();
        dbContext.Database.EnsureCreated();
        dbContext.Products.Add(new Product());
        dbContext.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private SurveyDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<SurveyDbContext>().UseSqlite(_connection).Options);

    private async Task<int> CountSavedSurveysAsync()
    {
        await using var dbContext = CreateContext();
        return await dbContext.Surveys.CountAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 子孫のエンティティまで保存し_すべて変更追跡から外す()
    {
        var surveys = new[] { Survey.CreateWithQuestions(), Survey.CreateWithQuestions() };
        await using (var dbContext = CreateContext())
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);

            await new SurveyRepository(dbContext).AddAllAsync(surveys, TestContext.Current.CancellationToken);

            Assert.Empty(dbContext.ChangeTracker.Entries());
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        await using var readContext = CreateContext();
        var saved = await readContext.Surveys.Include(x => x.Questions).ThenInclude(x => x.Choices).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(surveys.Select(x => x.Id).Order(), saved.Select(x => x.Id).Order());
        Assert.All(saved, x => Assert.Equal(2, x.Questions.Count));
        Assert.All(saved.SelectMany(x => x.Questions), x => Assert.Single(x.Choices));
        var first = saved.Single(x => x.Id == surveys[0].Id);
        Assert.Equal((surveys[0].CreatedAt, surveys[0].CreatedAt), (first.CreatedAt, first.UpdatedAt));
        Assert.All(saved, x => Assert.Equal(0, x.Version));
    }

    [Fact]
    public async Task 他の集約は追跡されたまま残り_未保存の変更も通常どおり保存される()
    {
        await using (var dbContext = CreateContext())
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            var product = await dbContext.Products.SingleAsync(TestContext.Current.CancellationToken);
            product.ChangeStock(1);

            await new SurveyRepository(dbContext).AddAllAsync([Survey.CreateWithQuestions()], TestContext.Current.CancellationToken);

            Assert.Same(product, Assert.Single(dbContext.ChangeTracker.Entries()).Entity);
            Assert.Equal(1, product.Version);

            product.ChangeStock(2);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        await using var readContext = CreateContext();
        var saved = await readContext.Products.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal((2, 2), (saved.Stock, saved.Version));
    }

    // EF Coreは既定で、追跡を外したエンティティを必須の外部キーで参照するエンティティも連鎖して外す
    [Fact]
    public async Task 追加した集約を参照する他の集約も追跡されたまま残り_その後の変更が保存される()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var survey = Survey.CreateWithQuestions();
        var report = new SurveyReport(survey.Id);
        dbContext.Reports.Add(report);

        await new SurveyRepository(dbContext).AddAllAsync([survey], TestContext.Current.CancellationToken);

        Assert.Same(report, Assert.Single(dbContext.ChangeTracker.Entries()).Entity);

        report.ChangeMemo("changed");
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        var saved = await dbContext.Reports.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("changed", saved.Memo);
    }

    [Fact]
    public async Task 保存に失敗した場合も_追加した集約を参照する他の集約の未保存の変更は残る()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new SurveyRepository(dbContext);
        var saved = new Survey();
        var report = new SurveyReport(saved.Id);
        dbContext.Reports.Add(report);
        await repository.AddAllAsync([saved], TestContext.Current.CancellationToken);
        var survey = new Survey();
        report.ChangeSurvey(survey.Id);

        await Assert.ThrowsAsync<DbUpdateException>(() => repository.AddAllAsync([survey, saved], TestContext.Current.CancellationToken));

        var entry = Assert.Single(dbContext.ChangeTracker.Entries());
        Assert.Equal((report, EntityState.Modified), (entry.Entity, entry.State));

        await repository.AddAllAsync([survey], TestContext.Current.CancellationToken);
        var savedReport = await dbContext.Reports.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(survey.Id, savedReport.SurveyId);
    }

    [Fact]
    public async Task トランザクションの外ではInvalidOperationExceptionを送出し_追加しない()
    {
        await using var dbContext = CreateContext();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SurveyRepository(dbContext).AddAllAsync([new Survey()], TestContext.Current.CancellationToken));

        Assert.Empty(dbContext.ChangeTracker.Entries());
        Assert.Equal(0, await CountSavedSurveysAsync());
    }

    [Fact]
    public async Task 引数がnullの場合はArgumentNullExceptionを送出する()
    {
        await using var dbContext = CreateContext();

        await Assert.ThrowsAsync<ArgumentNullException>("aggregates", () =>
            new SurveyRepository(dbContext).AddAllAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task 要素にnullを含む場合はArgumentNullExceptionを送出し_1件も追加しない()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            new SurveyRepository(dbContext).AddAllAsync([new Survey(), null!], TestContext.Current.CancellationToken));

        Assert.Empty(dbContext.ChangeTracker.Entries());
    }

    [Fact]
    public async Task 保存に失敗した場合も変更追跡に残らず_問題のない集約だけで追加し直せる()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new SurveyRepository(dbContext);
        var saved = Survey.CreateWithQuestions();
        await repository.AddAllAsync([saved], TestContext.Current.CancellationToken);
        var survey = Survey.CreateWithQuestions();

        // 保存済みの集約をもう一度追加し、主キーを重複させる
        await Assert.ThrowsAsync<DbUpdateException>(() => repository.AddAllAsync([survey, saved], TestContext.Current.CancellationToken));
        Assert.Empty(dbContext.ChangeTracker.Entries());

        await repository.AddAllAsync([survey], TestContext.Current.CancellationToken);
        Assert.Equal(2, await dbContext.Surveys.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(4, await dbContext.Set<Question>().CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(4, await dbContext.Set<Choice>().CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ドメインイベントを持つ集約を含む場合はArgumentExceptionを送出し_1件も追加しない()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var survey = new Survey();
        survey.Raise(new TestDomainEvent(DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<ArgumentException>("aggregates", () =>
            new SurveyRepository(dbContext).AddAllAsync([new Survey(), survey], TestContext.Current.CancellationToken));

        Assert.Empty(dbContext.ChangeTracker.Entries());
        Assert.Equal(0, await dbContext.Surveys.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task 追跡済みの集約を含む場合はArgumentExceptionを送出し_保存しない()
    {
        await using var dbContext = CreateContext();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var repository = new SurveyRepository(dbContext);
        var survey = new Survey();
        repository.Add(survey);

        await Assert.ThrowsAsync<ArgumentException>("aggregates", () =>
            repository.AddAllAsync([new Survey(), survey], TestContext.Current.CancellationToken));

        Assert.Same(survey, Assert.Single(dbContext.ChangeTracker.Entries()).Entity);
        Assert.Equal(0, await dbContext.Surveys.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task 未保存の変更の競合はConcurrencyConflictOccurredExceptionに変換する()
    {
        await using var first = CreateContext();
        await using var second = CreateContext();
        var secondProduct = await second.Products.SingleAsync(TestContext.Current.CancellationToken);
        (await first.Products.SingleAsync(TestContext.Current.CancellationToken)).ChangeStock(1);
        await first.SaveChangesAsync(TestContext.Current.CancellationToken);

        await using var transaction = await second.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        secondProduct.ChangeStock(2);

        await Assert.ThrowsAsync<ConcurrencyConflictOccurredException>(() =>
            new SurveyRepository(second).AddAllAsync([new Survey()], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Commandが失敗した場合は保存した集約もロールバックされる()
    {
        await using var dbContext = CreateContext();
        var dispatcher = new SpyDomainEventDispatcher();
        var unitOfWork = new EfUnitOfWork<SurveyDbContext>(
            dbContext, dispatcher, new ImmediateDispatchStrategy(dispatcher), NullLogger<EfUnitOfWork<SurveyDbContext>>.Instance, Options.Create(new D3FragmentsApplicationOptions()));

        await Assert.ThrowsAsync<DomainException>(() => unitOfWork.ExecuteInTransactionAsync<int>(
            async ct =>
            {
                await new SurveyRepository(dbContext).AddAllAsync([Survey.CreateWithQuestions()], ct);
                Assert.Equal(1, await dbContext.Surveys.CountAsync(ct));
                throw new DomainException(ErrorType.InvalidState, "ng");
            },
            TestContext.Current.CancellationToken));

        Assert.Equal(0, await CountSavedSurveysAsync());
    }
}
