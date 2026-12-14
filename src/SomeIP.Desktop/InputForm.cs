using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SomeIP.Core;

namespace SomeIP.Desktop;

public partial class MainWindow
{
    void SaveTemplate(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter="Excel ブック|*.xlsx",FileName="MyProduct.xlsx" };
        if (dialog.ShowDialog(this)!=true) return;
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory,"Communication.xlsx"),dialog.FileName,false);
            MessageBox.Show(this,"Excel で編集して保存し、全台を停止して「設定を開く」から読み込んでください。","ひな形を保存しました");
        }
        catch (IOException ex) { MessageBox.Show(this,"別の名前で保存してください。\n"+ex.Message); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(this,ex.Message); }
    }

    internal void SetDraft(Operation op)
    {
        if (selected is not {Work:null} lane) return;
        lane.Draft = new Choice(true,op,false,true);
        Actions.ItemsSource = lane.Choices;
        Actions.SelectedIndex = Actions.Items.Count-1;
        InputPanel.IsExpanded = true;
    }

    void PrepareManual(object sender, RoutedEventArgs e)
    {
        if (selected is not {Work:null} lane) return;
        var choice = Actions.SelectedItem as Choice;
        var op = choice is {FromPC:true,Op.Type:Kind.Request or Kind.NoReturn} ? choice.Op : lane.Spec.ECU.Operations[0];
        var form = new InputForm(this,"単発送信の準備",$"{lane.Name}  →  {lane.Spec.ECU.Socket}  /  {lane.Spec.Transport}\nこの画面では送信しません。適用後に内容を確認して送ります。");
        var service = form.Add("サービス ID（16 進）",op.ServiceId);
        var method = form.Add("メソッド ID（16 進）",op.MethodId);
        var version = form.Add("メジャー版（10 進）",op.Version.ToString());
        var kind = new ComboBox { ItemsSource=new[]{"返事を待つ  /  Request","一方向  /  NoReturn"},SelectedIndex=op.Type==Kind.NoReturn ? 1 : 0 };
        form.Row("通信の種類",kind);
        var hex = form.Add("本文 HEX（省略可）",choice?.Op==op ? Payload.Text : op.RequestHex);
        Operation? draft=null;
        if (form.Apply(() => draft=BuildDraft(lane.Spec,service.Text,method.Text,version.Text,kind.SelectedIndex==1,hex.Text)))
            SetDraft(draft!);
    }

    internal static Operation BuildDraft(Station station,string service,string method,string major,bool oneWay,string body)
    {
        static string Id(string text,int max,string label)
        {
            text=text.Trim();
            if (text.StartsWith("0x",StringComparison.OrdinalIgnoreCase)) text=text[2..];
            if (text.Length is <1 or >4 || !ushort.TryParse(text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var id) || id>max)
                throw new FormatException($"{label} は 0000～{max:X4} の 16 進数です。");
            return id.ToString("X4");
        }
        string sid=Id(service,65534,"サービス ID"), mid=Id(method,32767,"メソッド ID");
        if (!byte.TryParse(major,out var version)) throw new FormatException("版は 0～255 の整数です。");
        var type=oneWay ? Kind.NoReturn : Kind.Request;
        byte[] bytes;
        try { bytes=Operation.Hex(body); }
        catch (FormatException) { throw new FormatException("本文は 16 進 2 桁ずつ入力してください。例　04 E2"); }
        var known=station.ECU.Operations.FirstOrDefault(o=>o.Service.Id==Convert.ToUInt16(sid,16) &&
            o.Service.Method==Convert.ToUInt16(mid,16) && o.Version==version && o.Type==type);
        var draft=new Operation($"単発  {sid} / {mid}  v{version}",sid,mid,version,Type:type,RequestHex:Convert.ToHexString(bytes),
            RequestFields:known?.RequestFields,ResponseFields:known?.ResponseFields);
        if(bytes.Length>station.Limit(draft,type)) throw new FormatException("本文が送信上限を超えています。");
        return draft;
    }

    void EditValues(object sender, RoutedEventArgs e)
    {
        if (Actions.SelectedItem is not Choice c || c.Op.RequestFields is not {Length:>0} fields) return;
        var form=new InputForm(this,"値で入力",c.Label+"\n倍率とバイト順を適用して本文を作ります。数値の小数点には . を使います。");
        Dictionary<string,object>? values=null;
        try { values=PayloadCodec.Decode(fields,Operation.Hex(Payload.Text)).Values; }
        catch(FormatException) { /* Allow replacing malformed HEX. */ }
        var edits=new Dictionary<string,TextBox>();
        foreach (var f in fields)
        {
            string label=f.Name+(f.Unit==null ? "" : " ("+f.Unit+")")+"  "+(f.Type=="Bool" ? "true / false" : f.Type);
            edits[f.Name]=form.Add(label,Convert.ToString(values?.GetValueOrDefault(f.Name),CultureInfo.InvariantCulture) ?? "");
        }
        string hex="";
        if (form.Apply(()=>hex=EncodeValues(fields,edits.ToDictionary(e=>e.Key,e=>e.Value.Text)))) Payload.Text=hex;
    }

    internal static string EncodeValues(Field[] fields,Dictionary<string,string> inputs)
    {
        var map=new Dictionary<string,object>();
        foreach(var f in fields)
        {
            var text=inputs[f.Name];
            map[f.Name]=f.Type switch
            {
                "Bytes" or "Utf8"=>text,
                "Bool" when bool.TryParse(text,out var flag)=>flag,
                "Bool"=>throw new FormatException($"{f.Name} は true / false で入力してください。"),
                "Float32" or "Float64" when double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var number) && double.IsFinite(number)=>number,
                _ when decimal.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)=>value,
                _=>throw new FormatException($"{f.Name} は数値で入力してください。")
            };
        }
        return Convert.ToHexString(PayloadCodec.Encode(fields,JsonSerializer.SerializeToElement(map)));
    }

    sealed class InputForm : Window
    {
        readonly StackPanel entries=new();
        readonly TextBlock error=new(){Foreground=Brushes.Maroon,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)};
        readonly Button apply=new(){Content="送信内容に反映",Padding=new(14,7,14,7)};
        public InputForm(Window owner,string title,string intro)
        {
            Owner=owner;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            Title=title;
            Width=540; Height=440; MinWidth=450; MinHeight=300;
            FontFamily=owner.FontFamily; FontSize=14;
            var panel=new DockPanel{Margin=new(18)};
            var footer=new StackPanel();
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            buttons.Children.Add(new Button{Content="キャンセル",IsCancel=true,Padding=new(12,7,12,7),Margin=new(0,0,8,0)});
            buttons.Children.Add(apply);
            footer.Children.Add(error);
            footer.Children.Add(buttons);
            DockPanel.SetDock(footer,Dock.Bottom);
            panel.Children.Add(footer);
            entries.Children.Add(new TextBlock{Text=intro,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,10)});
            panel.Children.Add(new ScrollViewer{Content=entries,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            Content=panel;
        }
        public void Row(string label,Control control)
        {
            var row=new DockPanel{Margin=new(0,4,0,4)};
            row.Children.Add(new TextBlock{Text=label,Width=200,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
            control.MinHeight=32;
            control.VerticalContentAlignment=VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(control,label);
            row.Children.Add(control);
            entries.Children.Add(row);
        }
        public TextBox Add(string label,string text)
        {
            var box=new TextBox{Text=text,Padding=new(5),HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
            Row(label,box);
            return box;
        }
        public bool Apply(Action action)
        {
            apply.Click+=(_,_)=>{
                try { action(); DialogResult=true; }
                catch(Exception ex) when(ex is FormatException or ArgumentException or OverflowException or InvalidOperationException)
                { error.Text=ex.Message; }
            };
            return ShowDialog()==true;
        }
    }
}
