using System.Text.Json;

namespace NetLens;

internal sealed record Ranking(Dictionary<string,Volume> Apps,Dictionary<string,Volume> Nodes)
{
    public static Ranking Empty()=>new(new(),new());
    public static void Add(Dictionary<string,Volume> table,string name,Volume delta)
    {
        if(delta.Total<=0)return;
        if(table.Count>=512 && !table.ContainsKey(name))name="其他（合并）";
        table[name]=table.GetValueOrDefault(name)+delta;
    }
    public void Count(Session session,Verdict result,Volume bytes)
    {
        string app=Routing.Friendly(session.Process);
        Add(Apps,string.IsNullOrWhiteSpace(app)?"未知软件":app,bytes);
        if(result==Verdict.Relay)
        {
            string name=session.Chain.FirstOrDefault()??"";
            if(string.IsNullOrWhiteSpace(name) || name.Contains("://") || name.Contains('@'))name="未命名节点";
            Add(Nodes,name,bytes);
        }
    }
    public static Ranking? Merge(Ranking? a,Ranking? b)
    {
        if(b==null)return a;
        if(a==null)return b;
        var result=new Ranking(new(a.Apps),new(a.Nodes));
        foreach(var p in b.Apps)Add(result.Apps,p.Key,p.Value);
        foreach(var p in b.Nodes)Add(result.Nodes,p.Key,p.Value);
        return result;
    }
    public Ranking Part(double fraction,bool remainder)
    {
        Dictionary<string,Volume> Split(Dictionary<string,Volume> items)
        {
            var result=new Dictionary<string,Volume>();
            Volume running=default,allocated=default;
            foreach(var p in items)
            {
                running+=p.Value;
                var target=running.Scale(fraction);
                var first=target-allocated;
                Add(result,p.Key,remainder?p.Value-first:first);
                allocated=target;
            }
            return result;
        }
        return new(Split(Apps),Split(Nodes));
    }
}

internal record RankRow(int Index,string Name,Volume Value,double Percent)
{
    public string Total=>Value.ToString();
    public string Down=>Volume.Human(Value.Down);
    public string Up=>Volume.Human(Value.Up);
    public string Share=>Percent.ToString("0.#")+"%";
}

internal enum BudgetKind { Proxy, Wifi, Physical }
internal sealed record Budget(BudgetKind Kind=BudgetKind.Proxy,long Limit=0,int AlertMonth=0,int Notified=0)
{
    public const long GB=1024L*1024*1024;
    public string Label=>Kind switch{BudgetKind.Proxy=>"代理",BudgetKind.Wifi=>"Wi-Fi",_=>"全部实体网卡"};
    public static string FileName=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetLens","budget.json");
    public static Budget Load(string path)
    {
        if(!File.Exists(path))return new();
        var value=JsonSerializer.Deserialize<Budget>(File.ReadAllBytes(path));
        if(value==null || !Enum.IsDefined(value.Kind) || value.Limit<0 || value.Limit>1000000L*GB)
            throw new JsonException();
        return value;
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(path+".tmp",path,true);
    }
    public long? Used(IEnumerable<KeyValuePair<DateOnly,DayUsage>> days,DateOnly today)
    {
        long? used=null;
        foreach(var (date,d) in days)
        {
            if(date<new DateOnly(today.Year,today.Month,1) || date>today)continue;
            Volume? value=Kind switch{
                BudgetKind.Proxy=>d.Relay,
                BudgetKind.Wifi=>d.Wifi,
                _=>d.Wifi==null && d.Other==null?null:d.Wifi.GetValueOrDefault()+d.Other.GetValueOrDefault()
            };
            if(value.HasValue)used=used.GetValueOrDefault()+value.Value.Total;
        }
        return used;
    }
    public Budget Check(DateOnly now,long? used)
    {
        if(Limit<=0 || used==null)return this;
        int month=now.Year*100+now.Month;
        int threshold=used>=Limit?100:used>=Limit*0.80m?80:0;
        return threshold>(AlertMonth==month?Notified:0)?this with{AlertMonth=month,Notified=threshold}:this;
    }
}

internal static class TrafficStats
{
    public static RankRow[] Rows(IEnumerable<KeyValuePair<DateOnly,DayUsage>> days,DateOnly today,int period,bool nodes)
    {
        var start=period switch{1=>today.AddDays(-1),2=>today.AddDays(-6),3=>new DateOnly(today.Year,today.Month,1),_=>today};
        var end=period==1?start:today;
        Dictionary<string,Volume> table=new(StringComparer.Ordinal);
        foreach(var (date,d) in days)
        {
            if(date<start || date>end || d.Ranks==null)continue;
            foreach(var p in nodes?d.Ranks.Nodes:d.Ranks.Apps)
                table[p.Key]=table.GetValueOrDefault(p.Key)+p.Value;
        }
        long sum=table.Values.Sum(x=>x.Total);
        return table.Where(x=>x.Value.Total>0).OrderByDescending(x=>x.Value.Total).ThenBy(x=>x.Key)
            .Select((x,i)=>new RankRow(i+1,x.Key,x.Value,100d*x.Value.Total/Math.Max(1,sum))).ToArray();
    }
}
