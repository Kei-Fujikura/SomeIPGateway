using System.Text.Json;
using SomeIP.Core;

public class Net8ConfigurationTests
{
    [Theory]
    [InlineData("""{"Name":"test","Simulation":true,"PC":null,"ECU":null}""")]
    [InlineData("""{"Name":"test","Name":"duplicate"}""")]
    [InlineData("""{"Name":"test","Simulation":true}""")]
    [InlineData("""{"Name":"test","Simulation":true,"PC":{"Port":31000}}""")]
    public void RejectInvalidStation(string json)
    {
        Assert.Throws<JsonException>(() => StrictJson.Read<Station>(json, new()));
    }

    [Fact]
    public void RejectNullNonNullableDefault()
    {
        Assert.Throws<JsonException>(() => StrictJson.Read<Field>(
            """{"Name":"value","Type":"UInt8","Endian":null}""", new()));
        Assert.Null(StrictJson.Read<Field>("""{"Name":"value","Type":"UInt8","Unit":null}""", new()).Unit);
    }
}
