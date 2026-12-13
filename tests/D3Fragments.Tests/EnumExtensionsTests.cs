using System.ComponentModel.DataAnnotations;

using D3Fragments.Extensions;

namespace D3Fragments.Tests;

public class EnumExtensionsTests
{
    [Flags]
    public enum Status
    {
        [Display(Name = "有効")]
        Active = 1,
        Inactive = 2,
    }

    [Theory]
    [InlineData(Status.Active, "有効")]
    [InlineData(Status.Inactive, "Inactive")]
    [InlineData(Status.Active | Status.Inactive, "Active, Inactive")]
    [InlineData((Status)8, "8")]
    public void GetDisplayName_Display属性がなければ列挙子名を返す(Status value, string expected)
    {
        Assert.Equal(expected, value.GetDisplayName());
    }

    [Fact]
    public void GetDisplayName_nullは例外になる()
    {
        Assert.Throws<ArgumentNullException>(() => ((Enum)null!).GetDisplayName());
    }
}
