using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Documents;
using System.Xml.Linq;
using System.Windows.Threading;
using System.IO;

class Program
{
    [STAThread] static void Main(string[] args)
    {
        if (args.Length != 2) throw new ArgumentException("Usage: LayoutPreview <Wpf source dir> <output dir>");
        string path = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(args[1]);
        var app = new Application();
        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(File.ReadAllText(Path.Combine(path, "Theme.xaml"))));
        // Preview only: load the actual XAML but remove all application event handlers.
        var xml = XDocument.Load(Path.Combine(path, "MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        xml.Root!.Attribute(x+"Class")?.Remove();
        var events = new[]{ "Click", "KeyDown", "PreviewMouseLeftButtonDown", "MouseLeftButtonDown", "TextChanged" };
        foreach (var el in xml.Descendants())
        {
            foreach (var attr in el.Attributes().Where(a => events.Contains(a.Name.LocalName)).ToArray()) attr.Remove();
            foreach(var attr in el.Attributes().Where(a => a.Value == "pack://application:,,,/app.ico")) attr.Value = new Uri(Path.GetFullPath(Path.Combine(path,"..","..","assets","app.ico"))).AbsoluteUri;
        }
        foreach(var test in new[] { (880,2, false, "default"), (760,2,false,"compact"), (880,20,true,"running20"), (760,20,true,"compact-running20") })
        {
            var w = (Window)XamlReader.Parse(xml.ToString());
            var root = (Grid)w.Content;
            w.Content = null;
            root.DataContext = new { Rows = Enumerable.Range(1, test.Item2).Select(i => new Row(i, !test.Item3)).ToArray() };
            TextElement.SetFontFamily(root,new FontFamily("Microsoft YaHei UI"));
            TextElement.SetFontSize(root,12);
            T F<T>(string name) where T:FrameworkElement => (T)(root.FindName(name)??w.FindName(name)??throw new Exception(name));
            F<TextBox>("TxtSkipCount").Text="5";
            F<TextBlock>("TxtSkipAuto").Text="本轮跳过 5 项";
            F<TextBlock>("TxtMetricNext").Text="6"; F<TextBlock>("TxtMetricSkip").Text="5";
            F<TextBlock>("TxtState").Text="状态：已停止，按 F7 开始，F8 停止，F9 重置进度。";
            if(test.Item3)
            {
                F<Button>("BtnStart").Content="停止连点";F<Button>("BtnStart").Style=(Style)app.FindResource("DangerButton");
                F<Button>("BtnReset").IsEnabled=false;F<Button>("BtnAddSlot").IsEnabled=false;
                F<TextBlock>("TxtPill").Text="运行中";
                F<System.Windows.Shapes.Ellipse>("DotState").Fill=(Brush)app.FindResource("GreenBrush");
                F<TextBlock>("TxtTarget").Text="目标窗口（已锁定）：示例窗口";
                F<TextBlock>("TxtMetricRound").Text="3 / 9";F<TextBlock>("TxtMetricTotal").Text="3";F<TextBlock>("TxtMetricNext").Text="9";
                F<TextBlock>("TxtState").Text="状态：运行中，按 F8 停止。";
                foreach(var name in new[]{"TxtHotkeyOn","TxtHotkeyOff","TxtHotkeyReset","TxtSkipKey","TxtSkipCount"})F<TextBox>(name).IsEnabled=false;
            }
            var wrapper = new Border{Child=root,Background=(Brush)app.FindResource("PageBrush")};
            wrapper.Measure(new Size(test.Item1,double.PositiveInfinity));
            double height=test.Item2==20?780:430;
            wrapper.Measure(new Size(test.Item1,height));wrapper.Arrange(new Rect(0,0,test.Item1,height));wrapper.UpdateLayout();
            var scroll=F<ScrollViewer>("RowsScroll");
            if(scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible)F<Border>("HeaderRow").Margin=new Thickness(0,0,SystemParameters.VerticalScrollBarWidth,0);
            wrapper.UpdateLayout();
            foreach (var name in new[]{"BtnStart","BtnReset","BtnMenu","RowsScroll","TxtHotkeyOn","TxtSkipCount","TxtTarget","TxtState","HeaderRow"})
            {
                var e=F<FrameworkElement>(name);
                var box=e.TransformToAncestor(wrapper).TransformBounds(new Rect(0,0,e.ActualWidth,e.ActualHeight));
                if(box.Left <0 || box.Top<0||box.Right>test.Item1+0.1||box.Bottom>height+0.1||box.Width<1||box.Height<1)throw new Exception(name+" outside layout "+box);
            }
            var footer=F<Button>("BtnMenu"); var prefix=F<TextBlock>("TxtSkipAuto");
            var prefixRight=prefix.TransformToAncestor(wrapper).Transform(new Point(prefix.ActualWidth,0)).X;
            var menuLeft=footer.TransformToAncestor(wrapper).Transform(new Point(0,0)).X;
            if (prefixRight>menuLeft)throw new Exception("Footer overlap");
            if(test.Item2==20 && scroll.ComputedVerticalScrollBarVisibility!=Visibility.Visible)throw new Exception("Long list should scroll");
            if(test.Item2==2 && scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible)throw new Exception("Two rows must fit");
            var bmp=new RenderTargetBitmap(test.Item1,(int)height,96,96,PixelFormats.Pbgra32);bmp.Render(wrapper);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
            using var file=File.Create(Path.Combine(args[1],test.Item4+".png"));png.Save(file);
            Console.WriteLine($"{test.Item4} {test.Item1}x{height}, rows={test.Item2}, scroll={scroll.ComputedVerticalScrollBarVisibility}");
        }
    }
    public class Row(int i,bool editable)
    {
        public int Index=>i;public bool Enabled{get;set;}=i%3!=0;
        public bool Editable=>editable;public bool CanRemove=>editable&&i>2;
        public string KeyDisplay=>i==1?"Down":i==2?"Enter":i%3==0?"点击录制":"Ctrl+Shift+S";
        public bool KeyEmpty=>i%3==0;public bool Capturing=>false;
        public string IntervalText{get;set;}="0.02";public string CountText{get;set;}="9";public string ProgressText=>editable?"0/9":"3/9";
        public string EnabledAutomationId=> $"slot.{i}.enabled";public string KeyAutomationId=> $"slot.{i}.key";
        public string IntervalAutomationId=> $"slot.{i}.interval";public string CountAutomationId=> $"slot.{i}.count";
        public string ProgressAutomationId=> $"slot.{i}.progress";public string DeleteAutomationId=> $"slot.{i}.delete";
    }
}
