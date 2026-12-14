using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SomeIP.Editor;

class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        var w = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        var tree = (TreeView)w.FindName("Tree");
        var form = (StackPanel)w.FindName("Form");
        TreeViewItem Child(ItemsControl p, string text) => p.Items.Cast<TreeViewItem>().Single(i => i.Header.ToString().Contains(text));
        TextBox Input(string key) => form.Children.OfType<DockPanel>().SelectMany(p => p.Children.OfType<TextBox>()).Single(b => (string)b.Tag == key);
        app.Startup += async (_, _) =>
        {
            try
            {
                w.Show();
                w.LoadDocument(Path.Combine(AppContext.BaseDirectory, "Sample.json"));
                await Task.Delay(150);
                var root = (TreeViewItem)tree.Items[0];
                var st = Child(root, "ST-01");
                var ecu = Child(st, "ECU");
                ecu.IsExpanded = true;
                var op = Child(ecu, "SampleCommand");
                op.IsSelected = true;
                Input("Name").Text = "TestCommand";
                var cycle = Child(st, "周期");
                cycle.IsSelected = true;
                if (form.Children.OfType<DockPanel>().SelectMany(p => p.Children.OfType<ComboBox>()).Single(b => (string)b.Tag == "Operation").Text != "TestCommand") throw new Exception("周期の操作名");
                Input("IntervalMs").Text = "250";
                var counter = Child(cycle, "カウンター");
                cycle.IsExpanded = true;
                counter.IsSelected = true;
                if (!cycle.Header.ToString().Contains("250")) throw new Exception("周期の更新");
                await Task.Delay(200);
                if (args.Length > 0)
                {
                    var content = (FrameworkElement)w.Content;
                    var bmp = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96,96,PixelFormats.Pbgra32);
                    bmp.Render(content);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var file = File.Create(args[0]);
                    encoder.Save(file);
                }
                root.IsSelected = true;
                ((Button)w.FindName("AddButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (Input("Name").Text != "ST-04") throw new Exception("通信台の追加");
                Console.WriteLine("Editor smoke OK");
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally
            {
                w.LoadDocument(Path.Combine(AppContext.BaseDirectory, "Sample.json"));
                w.Close();
            }
        };
        app.Run();
        return Environment.ExitCode;
    }
}

