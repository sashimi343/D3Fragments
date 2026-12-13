namespace D3Fragments.Application.Tests;

public class BaseCommandTests
{
    // 独自のBehaviorはIBaseCommandで応答の有無にかかわらずCommandを判定するため、どのCommandも実装している必要がある
    [Fact]
    public void 応答の有無にかかわらずCommandはIBaseCommandを実装し_Queryは実装しない()
    {
        Assert.IsAssignableFrom<IBaseCommand>(new NoopCommand());
        Assert.IsAssignableFrom<IBaseCommand>(new NoResponseCommand());
        Assert.IsAssignableFrom<IBaseCommand>(new TransactionalCommand());
        Assert.IsNotAssignableFrom<IBaseCommand>(new NoopQuery());
    }
}
