using System.Windows;
using System.Windows.Controls;
using SomeIP.Desktop;

class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        var w = new MainWindow();
        T Control<T>(string name) => (T)w.FindName(name);
        async Task Capture(string name, int width=940, int height=600)
        {
            if(args.Length==0) return;
            w.Width=width;
            w.Height=height;
            await Task.Delay(160);
            w.UpdateLayout();
            var root=(FrameworkElement)w.Content;
            if(Control<TabItem>("OperationTab").IsSelected)
            {
                var send=Control<Button>("Send");
                var bottom=send.TranslatePoint(new Point(0,send.ActualHeight),root).Y;
                if(!send.IsVisible || send.ActualHeight<28 || bottom>Control<TextBlock>("Hint").TranslatePoint(new Point(),root).Y)
                    throw new Exception("Send clipped");
            }
            var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(root);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            System.IO.Directory.CreateDirectory(args[0]);
            using var file=System.IO.File.Create(System.IO.Path.Combine(args[0],name+".png"));
            encoder.Save(file);
        }
        void Click(string name)
        {
            var b = Control<Button>(name);
            if (!b.IsEnabled) throw new Exception(name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task WaitFor(Func<bool> done)
        {
            for (int i = 0; i < 300 && !done(); i++) await Task.Delay(10);
            if (!done()) throw new Exception(Control<TextBlock>("Result").Text);
        }
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args.Length>0)
                {
                    w.ShowInTaskbar=false; w.ShowActivated=false; w.Left=-5000; w.Top=-5000;
                    w.Show();
                }
                if (Control<ComboBox>("Actions").SelectedIndex!=1 || Control<Button>("Send").IsEnabled) throw new Exception("initial selection");
                await Capture("Start");
                for (int i = 0; i < 2; i++)
                {
                    Control<ComboBox>("Selector").SelectedIndex = i;
                    if (!Control<TextBlock>("Status").Text.Contains("模擬")) throw new Exception("simulation required");
                    Click("Toggle");
                    await WaitFor(() => Control<Button>("Send").IsEnabled);
                    Control<TextBox>("Payload").Text="F";
                    if(Control<Button>("Send").IsEnabled) throw new Exception("odd hex");
                    Control<TextBox>("Payload").Text="";
                    Control<Expander>("InputPanel").IsExpanded=false;
                    foreach (var (idx, expected) in new[] { (1, "00FD"), (4, i == 0 ? "A001" : "A002"), (2, "SampleCommand  送信済み"), (3, "TemperatureChanged  送信済み") })
                    {
                        Control<ComboBox>("Actions").SelectedIndex = idx;
                        Click("Send");
                        await WaitFor(() => Control<TextBlock>("Result").Text.Contains(expected));
                        Console.WriteLine(Control<TextBlock>("Result").Text);
                        if(idx==1)
                        {
                            if(Control<TextBlock>("Reading").Text!="25.3 °C") throw new Exception("temperature");
                            if(i==0) { await Capture("Temperature"); await Capture("Compact",740,500); }
                        }
                        if(idx==3 && i==0) await Capture("Notification");
                    }
                }
                Control<ComboBox>("Selector").SelectedIndex = 2;
                if (!Control<TextBlock>("Status").Text.Contains("模擬")) throw new Exception("simulation required");
                Click("Toggle");
                Control<TabItem>("SdPanel").IsSelected=true;
                Click("Subscribe");
                await WaitFor(() => Control<TextBlock>("SdStatus").Text.Contains("通知 1 件"));
                Console.WriteLine(Control<TextBlock>("SdStatus").Text);
                if (!Control<TextBlock>("EventValue").Text.Contains("25.4 °C")) throw new Exception("event value");
                if (!Control<TextBlock>("OfferDetails").Text.Contains("127.0.0.1:32003")) throw new Exception("service endpoint");
                Control<Expander>("OfferInfo").IsExpanded=true;
                await Capture("Events");
                Control<TabItem>("SdPanel").IsSelected=true;
                Click("Subscribe");
                await WaitFor(() => Control<TextBlock>("SdStatus").Text.Contains("未購読"));
                if (Control<Expander>("OfferInfo").Visibility!=Visibility.Collapsed) throw new Exception("stale service");
                Click("Toggle");
                Control<ComboBox>("Selector").SelectedIndex=0;
                if(!Control<TabItem>("OperationTab").IsSelected) throw new Exception("tab fallback");
                if(Control<TextBox>("Payload").Text!="00FE") throw new Exception("lost payload");
                Control<TabItem>("LogTab").IsSelected=true;
                var trace=Control<ListBox>("Trace");
                void Inspect(string prefix, params string[] snippets)
                {
                    var row=trace.Items.Cast<object>().First(x=>x.ToString()!.Contains(prefix));
                    trace.SelectedItem=row;
                    trace.ScrollIntoView(row);
                    var meaning=Control<TextBlock>("TraceDetail").Text;
                    foreach(var snippet in snippets)
                        if(!meaning.Contains(snippet)) throw new Exception($"Missing {snippet} in {meaning}");
                    if(Control<CheckBox>("Follow").IsChecked==true) throw new Exception("trace auto follow");
                }
                Inspect("SD  RX OfferService","ST-03","インスタンス 0001","TTL 6 秒");
                Inspect("PC   TX  Request","要求","メソッド 0002","本文なし");
                Inspect("PC   RX  Response","ST-01","正常応答","25.3 °C","Session");
                await Capture("Trace");
                await Capture("SmallTrace",740,500);
                Control<CheckBox>("Follow").IsChecked=true;
                if(trace.SelectedItem!=null || Control<ScrollViewer>("DetailPanel").Visibility!=Visibility.Collapsed)
                    throw new Exception("resume trace");
                Click("Toggle");
                Control<ComboBox>("Selector").SelectedIndex=1;
                Click("Toggle");
                await WaitFor(()=>Control<Button>("LoadConfig").IsEnabled);
                var workbook=System.IO.Path.Combine(AppContext.BaseDirectory,"Communication.xlsx");
                var bench=SomeIP.Core.Station.Load(workbook).Single();
                if(!bench.Simulation) throw new Exception("simulation only");
                w.LoadFile(workbook);
                if(Control<ScrollViewer>("DetailPanel").Visibility!=Visibility.Collapsed) throw new Exception("stale trace details");
                if(Control<ComboBox>("Actions").Items.Count!=4) throw new Exception("Excel actions");
                Click("Toggle");
                await WaitFor(()=>Control<Button>("Send").IsEnabled);
                Click("Send");
                await WaitFor(()=>Control<TextBlock>("Result").Text.Contains("04E2"));
                Console.WriteLine("Excel voltage "+Control<TextBlock>("Reading").Text);
                await Capture("Voltage");
                Control<ComboBox>("Actions").SelectedIndex=2;
                var target=bench.Outbound.Single(x=>x.Name=="SetTarget");
                string hex=MainWindow.EncodeValues(target.RequestFields!,new() {["target"]="20.5",["enabled"]="true"});
                if(hex!="CD0001")throw new Exception("encode");
                Control<TextBox>("Payload").Text=hex;
                Click("Send");
                await WaitFor(()=>Control<TextBlock>("Result").Text.Contains("SetTarget"));
                await Capture("Target",980,670);
                w.SetDraft(MainWindow.BuildDraft(bench,"5001","0011","1",false,""));
                Click("Send");
                await WaitFor(()=>Control<TextBlock>("Reading").Text=="25.3 °C");
                await Capture("Manual",980,670);
                w.SetDraft(MainWindow.BuildDraft(bench,"5001","0111","1",false,""));
                Click("Send");
                await WaitFor(()=>Control<TextBlock>("Reading").Text.Contains("0x03"));
                Control<TabItem>("LogTab").IsSelected=true;
                Inspect("PC   RX  Error","メソッド不明","0111");
                Click("Toggle");
                await WaitFor(()=>Control<Button>("LoadConfig").IsEnabled);
                Console.WriteLine("Excel, typed input and manual request OK");
                var periodic=System.IO.Path.Combine(AppContext.BaseDirectory,"Periodic.xlsx");
                if(!SomeIP.Core.Station.Load(periodic).Single().Simulation) throw new Exception("simulation required");
                w.LoadFile(periodic);
                if(Control<ComboBox>("Actions").Items.Count!=5) throw new Exception("events are not send actions");
                Click("Toggle");
                await WaitFor(()=>Control<Button>("Subscribe").IsEnabled);
                Control<TabItem>("SdPanel").IsSelected=true;
                Click("Subscribe");
                await WaitFor(()=>Control<TextBlock>("EventValue").Text.Contains("25.4 °C") &&
                    Control<TextBlock>("EventValue").Text.Contains("12.50 V"));
                await WaitFor(()=>trace.Items.Cast<object>().Any(x=>x.ToString()!.EndsWith("A12A")));
                Console.WriteLine(Control<TextBlock>("EventValue").Text);
                await Capture("Periodic",740,500);
                Click("Subscribe");
                await WaitFor(()=>Control<TextBlock>("SdStatus").Text.Contains("未購読"));
                Click("Toggle");
                await WaitFor(()=>Control<Button>("LoadConfig").IsEnabled);
                var listen=System.IO.Path.Combine(AppContext.BaseDirectory,"ListenOnly.xlsx");
                if(!SomeIP.Core.Station.Load(listen).Single().Simulation) throw new Exception("simulation required");
                w.LoadFile(listen);
                if(!Control<TabItem>("SdPanel").IsSelected || Control<ComboBox>("Actions").Items.Count!=0)
                    throw new Exception("notification only");
                Click("Toggle");
                await WaitFor(()=>Control<Button>("Subscribe").IsEnabled);
                if(Control<Button>("Send").IsEnabled) throw new Exception("unexpected request");
                Click("Subscribe");
                await WaitFor(()=>Control<TextBlock>("EventValue").Text.Contains("25.4 °C") &&
                    Control<TextBlock>("EventValue").Text.Contains("12.50 V"));
                await Capture("ListenOnly",740,500);
                Console.WriteLine("Notification-only OK");
                Click("Toggle");
                await WaitFor(()=>Control<Button>("LoadConfig").IsEnabled);
                if(args.Length>0) w.Close();
                app.Shutdown(0);
            }
            catch (Exception e) { Console.WriteLine(e); app.Shutdown(1); }
        };
        return app.Run();
    }
}
