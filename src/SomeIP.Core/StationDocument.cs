using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;

namespace SomeIP.Core;

/// <summary>Offline working copy. Keep omitted defaults and the original JSON shape.</summary>
public sealed class StationDocument
{
    static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public JsonArray Stations { get; private set; }
    public string? FileName { get; private set; }
    private string? originalText;
    private JsonArray baseline;
    public bool Changed => FileName == null || !JsonNode.DeepEquals(Stations, baseline);

    private StationDocument(JsonArray data, string? path, string? text)
    {
        Stations = data;
        baseline = (JsonArray)data.DeepClone();
        FileName = path;
        originalText = text;
    }

    public static StationDocument Open(string path)
    {
        path = Path.GetFullPath(path);
        var text = File.ReadAllText(path);
        // Check structure without requiring valid local NICs or unique ports during editing.
        StrictJson.Read<Station[]>(text, Station.ReadOptions());
        return new(JsonNode.Parse(text)!.AsArray(), path, text);
    }

    public static StationDocument Create() => new([NewStation()], null, null);

    public static JsonObject NewStation() => JsonNode.Parse("""
        {
          "Name":"ST-01","Simulation":true,"Transport":"UDP","TimeoutMs":2000,
          "PC":{"Address":"127.0.0.1","Port":31001,"Client":257,"ServiceId":"4001","MethodId":"0001","Version":1,"Name":"ReadStation","ResponseHex":""},
          "ECU":{"Address":"127.0.0.1","Port":32001,"Client":513,"ServiceId":"1234","MethodId":"0001","Version":1,"Name":"ReadValue","ResponseHex":"01"}
        }
        """)!.AsObject();

    public JsonObject AddSimulation()
    {
        var used = new HashSet<string>();
        var ports = new HashSet<string>();
        foreach (var station in Stations)
        {
            used.Add(station!["Name"]!.ToString());
            foreach (var key in new[] { "PC", "ECU", "Discovery", "Offer", "EventMulticast" })
            {
                if (station[key]?["Port"] is JsonNode port) ports.Add(port.ToString());
            }
            if (station["Discovery"] is JsonObject discovery)
            {
                ports.Add(discovery["Port"]?.ToString() ?? "30490");
                ports.Add(discovery["SimulationPort"]?.ToString() ?? "30491");
            }
        }
        int index = 1;
        while (used.Contains($"ST-{index:D2}")) index++;
        int pc = 31001;
        while (ports.Contains(pc.ToString()) || ports.Contains((pc + 1000).ToString())) pc++;
        if (pc > 64535) throw new InvalidOperationException("模擬用ポートの空き番号がありません。");
        var stationNode = NewStation();
        stationNode["Name"] = $"ST-{index:D2}";
        stationNode["PC"]!["Port"] = pc;
        stationNode["ECU"]!["Port"] = pc + 1000;
        Stations.Add(stationNode);
        return stationNode;
    }

    public Station[] Validate() => Station.Parse(Stations.ToJsonString(Pretty));
    public void Revert() => Stations = (JsonArray)baseline.DeepClone();

    // Only outbound operations can be referenced by Cyclic. Avoid guessing on ambiguous names.
    public static void Rename(JsonObject endpoint, JsonObject operation, string name)
    {
        var station = endpoint.Parent!.AsObject();
        var previous = operation["Name"]?.GetValue<string>() ?? "Default";
        var senders = Senders(station).ToArray();
        if (name != previous && senders.Contains(operation) && station["Cyclic"] is JsonArray cycles)
        {
            var names = senders.Select(o => o["Name"]?.GetValue<string>() ?? "Default").ToArray();
            if (names.Count(n => n == previous) == 1 && !names.Contains(name))
                foreach (var cycle in cycles.Where(c => (string?)c!["Operation"] == previous))
                    cycle!["Operation"] = name;
        }
        operation["Name"] = name;
    }

    public static IEnumerable<JsonObject> Senders(JsonObject station)
    {
        foreach (var side in new[] { "ECU", "PC" })
        {
            var endpoint = station[side]!.AsObject();
            if (side == "ECU") yield return endpoint;
            if (endpoint["Additional"] is not JsonArray list) continue;
            foreach (var op in list)
                if ((side == "PC") == ((string?)op!["Type"] == "Notification")) yield return op.AsObject();
        }
    }

    public IEnumerable<string> Changes() => Compare(baseline, Stations, "$");
    static IEnumerable<string> Compare(JsonNode? before, JsonNode? after, string path)
    {
        if (before is JsonObject a && after is JsonObject b)
        {
            foreach (var key in a.Select(x => x.Key).Union(b.Select(x => x.Key)))
            {
                if (!a.ContainsKey(key) || !b.ContainsKey(key))
                    yield return $"{path}.{key}   {Show(a, key)} → {Show(b, key)}";
                else foreach (var diff in Compare(a[key], b[key], $"{path}.{key}")) yield return diff;
            }
        }
        else if (before is JsonArray x && after is JsonArray y)
        {
            for (int i = 0; i < Math.Max(x.Count, y.Count); i++)
                foreach (var diff in Compare(i < x.Count ? x[i] : null, i < y.Count ? y[i] : null, $"{path}[{i}]"))
                    yield return diff;
        }
        else if (!JsonNode.DeepEquals(before, after))
            yield return $"{path}   {before?.ToJsonString(Pretty) ?? "—"} → {after?.ToJsonString(Pretty) ?? "—"}";

        static string Show(JsonObject obj, string key) =>
            obj.ContainsKey(key) ? obj[key]?.ToJsonString(Pretty) ?? "null" : "—";
    }

    public string? Save(string path)
    {
        path = Path.GetFullPath(path);
        var text = Stations.ToJsonString(Pretty) + Environment.NewLine;
        Station.Parse(text);
        bool replace = string.Equals(FileName, path, StringComparison.OrdinalIgnoreCase);
        string? backup = null;
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new StreamWriter(File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                writer.Write(text);
            if (replace)
            {
                if (!File.Exists(path) || File.ReadAllText(path) != originalText)
                    throw new IOException("元のファイルが外部で変更されました。別名保存して比較してください。");
                backup = path + $".{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.bak";
                File.Replace(temp, path, backup);
            }
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        FileName = path;
        originalText = text;
        baseline = (JsonArray)Stations.DeepClone();
        return backup;
    }
}


