namespace NetLens;

internal static class PlusTests
{
    internal static KeyValuePair<DateOnly,DayUsage>[] Sample()
    {
        Volume MB(long n)=>new(n*1048576L,n*65536L);
        var ranks=new Ranking(new(){
            {"Google Chrome",MB(1580)},{"微信",MB(721)},{"Microsoft Edge",MB(520)},
            {"ChatGPT",MB(396)},{"VS Code",MB(125)}
        },new(){{"日本 · 东京 01",MB(1223)},{"美国 · 西雅图 02",MB(525)},{"新加坡 03",MB(212)}});
        var today=DateOnly.FromDateTime(DateTime.Today);
        return Enumerable.Range(0,4).Select(i=>KeyValuePair.Create(today.AddDays(-i),
            new DayUsage(MB(3550),null,MB(1960),MB(1382),MB(18),ranks))).ToArray();
    }
    public static Speed[] Speeds()=>Enumerable.Range(0,60).Select(i=>
        new Speed(i*1000L,1048576*(1.6+Math.Sin(i*.28)+.38*Math.Cos(i*1.7)+(i%17==4?1.4:0)),
            245760*(1.5+Math.Sin(i*.47)+(i%19==6?1.8:0)))).ToArray();
    static void Require(bool check,string label)
    {
        if(!check)throw new InvalidOperationException(label);
    }
    public static int Shortcut()
    {
        var link=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".lnk");
        try
        {
            Startup.Set(true,link);Startup.Set(true,link);
            Require(Startup.IsEnabled(link),"startup readback");
            Startup.Set(false,link);
            Require(!File.Exists(link),"startup cleanup");
            Console.WriteLine("PASS startup shortcut create verify idempotent remove");
            return 0;
        }
        finally{File.Delete(link);}
    }
    public static void Run()
    {
        var now=new DateTime(2026,12,14,23,59,59,DateTimeKind.Local);
        var today=DateOnly.FromDateTime(now.AddSeconds(2));
        var book=new UsageBook();
        var raw=CoreFeed.Parse(Tests.Fixture,Tests.Types);
        Feed Read(int n)=>new([
            raw[1] with{Process="chrome.exe",Id="a",Bytes=new(8*n,4*n)},
            raw[1] with{Process="chrome.exe",Id="b",Bytes=new(8*n,4*n)},
            raw[0] with{Process="weixin.exe",Id="c",Bytes=new(2*n,2*n)},
            raw[3] with{Process="",Id="d",Bytes=new(6*n,0)}
        ],"",true,Total:new(26*n,10*n));
        book.Core(now,9090,Read(1));
        book.Core(now.AddSeconds(2),9090,Read(3));
        book.Core(now.AddSeconds(3),9090,Read(3));
        book.Core(now.AddSeconds(4),9090,Read(20) with{Imported=true});
        var d=book.History();
        var apps=TrafficStats.Rows(d,today,0,false);
        var nodes=TrafficStats.Rows(d,today,1,true);
        Require(apps.Length==3 && apps[0].Name=="Google Chrome" && apps[0].Value.Total==24
            && apps[1].Name=="未知软件" && apps[2].Name=="微信","apps");
        Require(nodes.Length==2 && nodes[0].Name=="测试节点 A" && nodes[0].Value.Total==24 &&
            nodes.Sum(x=>x.Value.Total)==d[1].Value.Relay!.Value.Total,"node grouping");
        Require(TrafficStats.Rows(d,today,2,true)[0].Value.Total==48 &&
            TrafficStats.Rows(d,today,3,false)[0].Value.Total==48,"week month");
        Require(TrafficStats.Rows(d,today.AddDays(7),2,true).Length==0,"period end");
        Console.WriteLine("PASS app-rank node-rank direct-excluded midnight periods dedup");
        var file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try
        {
            var plan=new Budget(BudgetKind.Proxy,100);
            Require(plan.Used(d,today)==60 && plan.Used(d,new(2027,1,1))==null,"month boundary");
            Require(plan.Check(today,79)==plan && new Budget().Check(today,999)==new Budget(),"unset");
            var warning=plan.Check(today,80);
            Require(warning.Notified==80 && warning.Check(today,92)==warning &&
                warning.Check(today,101).Notified==100 && warning.Check(today.AddMonths(1),82)!=warning,"alerts");
            warning.Save(file);
            Require(Budget.Load(file)==warning,"settings");
            File.WriteAllText(file,"""{"2026-12-15":{"Wifi":{"Down":12,"Up":4},"Other":{"Down":8,"Up":2}}}""");
            var old=new UsageBook(file).History();
            Require(new Budget(BudgetKind.Wifi).Used(old,today)==16 &&
                new Budget(BudgetKind.Physical).Used(old,today)==26 && TrafficStats.Rows(old,today,0,false).Length==0,"legacy");
        }
        finally{File.Delete(file);}
        Console.WriteLine("PASS budget-off month-reset wifi physical proxy alerts-80-100 settings legacy");
    }
}
