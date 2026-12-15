namespace NetLens;

internal static class UsageTests
{
    internal static DailyRow[] Preview()
    {
        Volume MB(int n)=>new(n*1048576L,n*81200L);
        return new[]{2240,746,1723,3621,500,1324,2022}.Select((n,index)=>
            new DailyRow(DateOnly.FromDateTime(DateTime.Today.AddDays(-index)),
            new(MB(n),index%3==2?null:MB(n/20),MB(n/3),MB(n/2),MB(n/25)))).ToArray();
    }
    internal static int Background()
    {
        string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try
        {
            var meter=new TrafficMonitor(file,0);
            using(var sampler=new Sampler(monitor:meter))
            {
                Thread.Sleep(2500);
                if(sampler.WidgetVisible || meter.Port!=0 || meter.Latest.Online)
                    throw new InvalidOperationException("not in tray mode");
            }
            var stored=new UsageBook(file).History();
            if(stored.Length==0 || !stored.Any(d=>d.Value.Wifi!=null || d.Value.Other!=null) ||
               stored.Any(d=>d.Value.Relay!=null))
                throw new InvalidOperationException("no physical adapter or incorrect offline accounting");
            Console.WriteLine("PASS tray hidden physical-adapter offline-proxy flush reload");
            return 0;
        }
        finally{File.Delete(file);}
    }
    public static void Run()
    {
        void Check(bool valid,string message)
        {
            if(!valid)throw new InvalidOperationException(message);
        }
        DateTime start=new(2026,12,14,23,59,59,DateTimeKind.Local);
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try
        {
            var a=new UsageBook(path);
            void Read(UsageBook b,int sec,long n)=>b.Network(start.AddSeconds(sec),[
                new("A",true,new(n,n)),new("B",false,new(3*n,0)),new("C",true,new(2*n,0))]);
            Read(a,0,1000);Read(a,2,1100);
            var list=a.History();
            Check(list.Length==2 && list.All(x=>x.Value.Wifi==new Volume(150,50) &&
                x.Value.Other==new Volume(150,0)),"split");
            Read(a,3,10);Read(a,4,11);Read(a,5,11);
            Check(a.History()[0].Value.Wifi==new Volume(153,51),"counter reset");
            a.Flush();
            var b=new UsageBook(path);
            Read(b,6,90000);Read(b,7,90002);
            Check(b.History()[0].Value.Wifi==new Volume(159,53),"restart");
            Console.WriteLine("PASS wifi ethernet midnight reset restart");
            const string input="""
            {"downloadTotal":5000000100,"uploadTotal":300,"connections":[
              {"id":"abc","metadata":{"type":"Tun","host":"relay.example"},"chains":["测试节点 A"],"download":5000000000,"upload":10},
              {"id":"def","metadata":{"type":"Tun"},"chains":["DIRECT"],"download":10,"upload":20}]}
            """;
            var sessions=CoreFeed.Parse(input,Tests.Types,out var total);
            Check(total==new Volume(5000000100,300),"64 bit counters");
            Feed Make(int n)=>new([sessions[0] with{Bytes=new(5000000000L+3*n,10+n)},
                sessions[1] with{Bytes=new(10+n,20+2*n)}],"",true,Total:total+new Volume(5*n,4*n));
            void Poll(int sec,Feed feed,int port=9090)=>b.Core(start.AddSeconds(sec),port,feed);
            Poll(0,Make(0));Poll(2,Make(10));Poll(3,Make(10));Poll(4,Make(500) with{Imported=true});
            Poll(5,new([],"offline"));Poll(6,Make(55));Poll(7,Make(100),9091);
            Poll(8,Make(0),9091);Poll(9,Make(1),9091);
            var day=b.History()[0].Value;
            Check(day.Relay==new Volume(18,6) && day.Direct==new Volume(6,12)
                && day.Unknown==new Volume(6,6),"proxy deltas and gaps");
            var newConn=sessions[0] with{Id="new",Bytes=new(2,1),Started=new DateTimeOffset(start.AddSeconds(9.5))};
            Poll(10,new([newConn,newConn],"",true),9091);
            Check(b.History()[0].Value.Relay==new Volume(20,7),"dedup new connection");
            b.Flush();
            var saved=File.ReadAllText(path);
            Check(!saved.Contains("abc") && !saved.Contains("relay.example") && !saved.Contains("sourceIP") && saved.Contains("Nodes"),"privacy");
            var restored=new UsageBook(path).History()[0].Value;
            Check(restored with {Ranks=null}==b.History()[0].Value with {Ranks=null} &&
                restored.Ranks!.Nodes["测试节点 A"]==new Volume(20,7),"proxy restart");
            File.WriteAllText(path,"bad");
            var bad=new UsageBook(path);
            Read(bad,1,21);bad.Flush();
            Check(bad.Warning!="" && File.ReadAllText(path)=="bad","corrupt file preserved");
            Console.WriteLine("PASS proxy direct unclassified dedup offline import persistence privacy");
        }
        finally{File.Delete(path);}
    }
}
