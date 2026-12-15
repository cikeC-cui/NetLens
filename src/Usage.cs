using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetLens;

internal readonly record struct Volume(long Down,long Up)
{
    [JsonIgnore] public long Total=>Down+Up;
    public static Volume operator +(Volume a,Volume b)=>new(a.Down+b.Down,a.Up+b.Up);
    public static Volume operator -(Volume a,Volume b)=>new(a.Down-b.Down,a.Up-b.Up);
    public bool Covers(Volume other)=>Down>=other.Down && Up>=other.Up;
    public Volume Scale(double f)=>new((long)(Down*f),(long)(Up*f));
    public static string Human(long n)
    {
        string[] unit=["B","KB","MB","GB","TB","PB","EB"];
        int i=0;double b=n;
        while(b>=1024 && i<unit.Length-1){i++;b/=1024;}
        return $"{b:0.##} {unit[i]}";
    }
    public override string ToString()=>Human(Total);
    [JsonIgnore] public string Detail=>$"↓ {Human(Down)}    ↑ {Human(Up)}";
}

internal record NicSample(string Id,bool Wifi,Volume Bytes);
internal sealed record DayUsage(Volume? Wifi=null,Volume? Other=null,Volume? Relay=null,
    Volume? Direct=null,Volume? Unknown=null,Ranking? Ranks=null)
{
    static Volume? Add(Volume? a,Volume? b)=>b is null?a:a.GetValueOrDefault()+b.Value;
    public DayUsage Plus(DayUsage b)=>new(Add(Wifi,b.Wifi),Add(Other,b.Other),Add(Relay,b.Relay),
        Add(Direct,b.Direct),Add(Unknown,b.Unknown),Ranking.Merge(Ranks,b.Ranks));
    public DayUsage Part(double fraction,bool remainder)
    {
        Volume? Split(Volume? v)=>remainder?v-v?.Scale(fraction):v?.Scale(fraction);
        return new(Split(Wifi),Split(Other),Split(Relay),Split(Direct),Split(Unknown),Ranks?.Part(fraction,remainder));
    }
}

internal sealed class UsageBook
{
    readonly object sync=new();
    readonly SortedDictionary<DateOnly,DayUsage> days=new();
    readonly string? path;
    Dictionary<string,NicSample> adapters=new();
    Dictionary<string,Volume> connections=new();
    DateTime? nicAt,coreAt;
    int source;
    Volume? lastTotal;
    bool dirty,loadFailed;
    public volatile string Warning="";
    public volatile string CoreStatus="正在等待 FlClash 数据";
    public UsageBook(string? file=null)
    {
        path=file;
        if(path==null || !File.Exists(path))return;
        try
        {
            var saved=JsonSerializer.Deserialize<SortedDictionary<DateOnly,DayUsage>>(File.ReadAllBytes(path));
            if(saved==null || saved.Values.Any(x=>x==null || x.Ranks is {Apps:null} or {Nodes:null}))throw new JsonException();
            days=saved;
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        {
            loadFailed=true;
            Warning="旧账本读取失败，已保留原文件，本次仅在内存统计。";
        }
    }
    public KeyValuePair<DateOnly,DayUsage>[] History()
    {
        lock(sync)return days.Reverse().ToArray();
    }
    public void Flush()
    {
        lock(sync)
        {
            if(path==null || !dirty || loadFailed)return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(days));
                File.Move(path+".tmp",path,true);
                dirty=false;Warning="";
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            { Warning="保存失败，正在内存中统计，稍后重试。"; }
        }
    }
    void Credit(DateTime now,DateTime previous,DayUsage value)
    {
        void Add(DateTime time,DayUsage delta)
        {
            var key=DateOnly.FromDateTime(time);
            var old=days.GetValueOrDefault(key);
            var updated=(old??new DayUsage()).Plus(delta);
            if(old!=updated){days[key]=updated;dirty=true;}
        }
        // If a short sampling interval straddles midnight, split once, preserving integer totals.
        if(previous.Date==now.Date.AddDays(-1) && (now-previous).TotalMinutes<=1)
        {
            double f=(now.Date-previous).TotalSeconds/(now-previous).TotalSeconds;
            Add(previous,value.Part(f,false));
            Add(now,value.Part(f,true));
        }
        else Add(now,value);
        while(days.Count>90)days.Remove(days.First().Key);
    }
    public void Network(DateTime now,IEnumerable<NicSample> list)
    {
        lock(sync)
        {
            DayUsage data=new();
            var current=new Dictionary<string,NicSample>();
            foreach(var item in list)
            {
                if(!current.TryAdd(item.Id,item))continue;
                Volume d=default;
                if(adapters.TryGetValue(item.Id,out var old) && old.Wifi==item.Wifi &&
                   item.Bytes.Covers(old.Bytes) && (nicAt?.Date==now.Date || now-nicAt<TimeSpan.FromMinutes(1)))
                    d=item.Bytes-old.Bytes;
                data=data.Plus(item.Wifi?new(Wifi:d):new(Other:d));
            }
            adapters=current;
            Credit(now,nicAt??now,data);
            nicAt=now;
        }
    }

