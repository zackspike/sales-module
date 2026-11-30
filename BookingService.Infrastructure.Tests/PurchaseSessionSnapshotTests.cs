using BookingService.Infrastructure.Caching;

namespace BookingService.Infrastructure.Tests;

public class PurchaseSessionSnapshotTests
{
    [Fact]
    public void Malformed_json_is_not_a_session()
    {
        Assert.Null(PurchaseSessionSnapshot.Deserialize("not json"u8.ToArray()));
    }

    [Fact]
    public void Json_null_is_not_a_session()
    {
        Assert.Null(PurchaseSessionSnapshot.Deserialize("null"u8.ToArray()));
    }

    [Fact]
    public void Json_with_wrong_property_types_cannot_be_rebuilt()
    {
        var value = """{"Id":123}"""u8.ToArray();

        Assert.Throws<InvalidOperationException>(() => PurchaseSessionSnapshot.Deserialize(value));
    }
}
