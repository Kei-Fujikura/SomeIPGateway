using System.Text.Json;
using SomeIP.Core;

public sealed class XmlMappingTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory().FullName;
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "CustomXml", name);
    private static XmlMapping Map => XmlMapping.Load(Sample("Mapping.json"));
    private static string Device => Sample("Device.xml");
    public void Dispose() => Directory.Delete(dir, true);
    private string Write(string content)
    {
        var path = Path.Combine(dir, "test.xml");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void SampleCanUseTypedRestPayload()
    {
        var preview = XmlImport.Read([Device], Map);
        Assert.Contains("30501", preview.Report);
        preview.Save(dir);
        var station = Assert.Single(Station.Load(Path.Combine(dir, "stations.json")));
        Assert.True(station.Simulation);
        Assert.NotEqual(30501, station.ECU.Port);
        var op = Assert.Single(station.Outbound);
        Assert.Equal("1234", op.ServiceId);
        Assert.Equal("0010", op.MethodId);
        var request = PayloadCodec.Encode(op.RequestFields!, JsonSerializer.SerializeToElement(new { channel = 2 }));
        Assert.Equal("02", Convert.ToHexString(request));
        Assert.Equal(23.5m, PayloadCodec.Decode(op.ResponseFields, Operation.Hex(op.ResponseHex)).Values!["temperature"]);
    }

    [Theory]
    [InlineData("U8", "UNKNOWN")]
    [InlineData("00EB", "EB")]
    [InlineData("0010", "8001")]
    [InlineData("4660", "0x1234")]
    [InlineData("0.1", "0")]
    [InlineData("UDP", "INVALID")]
    public void InvalidRowIsReported(string before, string after)
    {
        var preview = XmlImport.Read([Write(File.ReadAllText(Device).Replace(before, after))], Map);
        Assert.Empty(preview.Stations);
        Assert.Contains("除外", preview.Report);
    }

    [Fact]
    public void MultipleMatchesAreNotSilentlySelected()
    {
        var result = XmlImport.Read([Device], Map with { ServiceId = "../d:Parameter/@value" });
        Assert.Empty(result.Stations);
        Assert.Contains("複数", result.Report);
    }

    [Fact]
    public void DuplicateGroupIsExcluded()
    {
        var result = XmlImport.Read([Device, Device], Map);
        Assert.Empty(result.Stations);
        Assert.Contains("重複", result.Report);
    }

    [Fact]
    public void ProfileRejectsTypo()
    {
        Assert.Throws<JsonException>(() => XmlMapping.Load(Write(File.ReadAllText(Sample("Mapping.json")).Replace("Rows", "Row"))));
    }

    [Fact]
    public void AllowsSimpleXmlWithoutNamespaceOrFields()
    {
        var map = new XmlMapping("/S/M", "@name", "=1234", "Id", "=1", "=TCP", "@kind", 16, 10);
        var xml = "<S><M name='Get' kind='Request'><Id>10</Id></M><M name='Set' kind='NoReturn'><Id>11</Id></M></S>";
        var station = Assert.Single(XmlImport.Read([Write(xml)], map).Stations);
        Assert.Equal("TCP", station.Transport);
        Assert.Equal("000A", station.ECU.MethodId);
        Assert.Equal(Kind.NoReturn, station.Outbound[1].Type);
    }

    [Fact]
    public void MachineReferenceIsInformational()
    {
        var xml = """
            <AUTOSAR><PROVIDED-SOMEIP-SERVICE-INSTANCE><SHORT-NAME>Demo</SHORT-NAME></PROVIDED-SOMEIP-SERVICE-INSTANCE>
            <SOMEIP-SERVICE-INSTANCE-TO-MACHINE-MAPPING><UDP-PORT>30509</UDP-PORT>
            <SERVICE-INSTANCE-REFS><SERVICE-INSTANCE-REF>/Demo</SERVICE-INSTANCE-REF></SERVICE-INSTANCE-REFS>
            </SOMEIP-SERVICE-INSTANCE-TO-MACHINE-MAPPING></AUTOSAR>
            """;
        var result = XmlImport.Read([Write(xml)]);
        Assert.Contains("UDP-PORT=30509", result.Report);
        Assert.Contains("→ /Demo （参照一致）", result.Report);
        Assert.Empty(result.Stations);
    }
}
