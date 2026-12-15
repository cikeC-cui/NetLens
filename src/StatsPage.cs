using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Point = System.Windows.Point;
using Orientation = System.Windows.Controls.Orientation;

namespace NetLens;

public partial class Dashboard
{
    bool nodeMode;
    Speed[] visibleRates=[];
    RankRow[] visibleRows=[];
    Budget demoBudget=new();
    bool startupRead;
    void SizeStats(object sender,SizeChangedEventArgs e)
    {
        bool tight=e.NewSize.Height<430;
        StatsPage.RowDefinitions[0].Height=new GridLength(tight?144:181);
        BudgetShell.Padding=GraphShell.Padding=tight?new Thickness(14,6,14,6):new Thickness(18,14,18,14);
        ListShell.Padding=tight?new Thickness(12,5,12,5):new Thickness(15,11,15,11);
        RankList.RowHeight=tight?32:40;
    }
    void ShowStats()
    {
        var meter=sampler.Traffic;
        if(!test && meter==null)return;
        if(!startupRead)
        {
            startupRead=true;
            try{AutoStart.IsChecked=test || Startup.IsEnabled();}
            catch(Exception){AutoStart.Content="启动项异常 · 请检查启动文件夹";AutoStart.IsEnabled=false;}
        }
        if(meter!=null)activePort=meter.Port;
        var days=test?PlusTests.Sample():meter!.Book.History();
        var plan=test?demoBudget:meter!.Plan;
        var used=plan.Used(days,Today);
        string amount=used.HasValue?Volume.Human(used.Value):"暂无记录";
        bool set=plan.Limit>0;
        PlanAction.Content=set?"调整预算":"设置预算";
        UsageAmount.Text=set?$"{plan.Label}  {amount} / {Volume.Human(plan.Limit)}":"未设置 · 不限量";
        UsageAmount.ToolTip=UsageAmount.Text;
        double fraction=set && used.HasValue?(double)used.Value/plan.Limit:0;
        double width=Math.Clamp(fraction,0,1);
        BudgetStrip.ColumnDefinitions[0].Width=new GridLength(width,GridUnitType.Star);
        BudgetStrip.ColumnDefinitions[1].Width=new GridLength(1-width,GridUnitType.Star);
        BudgetFill.Background=ColorOf(fraction>=1?"#CE6454":fraction>=.8?"#E69D3A":"#5AA990");
        UsageHint.Text=!set?"可选代理、Wi-Fi 或全部实体网卡":used==null?"该类别本月还没有数据":
            $"{fraction:P1}  ·  "+(used>plan.Limit?"超出 "+Volume.Human(used.Value-plan.Limit):"剩余 "+Volume.Human(plan.Limit-used.Value));
        UsageHint.ToolTip=UsageHint.Text;
        visibleRates=test?PlusTests.Speeds():sampler.RecentSpeeds();
        DrawPlot();
        Stamp.Text=paused?"已暂停":DateTime.Now.ToString("HH:mm:ss")+"  更新";
        var rows=TrafficStats.Rows(days,Today,Period.SelectedIndex,nodeMode);
        if(!visibleRows.SequenceEqual(rows))
        {
            var scroll=FindScroll(RankList);
            double offset=scroll?.VerticalOffset??0;
            RankList.ItemsSource=visibleRows=rows;
            scroll?.ScrollToVerticalOffset(offset);
        }
        RankList.Columns[1].Header=nodeMode?"实际代理节点":"软件名称";
        RankConnect.Content=test?"演示数据":imported!=null?"退出导入":meter?.Latest.Online==true?"接入设置":"接入 FlClash";
        AppsTab.Background=ColorOf(nodeMode?"#FFFDF7":"#FFDC99");
        NodesTab.Background=ColorOf(!nodeMode?"#FFFDF7":"#FFDC99");
        RankInfo.Text=rows.Length==0?"暂无记录":$"{rows.Length} {(nodeMode?"个节点":"款软件")}   ·   共 {Volume.Human(rows.Sum(r=>r.Value.Total))}";
        RankEmpty.Text=rows.Length>0?"":meter?.Latest.Online!=true?
            "接入 FlClash 后开始统计。仅有 Wi-Fi 总量时，无法分到软件和节点。":
            nodeMode?"这段时间还没记录到代理节点流量。":"这段时间还没记录到软件流量，试试访问一个网站。";
        RankHint.Text=nodeMode?"仅统计已识别的代理出口，不含直连或策略组。节点用量是采样估算，不等于服务商账单。":
            "仅统计 FlClash 观察到的连接（含直连）。未上报进程的归入未知软件，短连接可能漏记。";
        Note.Text=test?"演示数据 · 非真实流量":meter!.Book.Warning.Length>0?meter.Book.Warning:
            meter.BudgetWarning.Length>0?meter.BudgetWarning:meter.Book.CoreStatus+"   ·   仅统计看板运行期间";
    }
    void PeriodChanged(object sender,SelectionChangedEventArgs e)
    {
        if(view=="stats" && IsLoaded)ShowStats();
    }
    void RankingChanged(object sender,RoutedEventArgs e)
    {
        nodeMode=((Button)sender).Tag.ToString()=="nodes";
        ShowStats();
        FindScroll(RankList)?.ScrollToTop();
    }
    void StartupClick(object sender,RoutedEventArgs e)
    {
        if(test)return;
        bool wants=AutoStart.IsChecked==true;
        try{Startup.Set(wants);AutoStart.IsChecked=Startup.IsEnabled();}
        catch(Exception)
        {
            AutoStart.IsChecked=!wants;
            System.Windows.MessageBox.Show(this,"启动项没有更新，请检查启动目录权限和同名快捷方式。","爪爪看板");
        }
    }
    void EditPlan(object sender,RoutedEventArgs e)
    {
        var current=test?demoBudget:sampler.Traffic!.Plan;
        var (dlg,p)=Dialog("每月流量预算",490,420);
        p.Children.Add(Txt("每月 1 日重新计算",20,"#533A26",true));
        p.Children.Add(Txt("只提醒，不会断网。按看板本月已记录的上传和下载计算，达到 80% 和 100% 时分别提醒一次。"));
        var mode=new ComboBox{ItemsSource=new[]{"FlClash 代理流量","Wi-Fi 流量","全部实体网卡（含 Wi-Fi）"},
            SelectedIndex=(int)current.Kind,Padding=new Thickness(10,7,10,7),Margin=new Thickness(0,6,0,8)};
        p.Children.Add(mode);
        p.Children.Add(Txt("每月额度（GB，1 GB = 1024 MB）"));
        var input=new TextBox{Text=current.Limit==0?"":((decimal)current.Limit/Budget.GB).ToString("0.##",CultureInfo.InvariantCulture),MaxLength=12};
        p.Children.Add(input);
        var error=Txt("",13,"#9E3924");p.Children.Add(error);
        void Apply(Budget value)
        {
            if(current.Limit==value.Limit && current.Kind==value.Kind)value=current;
            if(test)demoBudget=value;
            else if(!sampler.Traffic!.ChangePlan(value)){error.Text="保存失败，请检查本地文件权限。";return;}
            dlg.Close();ShowStats();
        }
        var buttons=new StackPanel{Orientation=Orientation.Horizontal};
        buttons.Children.Add(ActionButton("保存",()=>{
            if(!decimal.TryParse(input.Text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)
               || number<0.01m || number>1000000m || Math.Round(number,2)!=number)
            {error.Text="请输入 0.01 到 1000000 的数值，最多两位小数。";return;}
            Apply(new((BudgetKind)mode.SelectedIndex,(long)Math.Round(number*Budget.GB)));
        },true));
        buttons.Children.Add(ActionButton("取消预算",()=>Apply(new())));
        buttons.Children.Add(ActionButton("关闭",dlg.Close));
        p.Children.Add(buttons);dlg.ShowDialog();
    }
    void PlotResized(object sender,SizeChangedEventArgs e)=>DrawPlot();
    void DrawPlot()
    {
        var speed=visibleRates.LastOrDefault();
        ChartDown.Text="↓ 下载  "+Widget.Rate(speed?.Down);
        ChartUp.Text="↑ 上传  "+Widget.Rate(speed?.Up);
        SpeedStats.Text="实体网卡 · 最近 60 秒";
        var w=Plot.ActualWidth;var h=Plot.ActualHeight;
        Plot.Children.Clear();
        if(w<5 || h<5)return;
        if(speed==null){Peak.Text="等待网卡采样…";return;}
        var rates=visibleRates.Where(s=>s.Time>=speed.Time-60000).ToArray();
        var peak=rates.Max(s=>Math.Max(s.Up,s.Down));
        Peak.Text="峰值 "+Widget.Rate(peak);
        for(int i=0;i<=3;i++)
        {
            double y=2+i*(h-4)/3;
            Plot.Children.Add(new Line{X1=0,Y1=y,X2=w,Y2=y,Stroke=ColorOf("#EFE3D0"),StrokeDashArray=new DoubleCollection{4,4}});
        }
        void Curve(string ink,Func<Speed,double> select)
        {
            var line=new Polyline{Stroke=ColorOf(ink),StrokeThickness=2.3,StrokeLineJoin=PenLineJoin.Round};
            foreach(var sample in rates)
                line.Points.Add(new Point(4+(w-8)*(1-(speed.Time-sample.Time)/60000d),
                    h-5-(h-10)*select(sample)/Math.Max(1024,peak)));
            var fill=new Polygon{Fill=ColorOf(ink),Opacity=0.09,Points=new PointCollection(line.Points)};
            fill.Points.Add(new Point(w-4,h));fill.Points.Add(new Point(line.Points[0].X,h));
            Plot.Children.Add(fill);Plot.Children.Add(line);
            var dot=new Ellipse{Fill=ColorOf(ink),Width=7,Height=7};
            Canvas.SetLeft(dot,w-7.5);Canvas.SetTop(dot,line.Points[^1].Y-3.5);Plot.Children.Add(dot);
        }
        Curve("#168B86",s=>s.Down);Curve("#D57937",s=>s.Up);
    }
}
