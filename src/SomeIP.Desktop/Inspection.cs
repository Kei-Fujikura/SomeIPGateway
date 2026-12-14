using System.Windows;
using System.Windows.Controls;
using SomeIP.Core;

namespace SomeIP.Desktop;

public partial class MainWindow
{
    // Store the station with the line. The user may inspect other lanes after switching.
    sealed record TraceLine(Station Station, string Text, string Time)
    {
        public override string ToString() => $"{Time}  {Station.Name}  {Text}";
    }

    internal static string Explain(Station station, string text)
    {
        // Only the protocol logger emits this prefix. Decode on selection, not on every send.
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || parts[0] is not ("PC" or "ECU" or "SD") || parts[1] is not ("TX" or "RX"))
            return "";
        try
        {
            string route = parts[1] == "TX" ? "送信" : "受信";
            if (parts[0]=="SD" && parts[^1].StartsWith("TTL=",StringComparison.Ordinal))
                return $"SD {route}    {parts[2]}    有効期間 {parts[^1][4..]} 秒\nこの記録には電文の HEX が含まれていません。";
            var data = Convert.FromHexString(parts[^1]);
            if (parts[0] == "SD")
            {
                var sd = SdMessage.Decode(data);
                return string.Join("\n",sd.Take(12).Select(m =>
                {
                    string name = m.Label switch
                    {
                        "FindService" => "サービスを探す",
                        "OfferService" => "サービスの提供を知らせる",
                        "StopOfferService" => "サービス提供を終了",
                        "SubscribeEventgroup" => "通知の受信を申し込む",
                        "SubscribeEventgroupAck" => "購読を承認",
                        "SubscribeEventgroupNack" => "購読を拒否",
                        "StopSubscribeEventgroup" => "購読を解除",
                        _ => m.Label
                    };
                    string detail = m.Type is SdKind.FindService or SdKind.OfferService
                        ? $"版 {m.Major}.{m.Detail}" : $"グループ {m.Detail & 0xffff:X4}";
                    return $"SD {route}   {name}   /   {m.Label}\nサービス {m.Service:X4}   インスタンス {m.Instance:X4}   {detail}   TTL {m.Ttl} 秒   {m.Endpoint}";
                })) + (sd.Count>12 ? "\n先頭 12 件を表示" : "");
            }
            var p = Packet.Decode(data);
            bool fromPc = (parts[0]=="PC") == (parts[1]=="TX");
            bool reply = p.Type is Kind.Response or Kind.Error;
            bool notification = p.Type==Kind.Notification;
            bool ownerPc = reply || notification ? fromPc : !fromPc;
            var endpoint = ownerPc ? station.PC : station.ECU;
            var op = endpoint.Operations.FirstOrDefault(o =>
                Convert.ToUInt16(o.ServiceId,16)==p.Service && Convert.ToUInt16(o.MethodId,16)==p.Method &&
                o.Version==p.Version && o.Type==(reply ? Kind.Request : p.Type));
            string meaning = p.Type switch
            {
                Kind.Request => "要求（返事を待つ）",
                Kind.NoReturn => "一方向の指示（返事なし）",
                Kind.Notification => "通知",
                Kind.Response when p.Code==0 => "正常応答",
                _ => p.Code switch
                {
                    2 => "エラー応答（サービス不明）",
                    3 => "エラー応答（メソッド不明）",
                    8 => "エラー応答（版の不一致）",
                    _ => "エラー応答"
                }
            };
            string head = $"{(fromPc ? "PC → ECU" : "ECU → PC")}    {meaning}    {op?.Name}    /    {parts[0]} 側で{route}";
            string ids = $"サービス {p.Service:X4}    {(notification ? "イベント" : "メソッド")} {p.Method:X4}    版 {p.Version}    Client {p.Client:X4}    Session {p.Session:X4}";
            string size = $"種別 0x{(byte)p.Type:X2}    RC 0x{p.Code:X2}    Length {data.Length-8}    本文 {p.Payload.Length} バイト";
            string body = p.Payload.Length==0 ? "本文なし" : "HEX "+Convert.ToHexString(p.Payload.AsSpan(0,Math.Min(32,p.Payload.Length)))+(p.Payload.Length>32 ? "…" : "");
            bool protectedFrame = station.E2eP04?.Any(rule => rule.Type==p.Type && rule.Version==p.Version &&
                Convert.ToUInt16(rule.MethodId,16)==p.Method && Convert.ToUInt16(rule.ServiceId,16)==p.Service)==true;
            if (protectedFrame) body+="    E2E P04 設定あり（生の電文）";
            else if (op!=null && p.Code==0 && p.Type!=Kind.Error && (reply ? op.ResponseFields : op.RequestFields) is {} fields)
            {
                var decoded = PayloadCodec.Decode(fields,p.Payload);
                if (decoded.Values==null) body+="    設定の型・長さと一致しません";
                else
                {
                    var value=Display(fields,decoded);
                    body+="    →    "+(value.Length>180 ? value[..180]+"…" : value);
                }
            }
            return $"{head}\n{ids}\n{size}\n{body}";
        }
        catch (FormatException) { return ""; }
    }

    void ResumeTrace(object sender,RoutedEventArgs e)
    {
        if (Trace == null) return;
        Trace.SelectedItem = null;
        if (Trace.Items.Count>0) Trace.ScrollIntoView(Trace.Items[Trace.Items.Count-1]);
    }

    void InspectTrace(object sender,SelectionChangedEventArgs e)
    {
        if (Trace.SelectedItem is not TraceLine row)
        {
            DetailPanel.Visibility=Visibility.Collapsed;
            return;
        }
        string detail=Explain(row.Station,row.Text);
        TraceDetail.Text=detail.Length==0 ? "" : row.Station.Name+"    "+detail;
        DetailPanel.Visibility=detail.Length==0 ? Visibility.Collapsed : Visibility.Visible;
        DetailPanel.ScrollToTop();
        if (detail.Length!=0) Follow.IsChecked=false;
    }

    void ShowOffers(Lane lane)
    {
        var sub=lane.Sub;
        var offers=sub?.CurrentOffers ?? [];
        bool matching=offers.Any(o=>o.Matches(lane.Spec));
        OfferInfo.Visibility=sub==null ? Visibility.Collapsed : Visibility.Visible;
        OfferInfo.Header=matching ? $"提供を確認   ·   有効なサービス {offers.Length} 件"
            : $"設定と一致する提供なし   ·   有効なサービス {offers.Length} 件";
        OfferInfo.Foreground=matching ? Teal : Rust;
        OfferInfo.IsEnabled=offers.Length>0;
        if(offers.Length==0) OfferInfo.IsExpanded=false;
        OfferDetails.Text=string.Join("\n",offers.OrderByDescending(o=>o.Matches(lane.Spec)).ThenBy(o=>o.Message.Service).Select(o=>
        {
            var m=o.Message;
            return $"{(o.Matches(lane.Spec) ? "対象" : "対象外")}    サービス {m.Service:X4}    インスタンス {m.Instance:X4}    版 {m.Major}.{m.Detail}    {m.Endpoint?.ToString() ?? "UDP 宛先なし"}    TTL {m.Ttl} 秒";
        }));
    }
}
