using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Brush = System.Windows.Media.Brush;
using Cursors = System.Windows.Input.Cursors;
using Orientation = System.Windows.Controls.Orientation;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Key = System.Windows.Input.Key;

namespace NetLens;

public sealed class IconCache : IValueConverter
{
    readonly Dictionary<string,BitmapImage> cache=new();
    internal static BitmapImage Decode(Stream bytes,int width)
    {
        var bmp=new BitmapImage();
        bmp.BeginInit();bmp.CacheOption=BitmapCacheOption.OnLoad;bmp.StreamSource=bytes;bmp.DecodePixelWidth=width;bmp.EndInit();bmp.Freeze();
        return bmp;
    }
    public object? Convert(object? value,Type t,object parameter,CultureInfo culture)
    {
        if(value is not string code)return null;
        if(cache.TryGetValue(code,out var bmp))return bmp;
        if(cache.Count>=100)cache.Clear();
        using var data=new MemoryStream(System.Convert.FromBase64String(code));
        return cache[code]=Decode(data,40);
    }
    public object ConvertBack(object v,Type t,object p,CultureInfo culture)=>throw new NotSupportedException();
}

public partial class Dashboard : Window
{
    readonly Sampler sampler;
    readonly Widget widget;

    readonly CancellationTokenSource stop=new();
    readonly DispatcherTimer tick=new(){Interval=TimeSpan.FromSeconds(2)};
    readonly bool test;

    int activePort;
    bool pending,paused,browsers,checking;
    string view="home",filter="all";
    Snapshot? state;
    Feed feed=new([],"正在读取…");
    Feed? imported;
    Dictionary<string,string[]> cache=new();
    long nextCacheCheck;
    List<Entry> entries=[];
    List<Entry> flowEntries=[];
    int version;
    static Brush ColorOf(string hex)
    {
        var b=(Brush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();return b;
    }
    static TextBlock Txt(string s,double size=14,string ink="#49342A",bool bold=false)=>
        new(){Text=s,TextWrapping=TextWrapping.Wrap,FontSize=size,Foreground=ColorOf(ink),
         FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,4,0,5)};
    static Border Box(UIElement content,string bg="#FFF5DE")=>new(){
        Background=ColorOf(bg),CornerRadius=new CornerRadius(13),Padding=new Thickness(15,10,15,10),
        Margin=new Thickness(0,4,0,9),Child=content};
    Button ActionButton(string txt,Action act,bool primary=false)
    {
        Button b=new(){Content=txt,Style=(Style)FindResource(primary?"gold":typeof(Button)),Margin=new Thickness(0,0,9,0)};
        b.Click+=(_,_)=>act();
        return b;
    }

