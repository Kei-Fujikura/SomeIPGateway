using System.Reflection;
using System.Text.Json.Nodes;
using SomeIP.Core;

namespace SomeIP.Editor;

internal static class EditorSchema
{
    public static ParameterInfo[] Members(Type type) => type.GetConstructors().Single().GetParameters();

    public static bool Complex(Type type) => type.IsArray || type.Assembly == typeof(Station).Assembly && !type.IsEnum;

    public static string Label(string key) => key switch
    {
        "Name" => "名前", "Simulation" => "模擬通信", "Transport" => "通信方式",
        "TimeoutMs" => "タイムアウト (ms)", "Provide" => "PC がサービス提供",
        "ExternalLoopback" => "PC 内の別ソケット", "Interface" => "NIC",
        "Address" => "IPv4 アドレス", "Port" => "ポート", "Client" => "Client ID (10進)",
        "ServiceId" => "Service ID", "MethodId" => "Method / Event ID",
        "Version" => "メジャー版", "RequestHex" => "要求・通知 HEX", "ResponseHex" => "応答 HEX",
        "Type" => "種類", "Endian" => "バイト順", "Scale" => "倍率", "Offset" => "オフセット",
        "Length" => "長さ", "LengthBytes" => "長さ領域 (byte)", "Unit" => "単位",
        "Additional" => "追加操作", "RequestFields" => "要求・通知項目", "ResponseFields" => "応答項目",
        "Fields" => "構造体の項目", "Element" => "配列の要素", "Operation" => "送信操作名",
        "Cyclic" => "周期送信", "IntervalMs" => "間隔 (ms)", "PayloadHex" => "送信 HEX",
        "Counter" => "カウンター", "ByteOffset" => "開始バイト", "BitOffset" => "開始ビット",
        "Bits" => "ビット幅", "Initial" => "初期値", "Max" => "最大値",
        "Discovery" => "SD 購読", "E2eP04" => "E2E Profile 4", "Offer" => "SD 広告",
        "EventMulticast" => "イベントのマルチキャスト", "AdditionalGroups" => "追加グループ",
        "EventIds" => "イベント ID", "AdditionalEventIds" => "追加イベント ID",
        "PC" => "PC ・先頭操作", "ECU" => "ECU ・先頭操作", _ => key
    };

    public static JsonNode Template(Type type)
    {
        if (type == typeof(Station)) return StationDocument.NewStation();
        if (type == typeof(string)) return JsonValue.Create("8001")!;
        if (type == typeof(Operation)) return JsonNode.Parse("""{"Name":"NewMethod","ServiceId":"1234","MethodId":"0002","Version":1}""")!;
        if (type == typeof(Field)) return JsonNode.Parse("""{"Name":"value","Type":"UInt8"}""")!;
        if (type == typeof(Cycle)) return JsonNode.Parse("""{"Operation":"","IntervalMs":500}""")!;
        if (type == typeof(CycleCounter)) return JsonNode.Parse("""{"ByteOffset":0}""")!;
        if (type == typeof(P04)) return JsonNode.Parse("""{"ServiceId":"1234","MethodId":"0001","Type":"Request","DataId":"00000001"}""")!;
        if (type == typeof(Discovery)) return JsonNode.Parse("""{"InstanceId":"0001","EventGroup":"0001","EventId":"8001"}""")!;
        if (type == typeof(EventGroupConfig)) return JsonNode.Parse("""{"GroupId":"0002","EventIds":["8002"]}""")!;
        if (type == typeof(GroupAddress)) return JsonNode.Parse("""{"Address":"","Port":0}""")!;
        if (type == typeof(ServiceOffer)) return JsonNode.Parse("""{"InstanceId":"0001","Multicast":""}""")!;
        throw new NotSupportedException(type.Name);
    }

    public static string[]? Choices(Type type, ParameterInfo p)
    {
        if (p.ParameterType == typeof(bool)) return ["true","false"];
        if (p.ParameterType == typeof(Kind)) return type == typeof(P04)
            ? ["Request","NoReturn","Notification","Response","Error"] : ["Request","NoReturn","Notification"];
        return p.Name switch
        {
            "Transport" => ["UDP","TCP","TCP-Listen"],
            "Endian" => ["BE","LE"],
            "Type" when type == typeof(Field) => ["UInt8","Int8","UInt16","Int16","UInt32","Int32","UInt64","Int64","Bool","Float32","Float64","Bytes","Utf8","Struct","Array"],
            _ => null
        };
    }
}