    public void Core(DateTime now,int port,Feed sample)
    {
        lock(sync)
        {
            if(sample.Imported)return;
            if(!sample.Online)
            {
                coreAt=null;connections.Clear();lastTotal=null;
                CoreStatus=port==0?"FlClash 未接入 · 只统计网卡":"FlClash 未接通 · 代理统计暂停";
                return;
            }
            bool fresh=coreAt==null || source!=port || now<coreAt || now-coreAt>TimeSpan.FromMinutes(1) ||
                (sample.Total is Volume t && lastTotal is Volume prev && !t.Covers(prev));
            var current=new Dictionary<string,Volume>();
            Ranking? ranks=null;
            Volume relay=default,direct=default,unknown=default;
            foreach(var s in sample.Sessions)
            {
                if(s.Id=="" || s.Bytes is not Volume bytes || !current.TryAdd(s.Id,bytes) || fresh)continue;
                if(!connections.TryGetValue(s.Id,out var old) &&
                   !(s.Started?.LocalDateTime>=coreAt && s.Started?.LocalDateTime<=now))continue;
                if(!bytes.Covers(old))continue;
                var d=bytes-old;
                var result=Routing.Decide(s.Chain.FirstOrDefault()??"",s.NodeType);
                if(d.Total>0)(ranks??=Ranking.Empty()).Count(s,result,d);
                switch(result)
                {
                    case Verdict.Relay: relay+=d;break;
                    case Verdict.Direct: direct+=d;break;
                    default: unknown+=d;break;
                }
            }
            if(!fresh && sample.Total is Volume total && lastTotal is Volume before)
            {
                var delta=total-before;
                // A short-lived connection may disappear between polls. Never call that gap a proxy.
                if(delta.Covers(relay+direct))
                {
                    if(!delta.Covers(relay+direct+unknown) && ranks!=null)ranks.Apps.Clear();
                    unknown=delta-relay-direct;
                }
                else {relay=direct=default;unknown=delta;ranks=null;}
            }
            if(current.Count>0 || sample.Total!=null)
            {
                bool missing=current.Count==0 && sample.Sessions.Count>0;
                Credit(now,fresh?now:coreAt!.Value,new(Relay:missing?null:relay,Direct:missing?null:direct,Unknown:unknown,Ranks:ranks));
                CoreStatus=missing?"缺少分流计数 · 只记录未分清":sample.Total==null?
                    "已接入 · 仅计可见连接":"FlClash 已接入 · 代理和直连为采样估算";
            }
            else CoreStatus="已接入 · 等待流量计数";
            coreAt=now;source=port;lastTotal=sample.Total;connections=current;
        }
    }
}

// One reader for both the dashboard and the tray. Imported snapshots never enter the ledger.
internal sealed class TrafficMonitor : IDisposable
{
    readonly CancellationTokenSource stop=new();
    readonly Task loop;
    readonly object settings=new();
    int manual=-1,revision;
    public volatile int Port;
    public volatile Feed Latest=new([],"正在读取…");
    public readonly UsageBook Book;
    public Budget Plan {get;private set;}=new();
    public string BudgetWarning {get;private set;}="";
    public bool ChangePlan(Budget value)
    {
        try
        {
            value.Save(Budget.FileName);
            Plan=value;BudgetWarning="";
            return true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {BudgetWarning="预算保存失败，请检查本地文件权限";return false;}
    }
    public TrafficMonitor(string? file=null,int port=-1)
    {
        Book=new(file??Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"NetLens","daily.json"));
        if(file==null)
        {
            try{Plan=Budget.Load(Budget.FileName);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
            {BudgetWarning="预算读取失败，请重新设置";}
        }
        manual=port;
        loop=Task.Run(Run);
    }
    public void SetPort(int value)
    {
        lock(settings)
        {
            manual=value;revision++;Port=Math.Max(value,0);
            Latest=new([],"接入设置已更新，等待刷新");
            Book.Core(DateTime.Now,Port,Latest);
        }
    }
    async Task Run()
    {
        using var reader=new CoreFeed();
        long nextSave=0,checkPort=0;
        int seen=-1;
        while(!stop.IsCancellationRequested)
        {
            int stamp,configured;
            lock(settings){stamp=revision;configured=manual;}
            int port=Port;
            Feed feed;
            try
            {
                if(seen!=stamp || Environment.TickCount64>=checkPort)
                {
                    port=configured<0?CoreFeed.ConfiguredPort():configured;
                    seen=stamp;checkPort=Environment.TickCount64+15000;
                }
                feed=await reader.Read(port,stop.Token);
            }
            catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {feed=new([],"读取失败，稍后重试");}
            if(stop.IsCancellationRequested)break;
            lock(settings)
            {
                if(stamp!=revision)continue;
                Port=port;Latest=feed;
                Book.Core(DateTime.Now,port,feed);
            }
            if(Environment.TickCount64>=nextSave)
            {
                Book.Flush();nextSave=Environment.TickCount64+15000;
            }
            await Task.Delay(2000,stop.Token);
        }
    }
    public void Dispose()
    {
        stop.Cancel();
        try{loop.GetAwaiter().GetResult();}
        catch(OperationCanceledException){}
        finally{Book.Flush();stop.Dispose();}
    }
}
