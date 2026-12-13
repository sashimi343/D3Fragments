namespace D3Fragments.Tests;

public sealed class Currency : TypeSafeEnum<Currency, string>
{
    public static readonly Currency Jpy = new("JPY", "Japanese Yen");
    public static readonly Currency Usd = new("USD", "US Dollar");

    private Currency(string key, string name) : base(key, name)
    {
    }
}

// 値ごとに振る舞いを変えるパターン（抽象クラス＋privateな入れ子クラス）
public abstract class Shipping : TypeSafeEnum<Shipping, int>
{
    public static readonly Shipping Standard = new StandardShipping();
    public static readonly Shipping Express = new ExpressShipping();

    private Shipping(int key) : base(key)
    {
    }

    public abstract int Fee(int weight);

    private sealed class StandardShipping() : Shipping(1)
    {
        public override int Fee(int weight) => 500;
    }

    private sealed class ExpressShipping() : Shipping(2)
    {
        public override int Fee(int weight) => 500 + (weight * 10);
    }
}

// 値をprivateフィールドにしてプロパティで公開するパターン
public sealed class Priority : TypeSafeEnum<Priority, int>
{
    private static readonly Priority LowValue = new(1);
    private static readonly Priority HighValue = new(2);

    private Priority(int key) : base(key)
    {
    }

    public static Priority Low => LowValue;

    public static Priority High => HighValue;
}

public sealed class DuplicatedKey : TypeSafeEnum<DuplicatedKey, int>
{
    public static readonly DuplicatedKey A = new(1, "A");
    public static readonly DuplicatedKey B = new(1, "B");

    private DuplicatedKey(int key, string name) : base(key, name)
    {
    }
}

public sealed class DuplicatedName : TypeSafeEnum<DuplicatedName, int>
{
    public static readonly DuplicatedName A = new(1, "A");
    public static readonly DuplicatedName B = new(2, "A");

    private DuplicatedName(int key, string name) : base(key, name)
    {
    }
}

public sealed class EmptyName : TypeSafeEnum<EmptyName, int>
{
    public static readonly EmptyName A = new(1, "");

    private EmptyName(int key, string name) : base(key, name)
    {
    }
}

public sealed record Order(Currency Currency, Shipping Shipping);
