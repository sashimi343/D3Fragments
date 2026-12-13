using System.Text.Json;

namespace D3Fragments.Tests;

public class UuidV7JsonConverterTests
{
    [Fact]
    public void UuidV7_属性指定だけでUUID文字列として相互変換できる()
    {
        var id = UuidV7.NewUuidV7();

        var json = JsonSerializer.Serialize(new { Id = id });

        Assert.Equal($"{{\"Id\":\"{id}\"}}", json);
        Assert.Equal(id, JsonSerializer.Deserialize<UuidV7>($"\"{id}\""));
    }

    [Theory]
    [InlineData("\"not-a-uuid\"")]
    [InlineData("\"00000000-0000-4000-8000-000000000000\"")] // version 4
    [InlineData("123")]
    public void UuidV7_不正な値はJsonExceptionになる(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UuidV7>(json));
    }
}
