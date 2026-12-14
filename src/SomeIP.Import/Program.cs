using Microsoft.Win32;
using SomeIP.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (args.Length < 3 || args[0] != "--out") return 2;
            try
            {
                bool mapped = args[2] == "--map";
                if (mapped && args.Length < 5) return 2;
                var preview = XmlImport.Read(args.Skip(mapped ? 4 : 2), mapped ? XmlMapping.Load(args[3]) : null);
                preview.Save(args[1]);
                return preview.Stations.Length == 0 ? 3 : 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        var window = new Window { Title = "SOME/IP   |   XML 取り込み", Width = 900, Height = 650,
            MinWidth = 810, MinHeight = 400, FontSize = 15, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var layout = new DockPanel { Margin = new Thickness(20) };
        window.Content = layout;
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(bar, Dock.Top);
        layout.Children.Add(bar);
        var open = new Button { Content = "1   XML / ARXML を選択（複数可）", Padding = new Thickness(14,8,14,8) };
        var save = new Button { Content = "2   保存先を選択", IsEnabled = false, Margin = new Thickness(12,0,0,0), Padding = open.Padding };
        var choose = new Button { Content = "独自 XML 用の設定を選択", Padding = open.Padding, Margin = new Thickness(0,0,12,0) };
        bar.Children.Add(choose);
        bar.Children.Add(open);
        bar.Children.Add(save);
        var status = new TextBlock { Text = "通信は開始しません。出力には製品情報が含まれるため、社内の保管場所を選んでください。",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,14,0,14) };
        DockPanel.SetDock(status, Dock.Top);
        layout.Children.Add(status);
        var tabs = new TabControl();
        layout.Children.Add(tabs);
        TextBox AddTab(string title)
        {
            var box = new TextBox { IsReadOnly = true, Padding = new Thickness(12), BorderThickness = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            tabs.Items.Add(new TabItem { Header = title, Content = box, Padding = new Thickness(12,6,12,6) });
            return box;
        }
        var report = AddTab("変換結果と注意点");
        var structure = AddTab("タグと属性の一覧");
        report.Text = "初めての方は Sample フォルダーの 2 ファイルを一緒に選択してください。";
        ImportPreview? result = null;
        string? mapPath = null;
        choose.Click += (_, _) =>
        {
            if (mapPath == null)
            {
                var dialog = new OpenFileDialog { Filter = "マッピング設定|*.json" };
                if (dialog.ShowDialog(window) != true) return;
                mapPath = dialog.FileName;
            }
            else mapPath = null;
            result = null;
            save.IsEnabled = false;
            report.Clear();
            structure.Clear();
            choose.Content = mapPath == null ? "独自 XML 用の設定を選択" : "独自設定を解除";
            status.Text = mapPath == null ? "ARXML 自動判別" : "独自 XML 用の設定  " + mapPath;
        };
        open.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog { Multiselect = true, Filter = "XML / ARXML|*.xml;*.arxml|すべて|*.*" };
            if (dialog.ShowDialog(window) != true) return;
            choose.IsEnabled = save.IsEnabled = open.IsEnabled = false;
            result = null;
            report.Clear();
            structure.Clear();
            status.Text = "読み込み中…";
            try
            {
                var paths = dialog.FileNames;
                result = await Task.Run(() => XmlImport.Read(paths, mapPath == null ? null : XmlMapping.Load(mapPath)));
                report.Text = (mapPath == null ? "" : $"独自 XML 用の設定  {mapPath}\n") + result.Report;
                structure.Text = result.Structure;
                tabs.SelectedIndex = 0;
                status.Text = result.Stations.Length == 0 ? "変換候補なし。レポートのみ保存できます。"
                    : $"模擬設定 {result.Stations.Length} 件。接続先は PC 内です。変換結果と除外理由を確認してください。";
                save.IsEnabled = true;
            }
            catch (Exception ex) { status.Text = "読み込み失敗  " + ex.Message; }
            finally { choose.IsEnabled = open.IsEnabled = true; }
        };
        save.Click += (_, _) =>
        {
            var folder = new OpenFolderDialog { Title = "この場所に新しいフォルダーを作成します" };
            if (result == null || folder.ShowDialog(window) != true) return;
            try
            {
                var path = Path.Combine(folder.FolderName, $"Import-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
                result.Save(path);
                status.Text = "保存しました  " + path;
            }
            catch (Exception ex) { status.Text = "保存失敗  " + ex.Message; }
        };
        return new Application().Run(window);
    }
}

