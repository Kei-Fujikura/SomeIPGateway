using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace SomeIP.Core;

public sealed record FieldMapping(string Rows, string Name, string Type,
    string? Endian = null, string? Scale = null, string? Offset = null, string? Length = null,
    string? Unit = null, Dictionary<string, string>? Types = null);

public sealed record XmlMapping(string Rows, string Name, string ServiceId, string MethodId,
    string Version, string Protocol, string Kind, int ServiceBase, int MethodBase,
    string? Group = null, string? ResponseHex = null, FieldMapping? RequestFields = null,
    FieldMapping? ResponseFields = null, Dictionary<string,string>? Namespaces = null,
    Dictionary<string,string>? Reference = null)
{
    public static XmlMapping Load(string path)
    {
        var map = StrictJson.Read<XmlMapping>(File.ReadAllText(path), new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        }) ?? throw new FormatException("マッピングが空です。");
        if (map.ServiceBase is not (10 or 16) || map.MethodBase is not (10 or 16))
            throw new FormatException("ServiceBase と MethodBase は 10 または 16 です。");
        return map;
    }

    private static ushort Id(string text, int radix)
    {
        if (radix == 16 && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (!ushort.TryParse(text, radix == 16 ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out var id)) throw new FormatException($"{radix} 進 ID が不正です。");
        return id;
    }

    internal IEnumerable<(string Group, string Protocol, Operation Op)> Extract(
        XElement root, StringBuilder report)
    {
        var ns = new XmlNamespaceManager(new NameTable());
        foreach (var (prefix, uri) in Namespaces ?? []) ns.AddNamespace(prefix, uri);
        string Get(XElement context, string path)
        {
            if (path.StartsWith('='))
            {
                if (string.IsNullOrWhiteSpace(path[1..])) throw new FormatException("固定値が空です。");
                return path[1..].Trim();
            }
            if (context.XPathEvaluate(path, ns) is not IEnumerable nodes || nodes is string)
                throw new FormatException($"要素または属性を指定してください [{path}]");
            var hits = nodes.Cast<object>().Take(2).ToArray();
            var value = hits switch
            {
                [XAttribute a] => a.Value,
                [XElement e] when !e.HasElements => e.Value,
                [XText t] => t.Value,
                _ => ""
            };
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException($"値が未定義、空、複数または複合要素です [{path}]");
            return value.Trim();
        }

        Field[]? Fields(XElement row, FieldMapping? spec, int limit)
        {
            if (spec == null) return null;
            var result = new List<Field>();
            foreach (var f in row.XPathSelectElements(spec.Rows, ns))
            {
                string Read(string? path, string fallback) => path == null ? fallback : Get(f, path);
                decimal Numeric(string? path, string fallback) => decimal.Parse(Read(path, fallback),
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                var type = Get(f, spec.Type);
                if (spec.Types != null && !spec.Types.TryGetValue(type, out type))
                    throw new FormatException($"型対応表に未登録 [{Get(f, spec.Type)}]");
                result.Add(new Field(Get(f, spec.Name), type, Read(spec.Endian, "BE"),
                    Numeric(spec.Scale, "1"), Numeric(spec.Offset, "0"),
                    int.Parse(Read(spec.Length, "0"), NumberStyles.None, CultureInfo.InvariantCulture),
                    spec.Unit == null ? null : Get(f, spec.Unit)));
            }
            if (result.Count == 0) throw new FormatException($"フィールドがありません [{spec.Rows}]");
            PayloadCodec.Validate(result.ToArray(), limit);
            return result.ToArray();
        }

        (string, string, Operation) ConvertRow(XElement row)
        {
            var sid = Id(Get(row, ServiceId), ServiceBase);
            var mid = Id(Get(row, MethodId), MethodBase);
            var version = byte.Parse(Get(row, Version), NumberStyles.None, CultureInfo.InvariantCulture);
            var protocol = Get(row, Protocol).ToUpperInvariant();
            var kind = Get(row, Kind) switch
            {
                "Request" => Core.Kind.Request, "NoReturn" => Core.Kind.NoReturn,
                "Notification" => Core.Kind.Notification,
                _ => throw new FormatException("Kind は Request / NoReturn / Notification です。")
            };
            if (sid == 0xffff || (mid >= 0x8000) != (kind == Core.Kind.Notification)
                || protocol is not ("UDP" or "TCP"))
                throw new FormatException("Service ID、Method ID の識別ビットまたは通信方式が不正です。");
            var limit = protocol == "UDP" ? 1392 : Packet.MaxPayload;
            var response = ResponseHex == null ? "" : Get(row, ResponseHex);
            var bytes = Operation.Hex(response);
            if (bytes.Length > limit) throw new FormatException("模擬応答が長すぎます。");
            var requestFields = Fields(row, RequestFields, limit);
            var responseFields = Fields(row, ResponseFields, limit);
            if (responseFields != null && (bytes.Length == 0 || PayloadCodec.Decode(responseFields, bytes).Error != null))
                throw new FormatException("模擬応答 ResponseHex と ResponseFields の定義を確認してください。");
            if (kind != Core.Kind.Request && (responseFields != null || bytes.Length > 0))
                throw new FormatException("応答を設定できるのは Request のみです。");
            var op = new Operation(Get(row, Name), sid.ToString("X4"), mid.ToString("X4"), version,
                response, kind, RequestFields: requestFields, ResponseFields: responseFields);
            var group = Group == null ? "" : Get(row, Group);
            foreach (var (key, path) in Reference ?? [])
                report.AppendLine($"    {key} = {Get(row, path)} （参考のみ）");
            return (group, protocol, op);
        }

        int index = 0;
        foreach (var row in root.XPathSelectElements(Rows, ns))
        {
            index++;
            (string, string, Operation) item;
            try { item = ConvertRow(row); }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                report.AppendLine($"  操作 {index} を除外。{ex.Message}");
                continue;
            }
            report.AppendLine($"  操作 {index}  {item.Item2} {item.Item3}");
            yield return item;
        }
        if (index == 0) report.AppendLine($"  対象操作なし。Rows と名前空間を確認 [{Rows}]");
    }
}


