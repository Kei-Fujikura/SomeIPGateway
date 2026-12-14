using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using SomeIP.Core;

namespace SomeIP.Desktop;

public partial class MainWindow : Window
{
    sealed class Lane(Station spec, bool bundled)
    {
        public Station Spec => spec;
        public string Name => spec.Name;
        public Connection? Link;
        public Subscription? Sub;
        public CancellationTokenSource? Work;
        public string? Input;
        public string Output = "通信停止中";
        public Report? Last;
        public int Index = bundled && spec.Simulation && spec.ECU.Operations.ElementAtOrDefault(1)?.Name=="ReadTemperature" ? 1 : 0;
        public Choice? Draft;
        public Choice[] Choices => spec.ECU.Operations.Select(o => new Choice(o.Type != Kind.Notification, o, bundled && spec.Simulation))
            .Concat(spec.PC.Operations.Select(o => new Choice(o.Type == Kind.Notification, o, bundled && spec.Simulation)))
            .Where(c => spec.ClientOnly ? c.FromPC : spec.Simulation || c.FromPC)
            .Concat(Draft is null ? [] : new[]{ Draft }).ToArray();
        public async Task StopAsync()
        {
            Work?.Cancel();
            if (Sub != null) await Sub.DisposeAsync();
            Sub = null;
            var old = Link;
            Link = null;
            if (old != null) await old.DisposeAsync();
        }
    }

    Lane[] lanes = [];
    Lane? selected;
    public MainWindow()
    {
        InitializeComponent();
        var expiry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        expiry.Tick += (_, _) =>
        {
            if (SdPanel.IsSelected && selected is { Sub: not null } lane) ShowOffers(lane);
            if (selected is { Spec.Cyclic.Length: >0 } current) ShowCycles(current);
        };
        Loaded += (_, _) => expiry.Start();
        Closed += (_, _) => expiry.Stop();
        LoadFile(Path.Combine(AppContext.BaseDirectory, "stations.json"));
        Closing += CloseAsync;
        SizeChanged += (_, _) =>
        {
            bool compact = ActualHeight < 585;
            Banner.Padding = compact ? new(16,4,16,4) : new(20,10,20,10);
            StationBand.Padding = compact ? new(16,6,16,6) : new(20,12,20,12);
            Foot.Padding = compact ? new(16,6,16,6) : new(20,10,20,10);
            SenderCard.Padding = ReceiverCard.Padding = compact ? new(12,8,12,8) : new(18,14,18,14);
            Description.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            EventNote.Visibility = Description.Visibility;

            Tabs.Padding = compact ? new(0,5,0,0) : new(0,12,0,0);
        };
    }

