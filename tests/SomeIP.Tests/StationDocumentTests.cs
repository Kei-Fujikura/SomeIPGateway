using System.Text.Json;
using System.Text.Json.Nodes;
using SomeIP.Core;

public class StationDocumentTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    string Target => Path.Combine(folder, "stations.json");
    string Sample => Path.Combine(AppContext.BaseDirectory, "server-sample.json");
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void PreservesNestedSettingsAndUpdatesOnlyLinkedCycle()
    {
        var d = StationDocument.Open(Sample);
        Assert.False(d.Changed);
        var ecu = d.Stations[0]!["ECU"]!.AsObject();
        var op = ecu["Additional"]!.AsArray().Single(x => (string?)x!["Name"] == "SampleCommand")!.AsObject();
        StationDocument.Rename(ecu, op, "Command");
        Assert.Equal(2, d.Changes().Count());
        Assert.Equal("Command", d.Validate()[0].Cyclic![0].Operation);
        d.Revert();
        Assert.False(d.Changed);
        Assert.Null(d.Save(Target));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(Sample)), JsonNode.Parse(File.ReadAllText(Target))));
        Assert.Equal(3, Station.Load(Target).Length);
    }

    [Fact]
    public void BackupIsExactAndReadable()
    {
        var d = StationDocument.Create();
        d.Save(Target);
        var before = File.ReadAllBytes(Target);
        d.Stations[0]!["Name"] = "SECOND";
        var backup = d.Save(Target);
        Assert.Equal(before, File.ReadAllBytes(backup!));
        Assert.Equal("ST-01", Station.Load(backup!)[0].Name);
        Assert.Equal("SECOND", Station.Load(Target)[0].Name);
        Assert.False(d.Changed);
    }

    [Fact]
    public void RejectsConcurrentChangeAndExistingSaveAs()
    {
        var d = StationDocument.Create();
        d.Save(Target);
        File.AppendAllText(Target, " ");
        var before = File.ReadAllText(Target);
        Assert.Throws<IOException>(() => d.Save(Target));
        Assert.Throws<IOException>(() => StationDocument.Create().Save(Target));
        Assert.Equal(before, File.ReadAllText(Target));
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public void InvalidSettingDoesNotReachDisk()
    {
        var d = StationDocument.Create();
        d.Save(Target);
        var first = d.Stations[0]!;
        first["ECU"]!["Port"] = 31001;
        Assert.Throws<FormatException>(() => d.Save(Target));
        Assert.Equal(32001, Station.Load(Target)[0].ECU.Port);
        first["ECU"]!["Port"] = "typo";
        Assert.Throws<JsonException>(() => d.Save(Target));
        Assert.Single(Directory.GetFiles(folder));
    }

    [Fact]
    public void NewSimulationUsesFreeConfiguredPorts()
    {
        var d = StationDocument.Open(Sample);
        d.AddSimulation();
        d.AddSimulation();
        Assert.Equal(5, d.Validate().Length);
    }
}
