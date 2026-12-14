using System.Xml;
using SomeIP.Core;

public sealed class XmlImportTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(dir, true);
    private string Sample(string name) => Path.Combine(AppContext.BaseDirectory, name + ".arxml");
    private string Input(string content)
    {
        string file = Path.Combine(dir, "input.xml");
        File.WriteAllText(file, content);
        return file;
    }

    [Fact]
    public void MultipleFilesRoundTripWithoutLiveCommunication()
    {
        var result = XmlImport.Read([Sample("Instance"), Sample("Interface")]);
        Assert.Contains("参照一致", result.Report);
        result.Save(dir);
        var station = Assert.Single(Station.Load(Path.Combine(dir, "stations.json")));
        Assert.True(station.Simulation);
        Assert.False(station.Provide);
        Assert.Null(station.Cyclic);
        Assert.Equal("1234", station.ECU.ServiceId);
        Assert.Equal("0010", station.ECU.MethodId);
        Assert.Equal(Kind.Notification, station.ECU.Operations[1].Type);
        Assert.Equal("8001", station.ECU.Operations[1].MethodId);
        Assert.Throws<IOException>(() => result.Save(dir));
    }

    [Fact]
    public void GeneralXmlProducesOnlyStructureAndReport()
    {
        var result = XmlImport.Read([Input("<Settings><Param value='private'>secret</Param></Settings>")]);
        Assert.Contains("@value", result.Structure);
        Assert.DoesNotContain("private", result.Structure + result.Report);
        Assert.DoesNotContain("secret", result.Structure + result.Report);
        result.Save(dir);
        Assert.False(File.Exists(Path.Combine(dir, "stations.json")));
    }

    [Fact]
    public void RejectsDtd() => Assert.Throws<XmlException>(() =>
        XmlImport.Read([Input("<!DOCTYPE root [<!ENTITY x 'test'>]><root>&x;</root>")]));

    [Fact]
    public void ConflictPreventsAmbiguousImport()
    {
        var result = XmlImport.Read([Sample("Interface"), Sample("Instance"), Sample("Interface")]);
        Assert.Empty(result.Stations);
        Assert.Contains("参照未解決", result.Report);
        Assert.Contains("重複", result.Report);
    }

    [Theory]
    [InlineData("0x0010", "0x8001")]
    [InlineData("4660", "65535")]
    [InlineData("UDP", "UNKNOWN")]
    [InlineData("ReadName", "Changed")]
    public void InvalidOrAmbiguousMethodIsNotUsed(string before, string after)
    {
        var result = XmlImport.Read([Input(File.ReadAllText(Sample("Interface")).Replace(before, after))]);
        Assert.Empty(result.Stations);
        Assert.Contains("除外", result.Report);
    }

    [Fact]
    public void TcpAndLowEventId()
    {
        var xml = File.ReadAllText(Sample("Interface")).Replace("UDP", "TCP").Replace("32769", "2");
        var result = XmlImport.Read([Input(xml)]);
        var station = Assert.Single(result.Stations);
        Assert.Equal("TCP", station.Transport);
        Assert.Equal("8002", station.ECU.Operations[1].MethodId);
        Assert.Contains("識別ビット", result.Report);
    }
}
