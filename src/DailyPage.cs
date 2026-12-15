using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orientation = System.Windows.Controls.Orientation;

namespace NetLens;

internal sealed record DailyRow(DateOnly Date,DayUsage Usage)
{
    public string Label=>Date.ToString("yyyy-MM-dd");
    public string Wifi=>Usage.Wifi?.ToString()??"—";
    public string Other=>Usage.Other?.ToString()??"—";
    public string Relay=>Usage.Relay?.ToString()??"—";
    public string Direct=>Usage.Direct?.ToString()??"—";
    public string Unknown=>Usage.Unknown?.ToString()??"—";
}

public partial class Dashboard
{
    readonly ObservableCollection<DailyRow> history=new();
    bool filling;
    DailyRow? lastDrawn;
    DateOnly? chosen;
    static DateOnly Today=>DateOnly.FromDateTime(DateTime.Today);

    void ShowUsage()
    {
        var book=sampler.Traffic?.Book;
        var list=test?UsageTests.Preview():book!.History().Select(x=>new DailyRow(x.Key,x.Value)).ToArray();
        var today=Today;
        if(list.Length==0 || list[0].Date!=today)list=[new(today,new()),..list];
        MeterStatus.Text=test?"演示数据  ·  非真实流量":book!.Warning.Length>0?book.Warning:book.CoreStatus;
        UsageConnect.Content=imported!=null?"退出导入":sampler.Traffic?.Latest.Online==true?"接入设置":"接入 FlClash";
        Stamp.Text=DateTime.Now.ToString("HH:mm:ss")+"  更新";
        Note.Text="午夜自动换日   ·   暂停刷新不影响记账   ·   直连和代理仅指 FlClash 的分流结果";
        filling=true;
        try
        {
            Days.ItemsSource??=history;
            if(history.Count!=list.Length || history[0].Date!=list[0].Date)
            {
                history.Clear();
                foreach(var row in list)history.Add(row);
            }
            else for(int i=0;i<list.Length;i++)if(history[i]!=list[i])history[i]=list[i];
            Days.SelectedItem=history.FirstOrDefault(r=>r.Date==chosen)??history[0];
        }
        finally{filling=false;}
        DrawDay();
    }
    void DaySelected(object sender,SelectionChangedEventArgs e)
    {
        if(filling || Days.SelectedItem is not DailyRow row)return;
        chosen=row.Date==Today?null:row.Date;
        DrawDay();
    }
    void TodayClick(object sender,RoutedEventArgs e)
    {
        chosen=null;
        if(history.Count==0)return;
        Days.SelectedIndex=0; Days.ScrollIntoView(history[0]);
        DrawDay();
    }
    void DrawDay()
    {
        if(Days.SelectedItem is not DailyRow row)return;
        DayTitle.Text=row.Date==Today?"今天":row.Date==Today.AddDays(-1)?"昨天":row.Label;
        TitleLine.Text=row.Date==Today?"今天用了多少流量？":row.Label+" 的流量";
        if(lastDrawn==row)return;
        lastDrawn=row;
        DailyCards.Children.Clear();
        void Card(string label,Volume? amount,string ink,string bg,string empty)
        {
            var body=new StackPanel();
            body.Children.Add(Txt(label,14,ink,true));
            var total=Txt(amount?.ToString()??"—",25,ink,true);
            total.Margin=new Thickness(0,0,0,0);
            body.Children.Add(total);
            var detail=Txt(amount?.Detail??empty,13,ink);
            var fit=new Viewbox{Child=detail,StretchDirection=StretchDirection.DownOnly,
                HorizontalAlignment=System.Windows.HorizontalAlignment.Left,Height=27};
            body.Children.Add(fit);
            var tile=Box(body,bg);
            tile.Margin=new Thickness(5,0,5,0);
            tile.ToolTip=label+"  ·  "+(amount?.Detail??empty);
            DailyCards.Children.Add(tile);
        }
        var d=row.Usage;
        Card("Wi-Fi",d.Wifi,"#225E75","#DAF0F6","当天没有 Wi-Fi 数据");
        Card("有线等其他实体网卡",d.Other,"#855023","#FFEACC","当天没有其他网卡数据");
        Card("FlClash  ·  走代理",d.Relay,"#694293","#EDE2FA","当天没有代理分流数据");
        Card("FlClash  ·  直连",d.Direct,"#276143","#DDF2E0","当天没有直连分流数据");
    }
}