    internal Dashboard(Sampler source,Widget mini,bool testing=false)
    {
        sampler=source;widget=mini;test=testing;
        InitializeComponent();
        using var data=Assembly.GetExecutingAssembly().GetManifestResourceStream("NetLens.Mascots.png")!;
        Pets.Source=IconCache.Decode(data,370);
        using var ico=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        if(ico!=null)Brand.Source=Icon=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-24);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-26);
        tick.Tick+=async(_,_)=>await Read();
        Loaded+=async(_,_)=>{
            if(test)return;
            tick.Start();await Read();
        };
        Closed+=(_,_)=>{tick.Stop();stop.Cancel();};
        Switch("home");
    }
    async Task ReadCache()
    {
        try{cache=await DnsHints.LocalCache(stop.Token);}
        catch(Exception e) when(e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception){cache=new();}
    }
    async Task Read()
    {
        if(paused||test||stop.IsCancellationRequested||WindowState==WindowState.Minimized)return;
        if(view=="stats"){ShowStats();return;}
        if(pending)return;
        pending=true;
        if(imported==null && Environment.TickCount64>=nextCacheCheck)
        {
            nextCacheCheck=Environment.TickCount64+60000;
            _=ReadCache();
        }
        int stamp=version;
        try
        {
            var info=await Task.Run(()=>{
                int port=sampler.Traffic!.Port;
                return (snapshot:sampler.Capture(),port);
            });
            if(stamp!=version||paused||stop.IsCancellationRequested)return;
            var result=imported??sampler.Traffic!.Latest;
            if(stamp!=version||paused||stop.IsCancellationRequested)return;
            activePort=info.port;
            state=info.snapshot;feed=result;
            RefreshData();
        }
        catch(Exception) when(!stop.IsCancellationRequested)
        {
            Note.Text="读取失败，列表已暂停更新，请检查网卡后重试。";
            Source.Text="这是上一次的快照，不代表当前状态。";
        }
        catch(Exception) when(stop.IsCancellationRequested){}
        finally{pending=false;}
    }

    void RefreshData()
    {
        if(view=="stats"){ShowStats();return;}
        if(state==null)return;
        entries=Routing.Collect(state,feed,cache);
        Stamp.Text=feed.Imported?"离线记录 · 非实时":state.At.ToLocalTime().ToString("HH:mm:ss")+"  更新";
        var speed=state.Rates.LastOrDefault();
        SpeedStats.Text="↓ "+Widget.Rate(speed?.Down)+"    ↑ "+Widget.Rate(speed?.Up);
        Connect.Content=feed.Imported?"退出导入":feed.Online?"接入设置":"接入 FlClash";
        Source.Text=feed.Status+(feed.Online?"   ·   仅显示连接使用的域名，不是浏览器标签页。":feed.Imported?"   ·   不与当前连接混合。":"   ·   代理端口不是网站。");
        Note.Text=state.Notes.FirstOrDefault()??"网卡 ≠ 直连。这里的直连和代理，是当前分流内核为这条连接做的选择。";
        if(view=="daily")ShowUsage();
        if(view=="home")FilterRows();
        if(view=="flow")DrawFlow();
        if(view=="network")Network();
    }

    internal void Switch(string target)
    {
        view=target;
        foreach(Button b in Nav.Children)
        {
            bool selected=b.Tag.ToString()==target;
            b.Background=ColorOf(selected?"#FFDB95":"#FFFDF7");
            b.BorderBrush=ColorOf(selected?"#DEAA60":"#FFFDF7");
        }
        StatsPage.Visibility=target=="stats"?Visibility.Visible:Visibility.Collapsed;
        tick.Interval=TimeSpan.FromSeconds(target=="stats"?1:2);
        DailyPage.Visibility=target=="daily"?Visibility.Visible:Visibility.Collapsed;
        Home.Visibility=target=="home"?Visibility.Visible:Visibility.Collapsed;
        FlowPage.Visibility=target=="flow"?Visibility.Visible:Visibility.Collapsed;
        NetworkPage.Visibility=target=="network"?Visibility.Visible:Visibility.Collapsed;
        ProbePage.Visibility=target=="probe"?Visibility.Visible:Visibility.Collapsed;
        (TitleLine.Text,SubLine.Text)=target switch{
            "stats"=>("谁用的流量最多？","网速看实体网卡，排行榜看 FlClash 的连接。两边的数字不相加。"),
            "daily"=>("今天用了多少流量？","Wi-Fi 是传输方式，代理是上网路线。同一份流量可能两边都有，别加在一起。"),
            "flow"=>("软件先去了哪里？","这是第一站。要看代理程序最终选了什么，请点软件名。"),
            "network"=>("电脑连了哪些网络？","默认网卡只是普通情况下的出口，特定网站可能走其他路。"),
            "probe"=>("网站卡在哪一步？","这是看板自己的测试，不是重放浏览器访问。两种方式都可能经过 TUN。"),
            _=>("哪些网站走了代理？","先看「分流结果」，再看「怎么接入」。即使同样走 TUN，也可能一个直连，一个走代理。")
        };
        if(target=="stats")ShowStats();
        else if(state!=null)RefreshData();
        else if(target=="daily")ShowUsage();
        if(target=="probe")Url.Focus();
    }
    void Go(object sender,RoutedEventArgs e)=>Switch(((Button)sender).Tag.ToString()!);
    void ToggleWidget(object sender,RoutedEventArgs e)=>widget.Toggle();
    void Pause(object sender,RoutedEventArgs e)
    {
        paused=!paused;version++;
        PauseButton.Content=paused?"继续刷新":"暂停刷新";
        if(paused)Stamp.Text="已暂停 · "+Stamp.Text;
        else _=Read();
    }
    void Filter(object sender,RoutedEventArgs e)
    {
        string key=((Button)sender).Tag.ToString()!;
        filter=filter==key?"all":key;
        FilterRows();
    }
    void Browsers(object sender,RoutedEventArgs e){browsers=!browsers;FilterRows();}
    void Reset(object sender,RoutedEventArgs e){browsers=false;filter="all";Query.Text="";FilterRows();}
    void ReFilter(object sender,RoutedEventArgs e)
    {
        if(Sites!=null&&IncludeCore!=null)FilterRows();
    }
    void FilterRows()
    {
        if(state==null)return;
        string q=Query.Text.Trim();
        if(q.Contains("://")&&Uri.TryCreate(q,UriKind.Absolute,out var u))q=u.IdnHost;
        bool Has(string value)=>value.Contains(q,StringComparison.OrdinalIgnoreCase);
        Hint.Visibility=Query.Text==""?Visibility.Visible:Visibility.Collapsed;
        BrowserOnly.Background=ColorOf(browsers?"#FFD784":"#FFFDF8");
        BrowserOnly.Content=browsers?"✓ 仅浏览器":"仅浏览器";
        var items=entries.Where(x=>(x.Bucket!="core"||IncludeCore.IsChecked==true||q!=""&&Has(x.App))&&
            (!browsers||x.IsBrowser)&&(q==""||Has(x.Site)||Has(x.App)||Has(x.Destination)||Has(x.Attaches)||Has(x.Node)||
            Has(x.Socket?.Pid.ToString()??"")||Has(x.Source))).ToList();
        bool Match(Entry x,string key)=>key switch{"all"=>true,"other"=>x.Result is Verdict.Local or Verdict.Blocked,_=>x.Result.ToString()==key};
        foreach(Button b in Counters.Children)
        {
            string key=b.Tag.ToString()!;
            string text=key switch{"Direct"=>"直连","Relay"=>"走代理","Unknown"=>"未确认","other"=>"本机 / 拦截",_=>"全部连接"};
            b.BorderBrush=ColorOf(filter==key?"#986434":"#E5D9CA");
            b.Content=$"{(filter==key?"✓  ":"")}{text}   {items.Count(x=>Match(x,key))}";
            b.FontSize=15;
        }
        var rows=Routing.Group(items.Where(x=>Match(x,filter)),state);
        string? old=(Sites.SelectedItem as SiteRow)?.Site;
        var scroll=FindScroll(Sites);double offset=scroll?.VerticalOffset??0;
        Sites.ItemsSource=rows;
        if(old!=null)Sites.SelectedItem=rows.Find(x=>x.Site==old);
        if(scroll!=null&&offset>0)scroll.ScrollToVerticalOffset(offset);
        NoItems.Text=rows.Count==0?"没有匹配的连接。可以清空筛选，或在打开网站时再看。":"";
        Foot.Text=$"合并后 {rows.Count} 组 · {rows.Sum(x=>x.Count)} 条连接    同一网站可以有多条连接。";
    }
    static ScrollViewer? FindScroll(DependencyObject obj)
    {
        if(obj is ScrollViewer s)return s;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
            if(FindScroll(VisualTreeHelper.GetChild(obj,i)) is ScrollViewer child)return child;
        return null;
    }
    void SizeColumns(object sender,SizeChangedEventArgs e)
    {
        var grid=(System.Windows.Controls.DataGrid)sender;
        if(grid.ActualWidth<600)return;
        double available=grid.ActualWidth-22;
        double remaining=available-226;
        double[] pixels=grid==Sites?
            [remaining*.228,remaining*.326,90,remaining*.194,remaining*.252,56,80]:
            [available*.32,available*.28,available*.26,available*.14];
        for(int i=0;i<grid.Columns.Count;i++)
            grid.Columns[i].Width=new System.Windows.Controls.DataGridLength(Math.Floor(pixels[i]));
    }

    void Redraw(object sender,SizeChangedEventArgs e){if(view=="flow")DrawFlow();}
    void DrawFlow()
    {
        Ribbon.Children.Clear();
        double w=Ribbon.ActualWidth,h=Ribbon.ActualHeight;
        if(w<400||h<50)return;
        flowEntries=entries.Where(x=>x.Bucket!="core").ToList();
        if(flowEntries.Count==0){Ribbon.Children.Add(Txt("暂时没有活动连接"));return;}
        string PathOf(Entry a)=>a.Attaches.Split(" · ")[0];
        var apps=flowEntries.GroupBy(x=>x.App).OrderByDescending(g=>g.Count()).Select(g=>(label:g.Key,items:g.ToList())).ToList();
        var paths=flowEntries.GroupBy(PathOf).OrderByDescending(g=>g.Count()).Select(g=>(label:g.Key,items:g.ToList())).ToList();
        void Limit(List<(string label,List<Entry> items)> groups,string other)
        {
            int n=Math.Clamp((int)(h/52),3,7);
            if(groups.Count>n){var rest=groups.Skip(n-1).SelectMany(a=>a.items).ToList();groups.RemoveRange(n-1,groups.Count-n+1);groups.Add((other,rest));}
        }
        Limit(apps,"其他软件");Limit(paths,"其他入口");
        void At(UIElement element,double x,double y){Canvas.SetLeft(element,x);Canvas.SetTop(element,y);Ribbon.Children.Add(element);}
        string[] paint=["#78A9EC","#A285DF","#50B99D","#E6A150","#DB8781","#93A8C1","#7782CA"];
        double[,] widths=new double[apps.Count,paths.Count];
        double[] left=new double[apps.Count],right=new double[paths.Count];
        var membership=paths.Select(p=>p.items.ToHashSet()).ToArray();
        for(int i=0;i<apps.Count;i++)for(int j=0;j<paths.Count;j++)
        {
            double z=Math.Sqrt(apps[i].items.Count(membership[j].Contains));widths[i,j]=z;left[i]+=z;right[j]+=z;
        }
        double unit=Math.Min(Math.Min(42,h/apps.Count*.78)/left.Max(),Math.Min(85,h/paths.Count*.78)/right.Max());
        double from=215,to=w-210,mid=(from+to)/2;
        for(int i=0;i<apps.Count;i++)left[i]=(i+.5)*h/apps.Count-left[i]*unit/2;
        for(int j=0;j<paths.Count;j++)right[j]=(j+.5)*h/paths.Count-right[j]*unit/2;
        for(int i=0;i<apps.Count;i++)for(int j=0;j<paths.Count;j++)
        {
            double a=left[i],b=right[j],d=widths[i,j]*unit;
            if(d<=0)continue;
            var geo=new StreamGeometry();
            using(var pen=geo.Open())
            {
                pen.BeginFigure(new(from,a),true,true);
                pen.BezierTo(new(mid,a),new(mid,b),new(to,b),true,false);
                pen.LineTo(new(to,b+d),true,false);pen.BezierTo(new(mid,b+d),new(mid,a+d),new(from,a+d),true,false);
            }
            At(new System.Windows.Shapes.Path{Data=geo,Fill=ColorOf(paint[j]),Opacity=.53,
                ToolTip=$"{apps[i].label} → {paths[j].label}  ·  {Math.Round(widths[i,j]*widths[i,j])} 条"},0,0);
            left[i]+=d;right[j]+=d;
        }
        for(int i=0;i<apps.Count;i++)
        {
            var item=apps[i];
            var b=ActionButton("",()=>{Reset(this,new RoutedEventArgs());Query.Text=item.label=="其他软件"?"":item.label;Switch("home");});
            b.Content=new TextBlock{Text=item.label+"   "+item.items.Count,Width=169,TextTrimming=TextTrimming.CharacterEllipsis};
            b.ToolTip=item.label;b.Width=201;
            At(b,0,(i+.5)*h/apps.Count-20);
        }
        for(int j=0;j<paths.Count;j++)
        {
            var item=paths[j];
            var tag=Box(Txt(item.label+"    "+item.items.Count,14,"#463322",true));
            tag.Background=ColorOf("#37"+paint[j][1..]);tag.Width=193;tag.Padding=new Thickness(14,6,6,6);
            At(tag,to+10,(j+.5)*h/paths.Count-24);
        }
    }
    void Network()
    {
        if(state==null)return;
        Adapters.Children.Clear();
        void Card(string title,string lines)
        {
            var panel=new StackPanel();
            panel.Children.Add(Txt(title,15,"#543620",true));
            panel.Children.Add(Txt(lines,13,"#775E4D"));
            var card=Box(panel,"#FFFEF9");
            card.Margin=new Thickness(0,0,10,8);card.Width=255;Adapters.Children.Add(card);
        }
        Card("系统代理："+(state.Proxy.Enabled?"已开启":"未开启"),"入口："+(state.Proxy.Https??state.Proxy.Http)?.Display+
            "\n程序："+(state.Owners.Length>0?string.Join(", ",state.Owners):"未识别"));
        foreach(var nic in state.Adapters)
        {
            bool def=state.Routes.Any(r=>r.Index==nic.Index&&r.Prefix is "0.0.0.0/0" or "::/0");
            Card(nic.Name+(def?" · 默认路由":""),$"地址：{string.Join("、",nic.Ips)}\nDNS：{string.Join("、",nic.Dns)}");
        }
        SearchRoutes(this,new RoutedEventArgs());
    }
    void SearchRoutes(object sender,RoutedEventArgs e)
    {
        if(state==null)return;
        Routes.ItemsSource=state.Routes.Select(r=>new{r.Prefix,r.Gateway,r.Metric,
            Adapter=state.Adapters.Find(a=>a.Index==r.Index)?.Name??(r.Index==1?"本机回环":"接口 "+r.Index)})
            .Where(x=>(x.Prefix+" "+x.Gateway+" "+x.Adapter).Contains(FindRoute.Text.Trim(),StringComparison.OrdinalIgnoreCase))
            .OrderBy(x=>int.Parse(x.Prefix.Split('/')[1])).ToList();
    }

    (Window window,StackPanel panel) Dialog(string title,double width=580,double height=510)
    {
        var panel=new StackPanel{Margin=new Thickness(23)};
        var dlg=new Window{Title=title,Owner=this,Icon=Icon,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=width,Height=Math.Min(height,SystemParameters.WorkArea.Height-25),Background=ColorOf("#FFFCF3"),
            FontFamily=FontFamily,FontSize=14,ShowInTaskbar=false,Resources=Resources,
            Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=panel}};
        dlg.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)dlg.Close();};
        return (dlg,panel);
    }
    void DetailClick(object sender,RoutedEventArgs e)=>Details(((Button)sender).DataContext as SiteRow);
    void OpenDetails(object sender,MouseButtonEventArgs e)=>Details(Sites.SelectedItem as SiteRow);
    void SelectKey(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;Details(Sites.SelectedItem as SiteRow);}}
    void Details(SiteRow? row)
    {
        if(row==null)return;
        var (dlg,p)=Dialog(row.App+" · 查看路径",620,550);
        var x=row.First;
        p.Children.Add(Txt(x.Site,20,"#49342A",true));
        p.Children.Add(Txt($"{x.App}   →   {x.Attaches}   →   {x.VerdictName}"+(x.Node==""?"":" · "+x.Node),15,row.Color,true));
        p.Children.Add(Box(Txt(x.Why),row.Bg));
        p.Children.Add(Txt("判断依据",15,"#49342A",true));
        p.Children.Add(Txt(x.Evidence+(x.Rule!=""?"\n命中规则："+x.Rule:""),14,"#725745"));
        var endpoints=row.Entries.GroupBy(e=>e.Destination).Select(g=>$"{g.Key}  ·  {g.Count()} 条");
        p.Children.Add(Txt("目标 / 入口："+string.Join("；",endpoints.Take(10))));
        p.Children.Add(Txt("连接数："+row.Count+"     协议："+string.Join("、",row.Entries.Select(e=>e.Protocol).Distinct())));
        p.Children.Add(new Expander{Header="展开源端口、进程号与规则",Margin=new Thickness(0,15,0,10),
            Content=Txt(string.Join("\n",row.Entries.Take(300).Select(y=>
                $"{y.Protocol}   {y.Source} → {y.Destination}   {(y.Socket!=null?"PID "+y.Socket.Pid:"")}   {y.Rule}")),13)});
        if(x.Socket?.Kind=="proxy"&&x.Result==Verdict.Unknown)p.Children.Add(ActionButton("接入本机分流记录",()=>{dlg.Close();SourceSettings(this,new RoutedEventArgs());},true));
        p.Children.Add(ActionButton("关闭",dlg.Close));
        dlg.ShowDialog();
    }

    void Resume()
    {
        version++;paused=false;PauseButton.Content="暂停刷新";
        _=Read();
    }
    void SourceSettings(object sender,RoutedEventArgs e)
    {
        if(imported!=null){imported=null;Resume();return;}
        var (dlg,p)=Dialog("本机分流记录",565,500);
        p.Children.Add(Txt("把代理入口还原成网站名",19,"#503727",true));
        p.Children.Add(Txt("在 FlClash 中启用仅限本机的外部控制。输入它显示的控制端口，不是上网代理端口。"));
        var box=new TextBox{Text=activePort>0?activePort.ToString():"",Margin=new Thickness(0,8,0,8),MaxLength=48};
        p.Children.Add(Txt("本机地址 127.0.0.1   ·   端口（例如 9090）",13));
        p.Children.Add(box);
        p.Children.Add(Box(Txt("只读取本机连接和节点类型，不修改分流。若启用了认证，请把控制密钥设为 Windows 用户环境变量 NETLENS_SECRET，不要贴到这里。",13)));
        p.Children.Add(Txt("自动识别读取 FlClash 配置声明的本机端口。手动选择只在本次运行有效。也可以选择“导入记录”查看离线快照。",13));
        var error=Txt("",13,"#AD372B");p.Children.Add(error);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal};
        void SetPort(int port){sampler.Traffic!.SetPort(port);dlg.Close();Resume();}
        buttons.Children.Add(ActionButton("连接",()=>{
            var port=CoreFeed.PortOf(box.Text);
            if(port==0||(state?.Proxy.Https?.Port==port||state?.Proxy.Http?.Port==port)){error.Text="请填写有效的本机控制端口，不能填代理端口。";return;}
            SetPort(port);
        },true));
        buttons.Children.Add(ActionButton("自动识别",()=>SetPort(-1)));
        buttons.Children.Add(ActionButton("仅使用 Windows",()=>SetPort(0)));
        p.Children.Add(buttons);dlg.ShowDialog();
    }
    void Import(object sender,RoutedEventArgs e)
    {
        var (dlg,p)=Dialog("导入分流记录",660,536);
        p.Children.Add(Txt("只在此窗口内显示，不写入文件",18,"#503727",true));
        p.Children.Add(Txt("粘贴包含 [TCP] 或 [UDP] 和 using 的连接日志，或导入 /connections 的 JSON。不要粘贴配置或密钥。"));
        var box=new TextBox{Height=218,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalContentAlignment=VerticalAlignment.Top,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLength=8*1024*1024,Margin=new Thickness(0,8,0,6)};
        p.Children.Add(box);
        var err=Txt("如果缺少节点类型，只展示所选名称，不凭名字猜直连。",13,"#976332");p.Children.Add(err);
        var actions=new StackPanel{Orientation=Orientation.Horizontal};
        actions.Children.Add(ActionButton("选择文件",()=>{
            var file=new Microsoft.Win32.OpenFileDialog{Filter="连接记录|*.json;*.txt;*.log"};
            if(file.ShowDialog(dlg)!=true)return;
            try{
                if(new FileInfo(file.FileName).Length>8*1024*1024){err.Text="请选择小于 8 MB 的记录。";return;}
                box.Text=File.ReadAllText(file.FileName);
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){err.Text="请检查文件是否能正常读取。";}
        }));
        actions.Children.Add(ActionButton("查看记录",()=>{
            try
            {
                var data=CoreFeed.Import(box.Text);
                imported=new(data,$"已导入 {data.Count} 条离线记录",false,true);
                dlg.Close();Reset(this,new RoutedEventArgs());Resume();
            }
            catch(Exception ex)when(ex is System.Text.Json.JsonException or InvalidDataException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {err.Text="没找到有效的连接记录，请核对文件格式。";}
        },true));
        p.Children.Add(actions);
        dlg.ShowDialog();
    }
    void SiteKey(object sender,KeyEventArgs e){if(e.Key==Key.Enter)Diagnose(sender,e);}
    async void Diagnose(object sender,RoutedEventArgs e)
    {
        if(checking)return;
        checking=true;CheckSite.IsEnabled=false;ReportPanel.Children.Clear();
        try{
            var uri=Diagnostics.Normalize(Url.Text);
            Url.Text=uri.GetLeftPart(UriPartial.Authority);
            Explanation.Text="正在检查 "+uri.Host+"，请稍等…";
            string mode=Mode.SelectedIndex switch{1=>"direct",2=>"proxy",_=>"compare"};
            var d=await Diagnostics.Run(new(Url.Text,mode),stop.Token);
            Explanation.Text=d.Site+"  ·  "+d.Summary;
            var panels=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
            foreach(var r in d.Reports)
            {
                var col=new StackPanel{Margin=new Thickness(6,0,8,0)};
                col.Children.Add(Txt(r.Mode,17,"#443127",true));
                var failed=r.Steps.FirstOrDefault(s=>s.Status=="fail");
                string answer=failed==null?"收到网站回复 · HTTP "+r.Status:"卡在"+failed.Name;
                col.Children.Add(Box(Txt(answer,16,"#443127",true),failed!=null||r.Status>=400?"#FFE1D3":"#E1F5E6"));
                foreach(var step in r.Steps)
                {
                    string name=step.Name switch {"DNS 解析"=>"查找网站地址","路由选择"=>"选择出发网卡","TCP 连接"=>"尝试连接网站",
                        "连接代理"=>"联系代理程序","TLS 握手"=>"验证网站身份","HTTP 响应"=>"等待网站回复","代理隧道"=>"请代理转接网站",_=>step.Name};
                    col.Children.Add(Txt((step.Status=="fail"?"×  ":step.Status=="ok"?"✓  ":"!  ")+name+"    "+step.Ms+" ms",14,
                        step.Status=="fail"?"#C34327":"#376858",true));
                    col.Children.Add(Txt(step.Detail,13,"#765C4A"));
                    if(step.Advice!="")col.Children.Add(Box(Txt(step.Advice)));
                }
                panels.Children.Add(col);
            }
            ReportPanel.Children.Add(panels);
        }
        catch(ArgumentException ex){Explanation.Text=ex.Message;}
        catch(OperationCanceledException){Explanation.Text="体检已取消。";}
        catch(Exception){Explanation.Text="本次体检未完成，请确认网络状态后重试。";}
        finally{checking=false;CheckSite.IsEnabled=true;}
    }

    internal static int SmokeTest()
    {
        using var sampler=new Sampler();
        using var widget=new Widget(sampler);
        var win=new Dashboard(sampler,widget,true){Opacity=0,ShowInTaskbar=false};
        win.Show();
        Directory.CreateDirectory("artifacts");
        win.state=sampler.Capture();
        win.feed=new(CoreFeed.Parse(Tests.Fixture,Tests.Types),"测试样本 · 非真实浏览记录",false,true);
        win.RefreshData();
        void Capture(string name)
        {
            win.UpdateLayout();
            win.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            win.UpdateLayout();
            if(name=="native"&&win.Sites.Columns[1].ActualWidth<145)throw new InvalidOperationException("website column too narrow");
            var panel=(FrameworkElement)win.Content;
            var target=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
            target.Render(panel);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(target));
            using var f=File.Create(Path.Combine("artifacts",name+".png"));png.Save(f);
        }
        Capture("native");
        win.Query.Text="relay.example";
        if(win.Sites.Items.Count!=1)throw new InvalidOperationException("domain filter");
        win.Query.Text="";
        win.Browsers(win,new RoutedEventArgs());
        if(win.Sites.Items.Count==0)throw new InvalidOperationException("browser filter");
        win.Switch("flow");Capture("native-flow");
        win.Switch("network");Capture("native-network");
        win.Switch("probe");Capture("native-probe");
        win.Switch("daily");Capture("daily");
        if(win.Days.Items.Count!=7)throw new InvalidOperationException("daily rows");
        win.Days.SelectedIndex=1;
        if(win.DayTitle.Text!="昨天")throw new InvalidOperationException("history selection");
        win.Width=926;win.Height=625;Capture("daily-small");
        win.Width=1160;win.Height=800;
        win.Switch("stats");Capture("stats");
        if(win.RankList.Items.Count!=5 || win.Plot.Children.Count<8)throw new InvalidOperationException("apps chart");
        if(win.UsageAmount.Text!="未设置 · 不限量")throw new InvalidOperationException("unset budget");
        win.demoBudget=new(BudgetKind.Proxy,10*Budget.GB);
        win.Period.SelectedIndex=3;
        win.RankingChanged(win.NodesTab,new RoutedEventArgs());
        win.Width=926;win.Height=625;Capture("nodes");
        if(win.RankList.Items.Count!=3 || win.RankList.ActualHeight<125)throw new InvalidOperationException("node layout");
        win.Close();
        Console.WriteLine("PASS native-window filter flow network diagnosis daily history stats graph nodes");
        return 0;
    }
}
