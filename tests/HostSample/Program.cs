using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        const string url = "http://127.0.0.1:5189/api/v1/stations/DEMO/";
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(5) };
        var key = Environment.GetEnvironmentVariable("SOMEIP_API_KEY") ?? "";
        var window = new Window { Title = "ホスト検査アプリの通信例   |   REST クライアント", Width = 805,
            Height = 500, MinWidth = 760, MinHeight = 430, FontFamily = new FontFamily("Yu Gothic UI"),
            FontSize = 16, Background = Brushes.AliceBlue, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var panel = new DockPanel { Margin = new Thickness(20) };
        window.Content = panel;
        void Top(FrameworkElement item)
        {
            DockPanel.SetDock(item, Dock.Top);
            item.Margin = new Thickness(0,0,0,12);
            panel.Children.Add(item);
        }
        Top(new TextBlock { Text = "ホスト   →   SOME/IP ゲートウェイ", FontSize = 24, FontWeight = FontWeights.Bold });
        Top(new TextBlock { Text = url });
        var access = new StackPanel { Orientation = Orientation.Horizontal };
        var password = new PasswordBox { Password = key, Width = 255, Padding = new Thickness(6) };
        access.Children.Add(new TextBlock { Text = "API キー    ", VerticalAlignment = VerticalAlignment.Center });
        access.Children.Add(password);
        var copy = new Button { Content = "Postman 用にコピー", Padding = new Thickness(8,4,8,4) };
        access.Children.Add(copy);
        Top(access);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Top(buttons);
        var input = new TextBox { Text = "75", Width = 54, MaxLength = 3, VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        var hint = new TextBlock { Text = "ECU とゲートウェイの起動後、左から順に操作してください。", TextWrapping = TextWrapping.Wrap };
        Top(hint);
        var details = new TextBox { FontFamily = new FontFamily("Consolas"), Background = Brushes.MidnightBlue, Foreground = Brushes.White,
            IsReadOnly = true, Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(details);
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(password.Password); hint.Text = "キーをコピーしました。"; }
            catch (Exception ex) { hint.Text = ex.Message; }
        };
        void Add(string title, string action)
        {
            var button = new Button { Content = title, Padding = new Thickness(13,7,13,7), Margin = new Thickness(0,0,8,0) };
            buttons.Children.Add(button);
            button.Click += async (_, _) =>
            {
                buttons.IsEnabled = false;
                try
                {
                    string route = action is "read" or "write" ? "invoke" : action;
                    string? json = null;
                    if (action == "read") json = JsonSerializer.Serialize(new { operation = "ReadLevel" });
                    if (action == "write")
                    {
                        if (!byte.TryParse(input.Text, out byte level) || level > 100)
                        { hint.Text = "0～100 の整数を入力してください。"; return; }
                        json = JsonSerializer.Serialize(new { operation = "SetLevel", values = new { level } });
                    }
                    using var req = new HttpRequestMessage(HttpMethod.Post, route);
                    req.Headers.Add("X-Api-Key", password.Password);
                    if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    details.Text = $"POST {url}{route}\n{json}\n";
                    using var reply = await http.SendAsync(req);
                    var text = await reply.Content.ReadAsStringAsync();
                    details.AppendText($"HTTP {(int)reply.StatusCode}\n{text}");
                    hint.Text = (int)reply.StatusCode switch
                    {
                        401 => "API キーを確認してください。",
                        409 => "未開始または処理中です。",
                        504 => "ECU 応答待ちがタイムアウトしました。",
                        200 when action == "start" => "通信開始。ECU 応答は読み出しで確認してください。",
                        200 when action == "stop" => "通信を停止しました。",
                        200 => Describe(JsonSerializer.Deserialize<JsonElement>(text)),
                        _ => "応答内容を確認してください。"
                    };
                }
                catch (Exception ex) { hint.Text = ex.Message; }
                finally { buttons.IsEnabled = true; }
            };
        }
        Add("1  通信開始", "start");
        Add("2  読み出す", "read");
        buttons.Children.Add(input);
        Add("3  書き込む","write");
        Add("4  再読込","read");
        Add("5  停止","stop");
        return new Application().Run(window);
    }

    static string Describe(JsonElement data) => data.GetProperty("returnCode").GetInt32() != 0
        ? "ECU がエラーを返しました。returnCode を確認してください。"
        : $"ECU の応答値  {data.GetProperty("values").GetProperty("level")}";
}
