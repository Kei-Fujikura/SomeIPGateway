using System.IO;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SomeIP.Core;
using static SomeIP.Editor.EditorSchema;

namespace SomeIP.Editor;

public partial class MainWindow : Window
{
    record Entry(JsonNode Node, Type Model, string Key);
    record Option(string Key, Type Model)
    {
        public override string ToString() => Key == "Station" ? "通信台" : Label(Key);
    }

    StationDocument doc = StationDocument.Create();
    TreeViewItem? active;
    Entry Current => (Entry)active!.Tag;
    bool refreshing;
    readonly Dictionary<string, Action> edits = [];
    static readonly string Sample = Path.Combine(AppContext.BaseDirectory, "Sample.json");

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        var window = new MainWindow();
        if (args.Length == 1) window.Try(() => window.LoadDocument(args[0]));
        return app.Run(window);
    }

    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, e) => e.Cancel = !Discard();
        RefreshTree(doc.Stations[0]!);
        Status.Text = "新規の模擬設定です。「開く」でサーバーや XML 取り込みの stations.json を選べます。";
    }

    void Try(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "設定を確認してください", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    bool Confirm(string message) => MessageBox.Show(this, message, "通信設定", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    bool Discard() => edits.Count == 0 && !doc.Changes().Any() || Confirm("保存していない変更を破棄しますか？");
    void UpdatePath() => PathLabel.Text = (edits.Count > 0 || doc.Changed ? "●  " : "") + (doc.FileName ?? "新規設定（未保存）");

    static string TitleOf(Entry entry)
    {
        if (entry.Node is JsonArray list) return $"通信台一覧  ({list.Count})";
        if (entry.Node is not JsonObject obj) return $"{Label(entry.Key)}  {entry.Node}";
        if (entry.Model == typeof(Station)) return $"{obj["Name"]}   {((bool?)obj["Simulation"] == true ? "模擬" : (bool?)obj["ExternalLoopback"] == true ? "PC 内" : "実機")}";
        if (entry.Model == typeof(Cycle)) return $"周期  {obj["Operation"]}  {obj["IntervalMs"]} ms";
        if (entry.Model == typeof(P04)) return $"P04  {obj["ServiceId"]}/{obj["MethodId"]}  {obj["Type"]}";
        return $"{Label(entry.Key)}  {obj["Name"] ?? obj["GroupId"]}  {obj["MethodId"] ?? obj["Type"]}".Trim();
    }

    void RefreshTree(JsonNode selected)
    {
        refreshing = true;
        Tree.Items.Clear();
        active = null;
        TreeViewItem Build(JsonNode node, Type model, string key)
        {
            var entry = new Entry(node, model, key);
            var item = new TreeViewItem { Tag = entry, Header = TitleOf(entry), IsExpanded = node == doc.Stations };
            if (node == selected) active = item;
            if (node == doc.Stations)
                foreach (var station in doc.Stations) item.Items.Add(Build(station!, typeof(Station), "Station"));
            else if (node is JsonObject obj)
            {
                foreach (var p in Members(model).Where(p => Complex(p.ParameterType)))
                {
                    if (obj[p.Name!] is JsonArray a)
                        foreach (var child in a) item.Items.Add(Build(child!, p.ParameterType.GetElementType()!, p.Name!));
                    else if (obj[p.Name!] is JsonObject child)
                        item.Items.Add(Build(child, p.ParameterType, p.Name!));
                }
            }
            if (node == selected || item.Items.Cast<TreeViewItem>().Any(i => i.IsExpanded)) item.IsExpanded = true;
            return item;
        }
        var root = Build(doc.Stations, typeof(Station[]), "Stations");
        Tree.Items.Add(root);
        active ??= root;
        active.IsSelected = true;
        active.BringIntoView();
        refreshing = false;
        Render();
    }

    void SelectEntry(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (refreshing || e.NewValue is not TreeViewItem next || active == next) return;
        Commit();
        active = next;
        Render();
    }

    void Commit()
    {
        if (edits.Count == 0) return;
        foreach (var edit in edits.Values) edit();
        edits.Clear();
        void Update(TreeViewItem item)
        {
            item.Header = TitleOf((Entry)item.Tag);
            foreach (TreeViewItem child in item.Items) Update(child);
        }
        Update((TreeViewItem)Tree.Items[0]);
        UpdatePath();
    }

    void Render()
    {
        Form.Children.Clear();
        edits.Clear();
        UpdatePath();
        var (node, model, key) = Current;
        Heading.Text = TitleOf(Current);
        var list = node.Parent as JsonArray;
        CloneButton.IsEnabled = list != null;
        DeleteButton.IsEnabled = list != null || node.Parent is JsonObject && key is not ("PC" or "ECU");
        UpButton.IsEnabled = list != null && list.IndexOf(node) > 0;
        DownButton.IsEnabled = list != null && list.IndexOf(node) < list.Count - 1;
        var add = new List<Option>();
        if (node is JsonArray)
        {
            add.Add(new("Station", typeof(Station)));
            Form.Children.Add(new TextBlock { Text = "「追加」で模擬台を作成します。各台の名前とポートは重複しないように指定してください。", TextWrapping = TextWrapping.Wrap });
        }
        else if (node is JsonObject obj)
        {
            foreach (var p in Members(model))
            {
                string name = p.Name!;
                if (Complex(p.ParameterType))
                {
                    if (p.ParameterType.IsArray || obj[name] == null) add.Add(new(name, p.ParameterType));
                    continue;
                }
                var t = p.ParameterType;
                string initial = obj[name]?.ToString() ?? "";
                string fallback = p.HasDefaultValue ? Convert.ToString(p.DefaultValue, CultureInfo.InvariantCulture) ?? "" : "";
                if (t == typeof(bool)) { initial = initial.ToLowerInvariant(); fallback = fallback.ToLowerInvariant(); }
                var options = EditorSchema.Choices(model, p);
                if (model == typeof(Cycle) && name == "Operation")
                    options = StationDocument.Senders(obj.Parent!.Parent!.AsObject())
                        .Select(o => (string?)o["Name"] ?? "Default").Append(initial)
                        .Where(n => n.Length > 0).Distinct().ToArray();
                Input(name, initial, options, fallback, value =>
                {
                    if (value == initial) return;
                    if (name == "Name" && (model == typeof(Operation) || model == typeof(Endpoint)))
                    {
                        StationDocument.Rename(model == typeof(Endpoint) ? obj : obj.Parent!.Parent!.AsObject(),
                            obj, value.Length == 0 && model == typeof(Endpoint) ? "Default" : value);
                    }
                    else if (value.Length == 0 && p.HasDefaultValue && p.DefaultValue is not "") obj.Remove(name);
                    else if (t == typeof(string) || t.IsEnum) obj[name] = value;
                    else if (t == typeof(bool)) obj[name] = bool.Parse(value);
                    else if (t == typeof(decimal) && decimal.TryParse(value, NumberStyles.AllowDecimalPoint |
                        NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) obj[name] = number;
                    else if (t != typeof(decimal) && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) obj[name] = n;
                    else obj[name] = value; // Preserve invalid input for correction. Station.Parse rejects it before saving.
                });
            }
        }
        else
        {
            Input(key, node.ToString(), null, "", value =>
            {
                var parent = Current.Node.Parent!.AsArray();
                int index = parent.IndexOf(Current.Node);
                parent[index] = value;
                active!.Tag = Current with { Node = parent[index]! };
            });
        }
        Choices.ItemsSource = add;
        Choices.SelectedIndex = add.Count > 0 ? 0 : -1;
        Choices.IsEnabled = AddButton.IsEnabled = add.Count > 0;
    }

    void Input(string key, string value, string[]? options, string hint, Action<string> set)
    {
        void Mark(string input)
        {
            edits[key] = () => set(input);
            UpdatePath();
            Status.Text = "未保存の変更があります。「検証・変更点」で内容を確認してください。";
        }
        var row = new DockPanel { Margin = new Thickness(0,4,0,4) };
        var caption = new StackPanel { Width = 195 };
        caption.Children.Add(new TextBlock { Text = Label(key), TextWrapping = TextWrapping.Wrap });
        caption.Children.Add(new TextBlock { Text = key + (hint.Length > 0 ? $"   既定 {hint}" : ""), FontSize = 12, Foreground = Brushes.SlateGray });
        row.Children.Add(caption);
        if (options == null)
        {
            var box = new TextBox { Text = value, Tag = key, Padding = new Thickness(7,5,7,5), VerticalContentAlignment = VerticalAlignment.Center };
            box.TextChanged += (_, _) => Mark(box.Text);
            row.Children.Add(box);
        }
        else
        {
            var box = new ComboBox { ItemsSource = options, SelectedItem = value == "" ? hint : value, Tag = key, VerticalContentAlignment = VerticalAlignment.Center };
            box.SelectionChanged += (_, _) => { if (box.SelectedItem is string selected) Mark(selected); };
            row.Children.Add(box);
        }
        Form.Children.Add(row);
    }

    void Add(object sender, RoutedEventArgs e) => Try(() =>
    {
        Commit();
        var option = (Option)Choices.SelectedItem;
        var item = option.Model == typeof(Station) ? doc.AddSimulation() : Template(option.Model.GetElementType() ?? option.Model);
        if (option.Model.IsArray)
        {
            var array = Current.Node[option.Key] as JsonArray;
            if (array == null) Current.Node[option.Key] = array = new JsonArray();
            array.Add(item);
        }
        else if (option.Model != typeof(Station)) Current.Node[option.Key] = item;
        RefreshTree(item);
        Status.Text = "項目を追加しました。初期値と参照先を確認してください。";
    });

    void Duplicate(object sender, RoutedEventArgs e) => Try(() =>
    {
        Commit();
        var copy = Current.Node.DeepClone();
        var array = Current.Node.Parent!.AsArray();
        array.Insert(array.IndexOf(Current.Node) + 1, copy);
        RefreshTree(copy);
        Status.Text = "複製しました。名前・ID・ポートの重複と周期設定を確認してください。";
    });

    void Up(object sender, RoutedEventArgs e) => MoveItem(-1);
    void Down(object sender, RoutedEventArgs e) => MoveItem(1);
    void MoveItem(int step) => Try(() =>
    {
        Commit();
        var node = Current.Node;
        var array = node.Parent!.AsArray();
        int index = array.IndexOf(node);
        array.RemoveAt(index);
        array.Insert(index + step, node);
        RefreshTree(node);
        Status.Text = "同じリスト内で順序を変更しました。データ項目の順序は通信バイト列に影響します。";
    });

    void Remove(object sender, RoutedEventArgs e) => Try(() =>
    {
        Commit();
        if (!Confirm($"{TitleOf(Current)} とその配下を削除しますか？")) return;
        var (node, _, key) = Current;
        var parent = node.Parent!;
        if (parent is JsonArray list)
        {
            list.Remove(node);
            if (list.Parent is JsonObject owner)
            {
                parent = owner;
                if (list.Count == 0) owner.Remove(key);
            }
        }
        else parent.AsObject().Remove(key);
        RefreshTree(parent);
        Status.Text = "削除しました。関連する周期送信、E2E、購読を確認してください。";
    });

    public void LoadDocument(string path)
    {
        var next = StationDocument.Open(path);
        doc = next;
        RefreshTree(doc.Stations.FirstOrDefault() ?? doc.Stations);
        Status.Text = "読み込みました。適用前に「検証・変更点」を確認してください。";
    }

    void OpenFile(object sender, RoutedEventArgs e) => Try(() =>
    {
        var dialog = new OpenFileDialog { Filter = "設定ファイル|*.json;*.bak|すべて|*.*", InitialDirectory = AppContext.BaseDirectory };
        if (dialog.ShowDialog(this) == true && Discard()) LoadDocument(dialog.FileName);
    });

    void NewFile(object sender, RoutedEventArgs e)
    {
        if (!Discard()) return;
        doc = StationDocument.Create();
        RefreshTree(doc.Stations[0]!);
        Status.Text = "PC 内の模擬設定を作成しました。";
    }

    void Revert(object sender, RoutedEventArgs e)
    {
        if (!Discard()) return;
        doc.Revert();
        RefreshTree(doc.Stations.FirstOrDefault() ?? doc.Stations);
        Status.Text = "読み込み時または直近の保存時に戻しました。";
    }

    void Review(object sender, RoutedEventArgs e) => Try(() => Preview(false));
    bool Preview(bool saving)
    {
        Commit();
        Render();
        var changes = doc.Changes().ToArray();
        string validation;
        bool valid = false;
        try
        {
            var stations = doc.Validate();
            validation = string.Join("\n", stations.Select(s =>
                $"{s.Name}   {(s.Simulation ? "模擬" : s.ExternalLoopback ? "PC 内" : "実機")}   {s.Transport}   {s.PC.Socket} → {s.ECU.Socket}   周期 {s.Cyclic?.Length ?? 0} 件   提供 {(s.Provide ? "あり" : "なし")}"
                + string.Concat((s.Cyclic ?? []).Select(c => $"\n    {c.Operation}   {c.IntervalMs} ms"))));
            valid = true;
        }
        catch (Exception ex) { validation = ex.Message; }
        Status.Text = valid ? $"設定検証 OK   変更 {changes.Length} 件。実際の通信は行っていません。" : "検証エラー   " + validation;
        var popup = new Window { Owner = this, Title = valid ? "検証 OK ・接続先と変更内容" : "検証エラー ・保存できません",
            Width = 800, Height = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var ok = new Button { Content = saving && valid ? "内容を確認して保存" : "閉じる", HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(12,7,12,7), Margin = new Thickness(0,10,0,0) };
        ok.Click += (_, _) => popup.DialogResult = true;
        DockPanel.SetDock(ok, Dock.Bottom);
        panel.Children.Add(ok);
        panel.Children.Add(new TextBox { IsReadOnly = true, FontSize = 15, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10),
            Text = validation + $"\n\n変更 {changes.Length} 件   配列番号は 0 から開始\n" + string.Join("\n", changes) });
        popup.Content = panel;
        return popup.ShowDialog() == true && valid;
    }

    void SaveAs(object sender, RoutedEventArgs e) => Try(() => Store(true));
    void Save(object sender, RoutedEventArgs e) => Try(() => Store(false));
    void Store(bool separate)
    {
        string? path = doc.FileName;
        if (separate || path == null || string.Equals(path, Sample, StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
        {
            var dialog = new SaveFileDialog { Filter = "通信設定|*.json", FileName = "stations.json", OverwritePrompt = false };
            if (dialog.ShowDialog(this) != true) return;
            path = dialog.FileName;
            if (File.Exists(path)) throw new IOException("別名保存には新しいファイル名を指定してください。");
        }
        if (!Preview(true)) return;
        var backup = doc.Save(path);
        UpdatePath();
        Status.Text = backup == null ? "保存しました。サーバーには再起動後に反映されます。" : $"保存しました。変更前の控え  {backup}";
    }

    void Help(object sender, RoutedEventArgs e) => Try(() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"Guide.html")) { UseShellExecute = true }));
}


