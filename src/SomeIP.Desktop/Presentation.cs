using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using SomeIP.Core;

namespace SomeIP.Desktop;

public partial class MainWindow
{
    sealed record Report(string Title, string Value, string Note, string Detail = "", bool Problem = false);

    static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(5,100,95));
    static readonly Brush Rust = new SolidColorBrush(Color.FromRgb(152,62,18));
    static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(225,246,240));
    static readonly Brush Sand = new SolidColorBrush(Color.FromRgb(255,239,219));

    sealed record Choice(bool FromPC, Operation Op, bool Sample, bool Temporary = false)
    {
        public string Label => Sample ? Op.Name switch
        {
            "ReadTemperature" => "温度を読む",
            "ReadVersion" => "バージョンを読む",
            "SampleCommand" => "指示を送る",
            "ReadStation" => "PC の自動応答を試す",
            "TemperatureChanged" => "温度変化を通知する",
            _ => Op.Name
        } : Op.Name;

        public override string ToString() => Label == Op.Name ? Label : $"{Label}   /   {Op.Name}";
    }

    static string Display(Field[] fields, Decoded decoded)
    {
        return string.Join("    ",fields.Select(f =>
        {
            var value = decoded.Values![f.Name];
            string text = value is string str ? str : JsonSerializer.Serialize(value);
            string prefix = fields.Length == 1 && f.Unit != null ? "" : f.Name + "   ";
            return prefix + text + (f.Unit == null ? "" : " " + f.Unit);
        }));
    }

    static Report Response(Choice c, Packet packet, double ms)
    {
        var hex = Convert.ToHexString(packet.Payload);
        var detail = $"{c.Op.Name}   {packet.Type}   RC 0x{packet.Code:X2}   {ms:F1} ms\n受信 HEX   {(hex.Length == 0 ? "本文なし" : hex)}";
        if (packet.Type != Kind.Response || packet.Code != 0)
            return new(c.Label, $"エラー応答   0x{packet.Code:X2}", "返事が届きました。製品仕様で応答コードと要求の条件を確認してください。", detail, true);
        var fields = c.Op.ResponseFields;
        var decoded = PayloadCodec.Decode(fields, packet.Payload);
        if (decoded.Error != null)
            return new(c.Label, "値を読み取れません", "応答の長さやデータ形式を設定と照合してください。", detail+"\n"+decoded.Error,true);
        var value = decoded.Values != null ? Display(fields!,decoded) : "正常応答";
        if (value.Length == 0) value = "正常応答（空の値）";
        var note = decoded.Values != null ? "正常応答を受信しました。表示値は設定の型と倍率で換算しています。"
            : "正常応答を受信しました。本文の意味は製品の通信仕様で確認してください。";
        if (fields is [{ Type: "Int16", Endian: "BE", Offset: 0 } field] && decoded.Values != null && packet.Payload.Length == 2)
        {
            var raw = System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(packet.Payload);
            note = $"正常応答を受信しました。{hex[..2]} {hex[2..]} は整数で {raw}。倍率 {field.Scale} を掛けた値です。";
        }
        return new(c.Label, value, note, detail);
    }

    void TabChanged(object sender, RoutedEventArgs e)
    {
        if (e.Source != Tabs || selected == null) return;
        if (LogTab.IsSelected && Follow.IsChecked == true && Trace.Items.Count>0)
            Trace.ScrollIntoView(Trace.Items[Trace.Items.Count-1]);
        Refresh();
    }

    void Restore(object sender, RoutedEventArgs e)
    {
        if (Actions.SelectedItem is Choice c) Payload.Text = c.Op.RequestHex;
    }

    void InputChanged(object sender, RoutedEventArgs e)
    {
        if (selected != null && Actions.SelectedItem is Choice c) UpdateInput(selected,c);
    }

    void UpdateInput(Lane l, Choice c)
    {
        bool valid = true;
        string message;
        bool warning = false;
        try
        {
            var bytes = Operation.Hex(Payload.Text);
            int max = l.Spec.Limit(c.Op,c.Op.Type);
            if (bytes.Length > max)
            {
                valid = false;
                message = $"本文は {max} バイト以内にしてください。";
            }
            else
            {
                message = bytes.Length == 0 ? "本文なし  ·  入力は不要です" :
                    $"{bytes.Length} バイト  ·  HEX  " + Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length,12))) + (bytes.Length>12 ? "…" : "");
                if (c.Op.RequestFields != null)
                {
                    var parsed = PayloadCodec.Decode(c.Op.RequestFields, bytes);
                    if (parsed.Error != null)
                    {
                        warning = true;
                        message += "   設定の型や長さと一致しません。";
                    }
                    else if (parsed.Values != null && bytes.Length <= 32)
                        message += "   " + Display(c.Op.RequestFields!,parsed);
                }
            }
        }
        catch (FormatException)
        {
            valid = false;
            message = "0～9、A～F を 2 桁ずつ入力してください。例　00 FD";
        }
        InputNote.Text = message;
        InputNote.Foreground = valid && !warning ? Teal : Rust;
        Send.IsEnabled = valid && l.Link?.PC.Healthy == true && l.Work == null;
        if (!valid || warning) InputPanel.IsExpanded = true;
    }

    void ShowEvent(Lane l)
    {
        if (l.Spec.Discovery is not {} discovery) return;
        var sub = l.Sub;
        ShowOffers(l);
        Groups.Text = $"対象  {string.Join("、",discovery.Groups(l.Spec).Select(g => $"{g.Key:X4}  {string.Join(", ",g.Value.Select(o=>o.Name))}"))}    /    インスタンス {discovery.InstanceId}";
        SdStatus.Text = $"{sub?.Status ?? "未購読"}    通知 {sub?.Count ?? 0} 件";
        if (sub?.LastNotification == null)
        {
            EventValue.Text = sub?.Active == true ? "最初の通知を待っています" : "受信データなし";
            return;
        }
        var lines = new List<string>();
        foreach (var op in discovery.Groups(l.Spec).Values.SelectMany(group=>group).DistinctBy(o=>o.Service.Method))
        {
            if (!sub.TryGetLatest(op.Service.Method,out var packet) || packet==null) continue;
            var decoded = PayloadCodec.Decode(op.RequestFields,packet.Payload);
            string value = decoded.Values != null ? Display(op.RequestFields!,decoded) : decoded.Error ?? "";
            lines.Add($"最終受信    {op.Name}    {value}    HEX {Convert.ToHexString(packet.Payload)}");
        }
        EventValue.Text=string.Join("\n",lines);
    }

    void ShowCycles(Lane lane)
    {
        var s=lane.Spec;
        var cycles=s.Cyclic ?? [];
        var states=lane.Link?.Senders.Select(x=>x.State).ToArray() ?? [];
        bool error=states.Any(x=>x.Error!=null);
        string summary=states.Length==0 ? $"周期送信 {cycles.Length} 件" :
            $"周期送信  計 {states.Sum(x=>x.Sent)} 回"+(error ? "（停止あり）" : "");
        Methods.Text=$"PC 自動応答 {(!s.ClientOnly && (s.Simulation || s.Provide) ? "あり" : "なし")}   {summary}";
        Methods.Foreground=error ? Rust : Teal;
        Methods.ToolTip=cycles.Length==0 ? null : string.Join("\n",states.Length==0
            ? cycles.Select(x=>$"{x.Operation}    {x.IntervalMs} ms    通信開始で自動送信")
            : states.Select(x=>$"{x.Operation}    {x.IntervalMs} ms    {x.Sent} 回    {x.LastPayloadHex}    {x.Error}"));
    }

    void Refresh()
    {
        Manual.IsEnabled = selected is {Work:null} && Actions.Items.Count>0;
        LoadConfig.IsEnabled = lanes.All(x => x.Link == null && x.Work == null);
        Toggle.IsEnabled = selected != null;
        Send.IsEnabled = false;
        if (selected is not { } l)
        {
            Hint.Text = "「設定を開く」から通信設定ファイルを選んでください。";
            return;
        }
        var s = l.Spec;
        bool active = l.Link != null;
        bool ok = l.Link?.PC.Healthy == true;
        bool busy = l.Work != null;
        Toggle.Content = busy ? "取消" : active ? "通信停止" : "通信開始";
        Toggle.Background = active || busy ? Rust : Teal;
        Actions.IsEnabled = InputPanel.IsEnabled = !busy;
        string mode = s.Simulation ? "模擬 ECU" : s.ExternalLoopback ? "外部アプリ" : "実機";
        Status.Text = mode + "   /   " + s.Transport;
        Status.Foreground = s.Simulation ? Teal : Rust;
        Badge.Background = s.Simulation ? Mint : Sand;
        var running = lanes.Where(x=>x.Link!=null).Select(x=>x.Name).ToArray();
        Running.Text = (busy ? "処理中" : !active ? "停止中" : !ok ? "切断" : "通信中") + (running.Length>0 ? $"    ·    稼働 {running.Length} 台" : "");
        Running.ToolTip = string.Join("、",running);
        Selector.ToolTip = s.Name;
        string pc = s.Simulation && s.Transport == "TCP" ? s.PC.Address + ":auto" : s.PC.Socket.ToString();
        string ecu = s.Simulation && s.Transport == "TCP-Listen" ? s.ECU.Address + ":auto" : s.ECU.Socket.ToString();
        Route.Text = $"PC  {pc}   ↔   ECU  {ecu}";
        Route.ToolTip = Route.Text;
        ShowCycles(l);
        SdPanel.Visibility = s.Discovery == null ? Visibility.Collapsed : Visibility.Visible;
        if (s.Discovery == null && SdPanel.IsSelected) OperationTab.IsSelected = true;
        Subscribe.IsEnabled = ok && !busy;
        Subscribe.Content = l.Sub is { Finished: false } ? "購読停止" : "探索・購読";
        ShowEvent(l);

        var c = Actions.SelectedItem as Choice;
        if (c != null)
        {
            Physical.Visibility = c.Op.RequestFields is { Length: > 0 } defs && defs.All(f=>f.Type is not ("Struct" or "Array"))
                ? Visibility.Visible : Visibility.Collapsed;
            bool answer = c.Op.Type == Kind.Request;
            Direction.Text = (c.FromPC ? "PC → ECU" : "ECU → PC") +
                (answer ? "    /    返事を待つ" : c.Op.Type==Kind.Notification ? "    /    通知を送る" : "    /    返事なし");
            Description.Text = c.Temporary ? "一時設定です。次の送信には下の本文を使います。" : c.Sample && c.Op.Name=="ReadTemperature" ? "模擬 ECU に現在の温度を問い合わせます。" :
                answer ? $"要求を 1 回送り、最大 {s.TimeoutMs} ms 待ちます。" : "1 回だけ送ります。相手からの返事はありません。";
            if (!string.IsNullOrWhiteSpace(c.Op.Hint)) Description.Text = c.Op.Hint;
            Direction.ToolTip = Description.Text;
            Identifiers.Text = $"サービス {c.Op.ServiceId}   {(c.Op.Type==Kind.Notification ? "イベント" : "メソッド")} {c.Op.MethodId}   版 {c.Op.Version}\n送信本文（16 進数、ヘッダーを除く）";
            Actions.ToolTip = c.Op.ToString();
            Send.Content = answer ? "要求を送る" : c.Op.Type==Kind.Notification ? "通知を送る" : "指示を送る";
            UpdateInput(l,c);
        }
        else
        {
            Direction.Text = "送信操作なし";
            Description.Text = "「通知の受信」で購読できます。";
            InputNote.Text = Identifiers.Text = "";
            InputPanel.IsEnabled = false;
            InputPanel.IsExpanded = false;
        }

        var r = active && !ok ? new Report("接続状態","通信が切れました","停止してから再開してください。","",true) : l.Last;
        OutcomeCard.Background = r?.Problem==true ? Sand : r==null ? Brushes.AliceBlue : Mint;
        Outcome.Text = r?.Title ?? (busy ? l.Output : ok ? "送信準備ができました" : "通信は停止しています");
        Reading.Text = r?.Value ?? "応答は未確認です";
        Reading.Foreground = r?.Problem==true ? Rust : r==null ? Brushes.SlateGray : Teal;
        Explanation.Text = r?.Note ?? (ok ? "通信開始だけでは、相手が応答できるかは分かりません。" :
            s.Simulation ? "この PC 内の模擬 ECU を使います。機器やケーブルは不要です。" : "設定した通信先と、開始時に自動送信する内容を確認してください。");
        Result.Text = r?.Detail ?? "";
        Hint.Text = !busy && r?.Problem==true && !OperationTab.IsSelected ? "通信操作の結果欄を確認してください。  " + r.Note :
            LogTab.IsSelected ? "TX・RX の行を選ぶと電文の意味が下に出ます。「末尾を追う」で自動スクロールを再開できます。" :
            busy ? l.Output :
            active && !ok ? "「通信停止」を押し、接続先を確認してから再開してください。" :
            !active ? (r?.Problem==true ? r.Note : "検査台と接続先を確認し、「通信開始」を押してください。" + (s.Cyclic?.Length>0 ? " 開始時に周期送信も始まります。" : "")) :
            SdPanel.IsSelected ? (l.Sub is {Finished:false} ? "「購読停止」で通知の受信だけを終了できます。" : "「探索・購読」で通知の受信を申し込みます。") :
            c==null && s.Discovery!=null ? "「通知の受信」タブで「探索・購読」を押してください。" :
            !Send.IsEnabled ? "送る内容を確認してください。" :
            r==null ? $"「{Send.Content}」を押し、右側の結果を確認してください。" :
            "操作を続けるか「通信停止」で終了します。台を切り替えても通信は続きます。";
        Hint.ToolTip = Hint.Text;
    }
}