    internal void LoadFile(string path)
    {
        try
        {
            var next = Station.Load(path).Select(x => new Lane(x, path == Path.Combine(AppContext.BaseDirectory, "stations.json"))).ToArray();
            selected = null;
            lanes = next;
            Trace.Items.Clear();
            Selector.ItemsSource = lanes;
            Selector.SelectedIndex = 0;
            if (Actions.Items.Count==0 && selected?.Spec.Discovery!=null) SdPanel.IsSelected=true;
            else OperationTab.IsSelected = true;
            Title = "SomeIPGateway  |  " + Path.GetFileName(path);
        }
        catch (Exception ex) { MessageBox.Show("設定を読み込めません。\n" + ex.Message); }
        Refresh();
    }
    void LoadConfigClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "通信設定 (*.json;*.xlsx)|*.json;*.xlsx" };
        if (picker.ShowDialog() == true) LoadFile(picker.FileName);
    }
    void Help(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Guide.html")) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }

    void Log(Lane l, string text)
    {
        var row = new TraceLine(l.Spec,text,DateTimeOffset.Now.ToString("HH:mm:ss.fff"));
        Dispatcher.InvokeAsync(() =>
        {
            if (!lanes.Contains(l)) return;
            Trace.Items.Add(row);
            if (Trace.Items.Count > 2000) Trace.Items.RemoveAt(0);
            if (LogTab.IsSelected && Follow.IsChecked == true) Trace.ScrollIntoView(row);
            if (selected == l && (l.Link?.PC.Healthy == false || text.StartsWith("SD "))) Refresh();
        });
    }

    void SelectStation(object sender, RoutedEventArgs e)
    {
        if (selected != null) selected.Input = Payload.Text;
        selected = Selector.SelectedItem as Lane;
        if (selected == null) return;
        var draft = selected.Input;
        Actions.ItemsSource = selected.Choices;
        Actions.SelectedIndex = selected.Index;
        if (Actions.Items.Count==0 && selected.Spec.Discovery!=null)
        {
            SdPanel.Visibility=Visibility.Visible;
            SdPanel.IsSelected=true;
        }
        if (draft != null)
        {
            Payload.Text = draft;
            if (draft.Length > 0) InputPanel.IsExpanded = true;
        }
        Refresh();
    }

    void SelectAction(object sender, RoutedEventArgs e)
    {
        if (selected == null || Actions.SelectedItem is not Choice c) return;
        selected.Index = Actions.SelectedIndex;
        InputPanel.IsExpanded = c.Op.RequestHex.Length > 0 || c.Op.RequestFields != null;
        Payload.Text = c.Op.RequestHex;
        Refresh();
    }

    bool closing;
    async void CloseAsync(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (closing) return;
        e.Cancel = true;
        closing = true;
        IsEnabled = false;
        await Task.WhenAll(lanes.Select(l => l.StopAsync()));
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }

    async void ToggleSubscription(object sender, RoutedEventArgs e)
    {
        if (selected is not { Link: not null, Work: null } l || l.Spec.Discovery is not { } d) return;
        bool start = l.Sub == null || l.Sub.Finished;
        if (start && !l.Spec.Simulation && MessageBox.Show(
            $"FindService を {d.Multicast}:{d.Port} に送信し、{l.Spec.ECU.Address} のグループ {string.Join(",", d.Groups(l.Spec).Keys.Select(x => x.ToString("X4")))} を自動更新しますか？",
            "SD 購読", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        l.Output = start ? "購読を開始しています…" : "購読を停止しています…";
        using var work = new CancellationTokenSource();
        l.Work = work;
        Refresh();
        try
        {
            var old = l.Sub;
            l.Sub = null;
            if (old != null) await old.DisposeAsync();
            if (start && !closing && !work.IsCancellationRequested) l.Sub = new Subscription(l.Spec, l.Link, m => Log(l, m));
        }
        catch (Exception ex) { l.Output = ex.Message; l.Last = new("通信エラー","処理できませんでした",ex.Message,"",true); }
        finally { l.Work = null; Refresh(); }
    }

    async void ToggleStation(object sender, RoutedEventArgs e)
    {
        if (selected is not { } l) return;
        if (l.Work != null) { l.Work.Cancel(); return; }
        var s = l.Spec;
        if (l.Link == null && !s.Simulation && MessageBox.Show(
            $"{(s.ExternalLoopback ? "外部アプリ" : "実機モード")}  {s.Name}   {s.Transport}\nPC {s.PC.Socket}  /  ECU {s.ECU.Socket}\nPC 自動応答 {(s.Provide ? "有効" : "無効")}。周期送信 {s.Cyclic?.Length ?? 0} 件。SD 広告 {s.Offer?.Multicast ?? "なし"}。隔離した検査環境で開始しますか？",
            "通信開始", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        using var work = new CancellationTokenSource(s.TimeoutMs);
        l.Work = work;
        l.Last = null;
        l.Output = l.Link == null ? "通信を開始しています…" : "通信を停止しています…";
        Refresh();
        try
        {
            if (l.Link != null)
            {
                await l.StopAsync();
                l.Output = "通信停止中";
            }
            else
            {
                l.Link = await Connection.OpenAsync(s, m => Log(l, m), work.Token);
                l.Output = "通信操作を選択してください。SOME/IP 応答は未確認です。";
            }
        }
        catch (OperationCanceledException) { l.Output = "接続の取消または時間切れ"; l.Last = new("通信開始",l.Output,"相手の起動状態と通信先を確認してください。","",true); }
        catch (Exception ex) { l.Output = ex.Message; l.Last = new("通信エラー","処理できませんでした",ex.Message,"",true); }
        finally { Log(l, l.Output); l.Work = null; Refresh(); }
    }

    async void Invoke(object sender, RoutedEventArgs e)
    {
        if (selected is not { Link: not null, Work: null } l || Actions.SelectedItem is not Choice c) return;
        if (c.Temporary && !l.Spec.Simulation && MessageBox.Show(this,
            $"{l.Name}   →   {l.Spec.ECU.Socket}   {l.Spec.Transport}\n{c.Label}    {c.Op.Type}\n本文   {Payload.Text}\n設定を変更せず 1 回送信しますか？",
            "単発送信", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var peer = c.FromPC ? l.Link.PC : l.Link.ECU;
        if (peer == null) return;
        using var work = new CancellationTokenSource(l.Spec.TimeoutMs);
        l.Work = work;
        l.Output = "送信処理中…";
        l.Last = new(c.Label, "通信中…", "処理が終わるまでお待ちください。");
        Refresh();
        try
        {
            var bytes = Operation.Hex(Payload.Text);
            var sw = Stopwatch.StartNew();
            if (c.Op.Type == Kind.Request)
            {
                var reply = await peer.CallAsync(c.Op.Service, bytes, TimeSpan.FromMilliseconds(l.Spec.TimeoutMs), work.Token);
                l.Last = Response(c,reply,sw.Elapsed.TotalMilliseconds);
                l.Output = l.Last.Detail.Replace("\n","  ");
            }
            else
            {
                await peer.SendOneWayAsync(c.Op.Service, c.Op.Type, bytes, work.Token);
                l.Output = $"{c.Op.Name}  送信済み（受信・実行は未確認）";
                l.Last = new(c.Label, "送信済み", "返事を待たない操作です。送信だけでは、相手が処理したかは分かりません。",l.Output);
            }
        }
        catch (OperationCanceledException) { l.Output = "取消または時間切れ。送信済みの操作は取り消せません。"; l.Last = new(c.Label,"応答を確認できません",l.Output,"",true); }
        catch (FormatException) { l.Output = "HEX を 2 桁単位で入力してください。"; l.Last = new(c.Label,"形式エラー",l.Output,"",true); }
        catch (Exception ex) { l.Output = ex.Message; l.Last = new("通信エラー","処理できませんでした",ex.Message,"",true); }
        finally { Log(l, l.Output); l.Work = null; Refresh(); }
    }

    void Clear(object sender, RoutedEventArgs e) => Trace.Items.Clear();
    void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "ログ (*.log)|*.log", FileName = $"someip-{DateTime.Now:yyyyMMdd-HHmmss}.log" };
        if (dialog.ShowDialog() == true)
            try { File.WriteAllLines(dialog.FileName, Trace.Items.Cast<TraceLine>().Select(x=>x.ToString())); }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
    }
}
