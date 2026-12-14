using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace SomeIP.Core;

public record ImportPreview(string Structure, string Report, Station[] Stations)
{
    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var name in new[] { "structure.txt", "report.txt", "stations.json" })
            if (File.Exists(Path.Combine(directory, name)))
                throw new IOException($"既存の {name} があります。新しい出力先を指定してください。");
        void Write(string name, string content)
        {
            using var writer = new StreamWriter(File.Open(Path.Combine(directory, name), FileMode.CreateNew), Encoding.UTF8);
            writer.Write(content);
        }
        Write("structure.txt", Structure);
        Write("report.txt", Report);
        if (Stations.Length == 0) return;
        Write("stations.json", JsonSerializer.Serialize(Stations, new JsonSerializerOptions
        {
            WriteIndented = true, IgnoreReadOnlyProperties = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        }));
    }
}

public static class XmlImport
{
    private static IEnumerable<XElement> Children(XElement parent, string tag) =>
        parent.Elements(parent.Name.Namespace + tag);

    private static string Value(XElement parent, string tag)
    {
        var items = Children(parent, tag).Take(2).ToArray();
        return items.Length == 1 && !items[0].HasElements ? items[0].Value.Trim() : "";
    }

    private static bool Number(string value, out ushort id) =>
        value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ushort.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id)
            : ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id);

    private static string ArPath(XElement item) => "/" + string.Join("/", item.AncestorsAndSelf()
        .Reverse().Select(x => Value(x, "SHORT-NAME")).Where(x => x.Length > 0));

    public static ImportPreview Read(IEnumerable<string> files, XmlMapping? mapping = null)
    {
        var structure = new StringBuilder();
        var report = new StringBuilder("模擬用のみ。要求応答の区別、ペイロード、接続先、SD、周期、E2E は要確認。\n");
        var deployments = new List<XElement>();
        var mapped = new List<(string Group, string Protocol, Operation Op)>();
        var instances = new List<XElement>();
        var bindings = new List<XElement>();
        var stations = new List<Station>();
        long remaining = 128L * 1024 * 1024;
        int count = 0;
        foreach (var file in files)
        {
            if (++count > 128 || (remaining -= new FileInfo(file).Length) < 0)
                throw new InvalidDataException("一度に 128 ファイル、合計 128 MiB までです。");
            using var stream = File.OpenRead(file);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 128L * 1024 * 1024
            });
            var root = XDocument.Load(reader).Root!;
            bool ar = root.Name.LocalName == "AUTOSAR" &&
                root.Name.NamespaceName is "http://autosar.org/schema/r4.0" or "";
            var elements = root.DescendantsAndSelf();
            structure.AppendLine($"#{count}  {root.Name.LocalName}  {(mapping != null ? "独自 XML 設定" : ar ? "AUTOSAR 候補" : "一般 XML / 未対応形式")}");
            foreach (var group in elements.GroupBy(x => (x.Parent == null ? "" : x.Parent.Name.LocalName + "/") + x.Name.LocalName).OrderBy(g => g.Key))
            {
                var attrs = group.Attributes().Where(a => !a.IsNamespaceDeclaration)
                    .Select(a => "@" + a.Name.LocalName).Distinct().Order();
                structure.AppendLine($"  {group.Key} ×{group.Count()} {string.Join(" ", attrs)}");
            }
            report.AppendLine($"#{count}  {Path.GetFileName(file)}");
            if (mapping != null)
            {
                mapped.AddRange(mapping.Extract(root, report));
                continue;
            }
            if (!ar)
            {
                report.AppendLine("  構造のみ。独自 XML の値は変換しません。");
                continue;
            }
            var ns = root.Name.Namespace;
            var found = root.Descendants(ns + "SOMEIP-SERVICE-INTERFACE-DEPLOYMENT").ToArray();
            deployments.AddRange(found);
            instances.AddRange(elements.Where(e => e.Name.Namespace == ns &&
                e.Name.LocalName is "PROVIDED-SOMEIP-SERVICE-INSTANCE" or "SOMEIP-PROVIDED-SERVICE-INSTANCE"));
            bindings.AddRange(root.Descendants(ns + "SOMEIP-SERVICE-INSTANCE-TO-MACHINE-MAPPING"));
            if (found.Length == 0)
                report.AppendLine("  このファイルに対応する Deployment なし。通信 ID のある別定義を確認してください。");
        }
        var byPath = deployments.GroupBy(ArPath).ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var instance in instances)
        {
            var reference = Value(instance, "SERVICE-INTERFACE-DEPLOYMENT-REF");
            var status = byPath.TryGetValue(reference, out var targets) && targets.Length == 1 ? "参照一致" : "参照未解決";
            report.AppendLine($"Instance {ArPath(instance)} ID={Value(instance, "SERVICE-INSTANCE-ID")} → {reference} ({status}、参考のみ)");
        }
        var instancePaths = instances.ToLookup(ArPath);
        foreach (var binding in bindings)
        {
            var ns = binding.Name.Namespace;
            var references = binding.Descendants(ns + "SERVICE-INSTANCE-REF").ToArray();
            report.AppendLine($"Machine {ArPath(binding)}  UDP-PORT={Value(binding, "UDP-PORT")} TCP-PORT={Value(binding, "TCP-PORT")} （参考のみ）");
            if (references.Length == 0) report.AppendLine("  Instance 参照なし");
            foreach (var reference in references)
            {
                var pathRef = reference.Value.Trim();
                var status = instancePaths[pathRef].Count() == 1 ? "参照一致" : "参照未解決";
                report.AppendLine($"  → {pathRef} （{status}）");
            }
        }
        foreach (var (path, definitions) in byPath)
        {
            var d = definitions[0];
            report.AppendLine($"\n{path}");
            var versions = Children(d, "SERVICE-INTERFACE-VERSION").ToArray();
            if (definitions.Length != 1 || Value(d, "SHORT-NAME") == "" ||
                !Number(Value(d, "SERVICE-INTERFACE-ID"), out var sid) || sid == 0xffff ||
                versions.Length != 1 || !Number(Value(versions[0], "MAJOR-VERSION"), out var major) || major > 255)
            {
                report.AppendLine("  除外。パス重複、名前、Service ID または Major Version を確認してください。");
                continue;
            }
            report.AppendLine($"  Service=0x{sid:X4} Major={major} Minor={Value(versions[0], "MINOR-VERSION")}");
            var items = new List<(string Protocol, Operation Op)>();
            foreach (var e in d.Descendants().Where(x => x.Name.Namespace == d.Name.Namespace))
            {
                string tag = e.Name.LocalName;
                if (tag == "SOMEIP-EVENT-GROUP")
                    report.AppendLine($"  EventGroup {Value(e,"SHORT-NAME")} ID={Value(e,"EVENT-GROUP-ID")} (参考のみ)");
                if (tag == "SOMEIP-FIELD-DEPLOYMENT") report.AppendLine("  Field は変換対象外です。");
                if (e.Ancestors(d.Name.Namespace + "SOMEIP-FIELD-DEPLOYMENT").Any()) continue;
                if (tag is not ("SOMEIP-METHOD-DEPLOYMENT" or "SOMEIP-EVENT-DEPLOYMENT")) continue;
                bool notification = tag == "SOMEIP-EVENT-DEPLOYMENT";
                string name = Value(e, "SHORT-NAME"), protocol = Value(e, "TRANSPORT-PROTOCOL");
                var raw = Value(e, notification ? "EVENT-ID" : "METHOD-ID");
                if (!Number(raw, out var id) || name.Length == 0 || (!notification && id >= 0x8000)
                    || protocol is not ("UDP" or "TCP"))
                {
                    report.AppendLine($"  除外。名前、ID、通信方式を確認 [{name}] [{raw}] [{protocol}]");
                    continue;
                }
                if (notification && id < 0x8000)
                {
                    id |= 0x8000;
                    report.AppendLine($"  Event {name} の識別ビットを設定 ({raw} → 0x{id:X4})。要確認。");
                }
                var op = new Operation(name, sid.ToString("X4"), id.ToString("X4"), (byte)major,
                    Type: notification ? Kind.Notification : Kind.Request);
                items.Add((protocol, op));
                report.AppendLine($"  {protocol} {op}");
            }
            AddStations(items);
        }
        foreach (var batch in mapped.GroupBy(x => (x.Group, x.Op.ServiceId, x.Op.Version, x.Protocol)))
        {
            report.AppendLine($"グループ {batch.Key.Group}  Service=0x{batch.Key.ServiceId} Major={batch.Key.Version} {batch.Key.Protocol}");
            AddStations(batch.Select(x => (x.Protocol, x.Op)).ToList());
        }

        void AddStations(List<(string Protocol, Operation Op)> items)
        {
            if (items.Count == 0) report.AppendLine("  変換可能な Method / Event なし。");
            if (items.DistinctBy(x => x.Op.MethodId).Count() != items.Count ||
                items.DistinctBy(x => x.Op.Name).Count() != items.Count)
            {
                report.AppendLine("  名前または ID 重複のためこのグループを除外。");
                return;
            }
            foreach (var group in items.GroupBy(x => x.Protocol))
            {
                var first = group.FirstOrDefault(x => x.Op.Type == Kind.Request).Op;
                if (first == null)
                {
                    report.AppendLine($"  {group.Key} は Request がないため一覧のみ。");
                    continue;
                }
                int n = stations.Count + 1;
                if (n > 15000) throw new InvalidDataException("設定数が上限を超えました。");
                var pc = new Endpoint("127.0.0.1", 33999 + 2*n, 1, "0001", "0001", 1, "", Name: "Placeholder");
                var ecu = new Endpoint("127.0.0.1", 34000 + 2*n, 2, first.ServiceId, first.MethodId,
                    first.Version, first.ResponseHex, group.Select(x => x.Op).Except([first]).ToArray(), first.Name, first.RequestFields, first.ResponseFields, first.RequestHex);
                stations.Add(new Station($"IMPORT-{n:D2}", true, pc, ecu, group.Key));
                report.AppendLine($"  {stations[^1].Name}  {group.Key}  先頭の操作 {first.Name}");
            }
        }
        return new(structure.ToString(), $"模擬設定 {stations.Count} 件\n" + report, stations.ToArray());
    }
}



