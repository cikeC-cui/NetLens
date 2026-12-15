using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetLens;

internal enum Verdict { Direct, Relay, Unknown, Local, Blocked }

internal record Entry(string App, string Site, string Attaches, Verdict Result, string Node,
    string Rule, string Evidence, string Destination, string Source, string Protocol,
    string Bucket, Link? Socket=null)
{
    public string VerdictName => Result switch
    {
        Verdict.Direct => "直连", Verdict.Relay => "走代理", Verdict.Local => "仅本机",
        Verdict.Blocked => "已拦截", _ => "未确认"
    };
    public bool IsBrowser => App is "Google Chrome" or "Microsoft Edge" or "Firefox" or "Brave" or "Vivaldi" or "Opera";
    public string Why => Result switch {
        Verdict.Direct => "这条连接由分流内核选择直连，没有使用其代理节点。系统的其他 VPN 仍可能接管。",
        Verdict.Relay => "分流内核为这条连接选择了代理节点：" + Node + "。这是节点名称，不一定是实际地理位置。",
        Verdict.Blocked => "这条记录显示规则拒绝了连接。请在代理软件中核对命中规则。",
        Verdict.Local => "软件只连接到了电脑里的另一个程序，未确认是否由它继续向外转发。",
        _ when Socket?.Kind=="proxy" => "只看到软件把请求交给了代理入口，它既可以选直连，也可以选节点。需要该连接的分流记录。",
        _ when Socket?.Kind is "vpn" or "virtual" => "网卡信息只表示这条连接用到了虚拟接口，不能证明是 TUN 或选了代理节点。",
        _ when Bucket=="core" => "这是代理软件自己的连接，可能汇集多个网站，不会把它推断成浏览器的访问。",
        _ => "只看到连接使用的网卡或入口，没有足够的记录来判断是否经过代理。"
    };
}
internal record Session(string Process, string Host, string Src, int Port, string Dst, int Target,
    string Protocol, string Inbound, int InPort, string[] Chain, string Rule, string NodeType,
    string Id="", Volume? Bytes=null, DateTimeOffset? Started=null);
internal record Feed(List<Session> Sessions,string Status,bool Online=false,bool Imported=false,Volume? Total=null);
internal record SiteRow(Entry First, int Count, string? Icon, Entry[] Entries)
{
    public string App => First.App;
    public string Site => First.Site;
    public string Route => First.Attaches;
    public string Result => First.VerdictName;
    public string Node => First.Node.Length!=0 ? First.Node : First.Result==Verdict.Local?"不适用":"—";
    public string Color => First.Result switch { Verdict.Direct=>"#217147", Verdict.Relay=>"#6847A1",
        Verdict.Blocked=>"#AB352A", Verdict.Local=>"#566A7F", _=>"#945617" };
    public string Bg => First.Result switch { Verdict.Direct=>"#DFF3E4", Verdict.Relay=>"#EEE5FC",
        Verdict.Blocked=>"#FFE7DF", Verdict.Local=>"#E9EFF6", _=>"#FFF0D1" };
}

internal static class Routing
{
    internal static string Friendly(string raw)
    {
        string n=Path.GetFileName(raw.Replace('/','\\'));
        if(n.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))n=n[..^4];
        return n.ToLowerInvariant() switch { "chrome"=>"Google Chrome","msedge"=>"Microsoft Edge","firefox"=>"Firefox",
            "brave"=>"Brave","opera"=>"Opera","vivaldi"=>"Vivaldi","code"=>"VS Code","weixin" or "wechat"=>"微信",
            ""=>"未知软件",_=>n };
    }
    internal static bool Core(string n) => Regex.IsMatch(n,@"^(flclashcore|mihomo.*|clash(-.*)?|verge-mihomo.*|sing-box|xray|v2ray)$",RegexOptions.IgnoreCase);

    // A group's friendly name is not its exit. Mihomo Chain.Last() returns element zero.
    internal static Verdict Decide(string node,string type)
    {
        string t=type.Trim().ToUpperInvariant();
        if(t is "DIRECT")return Verdict.Direct;
        if(t is "REJECT" or "REJECTDROP" or "REJECT-DROP")return Verdict.Blocked;
        if(t is "SHADOWSOCKS" or "SHADOWSOCKSR" or "SOCKS5" or "HTTP" or "VMESS" or "VLESS" or "SNELL" or
            "TROJAN" or "HYSTERIA" or "HYSTERIA2" or "WIREGUARD" or "TUIC" or "SSH" or "ANYTLS" or "MIERU" or
            "SUDOKU" or "TRUSTTUNNEL" or "MASQUE" or "OPENVPN" or "SHADOWQUIC")return Verdict.Relay;
        return node.ToUpperInvariant() switch { "DIRECT"=>Verdict.Direct, "REJECT" or "REJECT-DROP"=>Verdict.Blocked, _=>Verdict.Unknown };
    }
    static string Ip(string ip) => IPAddress.TryParse(ip,out var a)?(a.IsIPv4MappedToIPv6?a.MapToIPv4():a).ToString():ip;
    static string Addr(string ip,int port) => string.IsNullOrEmpty(ip)?"—":port==0?ip:ip.Contains(':')?$"[{ip}]:{port}":$"{ip}:{port}";
    static bool IsTun(Session s)=>s.Inbound.Equals("Tun",StringComparison.OrdinalIgnoreCase);
    static bool Matches(Session s,Link x,Snapshot snap)
    {
        if(s.Protocol!="TCP"||s.Port==0||s.Src==""||Ip(s.Src)!=x.Local||x.Port!=s.Port)return false;
        if(s.Process.Length>0&&!Friendly(s.Process).Equals(Friendly(snap.Apps[x.Pid].Name),StringComparison.OrdinalIgnoreCase))return false;
        if(IsTun(s))return x.Kind is not ("local" or "proxy") && x.Target==s.Target &&
            (Ip(s.Dst)==x.Remote || (x.Kind is "vpn" or "virtual" && s.Process.Length>0));
        return x.Kind=="proxy" && (s.InPort==x.Target ||
            (s.InPort==0 && x.Peer.HasValue && Core(snap.Apps[x.Peer.Value].Name)));
    }
    public static List<Entry> Collect(Snapshot snap, Feed feed, IReadOnlyDictionary<string,string[]> dns)
    {
        var bySource=snap.Links.ToLookup(x=>x.Port);
        HashSet<Link> consumed=new();
        List<Entry> rows=new();
        foreach(var s in feed.Sessions)
        {
            var candidates=feed.Imported?[]:bySource[s.Port].Where(x=>Matches(s,x,snap)).Take(2).ToArray();
            Link? link=candidates.Length==1?candidates[0]:null;
            if(link!=null)consumed.Add(link);
            string app=Friendly(link==null?s.Process:snap.Apps[link.Pid].Name);
            string node=s.Chain.FirstOrDefault()??"";
            string why=feed.Imported?"导入的分流记录":"本机分流记录";
            if(link!=null)why+=" · 已核对 Windows 源地址与端口";
            string inbound=IsTun(s)?"TUN 接管":s.Inbound.ToUpperInvariant() switch {
                "HTTP" or "HTTPS" or "SOCKS4" or "SOCKS5" or "MIXED"=>"代理入口",
                ""=>"入口未知", _=>s.Inbound
            };
            string route=string.Join(" → ",s.Chain.Reverse());
            if(route.Length!=0)why+="\n分流链："+route+(s.NodeType==""?"":"（"+s.NodeType+"）");
            string dst=Addr(s.Dst,s.Target);
            string site=s.Host.Length!=0?s.Host:dst=="—"?"未提供域名":dst;
            rows.Add(new(app,site,inbound,Decide(node,s.NodeType),node,s.Rule,why,dst,Addr(s.Src,s.Port),s.Protocol,"feed",link));
        }
        if(feed.Imported)return rows;
        foreach(var x in snap.Links)
        {
            if(consumed.Contains(x))continue;
            string app=Friendly(snap.Apps[x.Pid].Name);
            var adapter=snap.Adapters.Find(a=>a.Index==x.Nic);
            string via=x.Kind switch {
                "proxy"=>"代理入口 · "+x.Channel,"local"=>"本机 · "+x.Channel,"vpn"=>"隧道网卡 · "+x.Channel,
                "virtual"=>"虚拟网卡 · "+x.Channel,"physical"=>adapter?.Type=="Wireless80211"?"Wi-Fi · "+x.Channel:"网卡 · "+x.Channel,
                _=>"网卡未知"
            };
            string site=x.Kind switch {
                "proxy"=>"代理未提供域名","local"=>"本机程序通信",_=>x.Remote
            };
            string dest=Addr(x.Remote,x.Target);
            string evidence=x.Basis;
            if(x.Kind is not ("proxy" or "local")&&dns.TryGetValue(x.Remote,out var names)&&names.Length>0)
            {
                site="可能是 "+names[0]+(names.Length>1?$" 等 {names.Length} 个域名":"");
                evidence+="\nDNS 缓存候选（共享 IP 不能确定域名）："+string.Join("、",names.Take(10));
            }
            if(x.Best is Decision d)evidence+=$"\n当前最佳路由：{d.Route.Prefix} → {d.Route.Gateway}，接口 {d.Route.Index}（不是历史路径）";
            rows.Add(new(app,site,via,x.Kind=="local"?Verdict.Local:Verdict.Unknown,"","",evidence,dest,Addr(x.Local,x.Port),"TCP",
                Core(app)?"core":x.Kind=="local"?"local":"windows",x));
        }
        return rows;
    }

    public static List<SiteRow> Group(IEnumerable<Entry> list, Snapshot snap) =>
        list.GroupBy(x=>(x.App,x.Site,x.Attaches,x.Result,x.Node,x.Bucket,Target:x.Socket?.Kind is "proxy" or "local"?x.Destination:""))
            .Select(g=>new SiteRow(g.First(),g.Count(),g.First().Socket is Link l?snap.Apps[l.Pid].Icon:null,g.ToArray()))
            .OrderByDescending(x=>x.First.Bucket=="feed").ThenByDescending(x=>x.First.IsBrowser)
            .ThenByDescending(x=>x.Count).ThenBy(x=>x.App).ThenBy(x=>x.Site).ToList();
}

internal sealed class CoreFeed : IDisposable
{
    readonly bool demo;
    public CoreFeed(bool demo=false){this.demo=demo;}
    readonly HttpClient client=new(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false})
        {Timeout=TimeSpan.FromSeconds(2),MaxResponseContentBufferSize=8*1024*1024};
    int knownPort;
    long nextTypes;
    Dictionary<string,string> types=new(StringComparer.Ordinal);
    public void Dispose()=>client.Dispose();
    public static int PortOf(string? value)
    {
        var m=Regex.Match(value?.Trim()??"", @"^(?:(?:http://)?(?:127\.0\.0\.1|localhost):)?(\d{1,5})/?$");
        return m.Success && ushort.TryParse(m.Groups[1].Value,out var number)?number:0;
    }

    public static int ConfiguredPort()
    {
        int user=PortOf(Environment.GetEnvironmentVariable("NETLENS_CONTROLLER"));
        if(user!=0)return user;
        foreach(string sub in new[]{"clash","flclash"})
        {
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"com.follow",sub,"config.yaml");
            if(!File.Exists(path))continue;
            try{
                foreach(string line in File.ReadLines(path).Take(500))
                    if(line.StartsWith("external-controller:",StringComparison.Ordinal))
                    {
                        string host=line.Split(':',2)[1].Split('#')[0].Trim().Trim('"','\'');
                        if(host.Contains(':')&&PortOf(host)>0)return PortOf(host);
                        break;
                    }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){ }
        }
        return 0;
    }

    static string Str(JsonElement e,string k)
    {
        if(e.ValueKind!=JsonValueKind.Object||!e.TryGetProperty(k,out var p)||p.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))return "";
        return Clean(p.ToString());
    }
    static int Number(JsonElement e,string k)=>ushort.TryParse(Str(e,k),out var v)?v:0;
    static string Clean(string n)=>new string(n.Take(256).Where(c=>!char.IsControl(c)).ToArray()).Trim();
    static string Domain(string value)=>Uri.CheckHostName(value.TrimEnd('.'))==UriHostNameType.Dns?value.TrimEnd('.').ToLowerInvariant():"";
    static string Address(string value)=>IPAddress.TryParse(value,out var ip)?ip.ToString():"";

    public static Dictionary<string,string> ReadTypes(JsonElement obj)
    {
        var map=new Dictionary<string,string>(StringComparer.Ordinal);
        if(obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty("proxies",out var p)&&p.ValueKind==JsonValueKind.Object)
            foreach(var node in p.EnumerateObject())map[node.Name]=Str(node.Value,"type");
        return map;
    }
    public static List<Session> Parse(string data,Dictionary<string,string>? map=null)
    {
        return Parse(data,map,out _);
    }
    static Volume? Bytes(JsonElement item,string suffix="")
    {
        if(long.TryParse(Str(item,"download"+suffix),out long down) && down>=0 &&
           long.TryParse(Str(item,"upload"+suffix),out long up) && up>=0)
            return new(down,up);
        return null;
    }
    internal static List<Session> Parse(string data,Dictionary<string,string>? map,out Volume? total)
    {
        if(data.Length>8*1024*1024)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=32});
        var obj=doc.RootElement;
        total=Bytes(obj,"Total");
        map??=ReadTypes(obj);
        if(obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty("connections",out var nested))obj=nested;
        if(obj.ValueKind==JsonValueKind.Null)return [];
        if(obj.ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
        var rows=new List<Session>();
        foreach(var x in obj.EnumerateArray().Take(20000))
        {
            if(x.ValueKind!=JsonValueKind.Object||!x.TryGetProperty("metadata",out var m)||m.ValueKind!=JsonValueKind.Object) continue;
            var nodes=x.TryGetProperty("chains",out var c)&&c.ValueKind==JsonValueKind.Array?
                c.EnumerateArray().Take(16).Select(n=>n.ValueKind==JsonValueKind.String?Clean(n.GetString()!):"").ToArray():[];
            var host=Domain(Str(m,"host"));
            if(host=="")host=Domain(Str(m,"sniffHost"));
            string proc=Str(m,"process");
            if(proc=="")proc=Path.GetFileName(Str(m,"processPath"));
            rows.Add(new(proc,host,Address(Str(m,"sourceIP")),Number(m,"sourcePort"),Address(Str(m,"destinationIP")),Number(m,"destinationPort"),
                Str(m,"network").ToUpperInvariant(),Str(m,"type"),Number(m,"inboundPort"),nodes,
                (Str(x,"rule")+" "+Str(x,"rulePayload")).Trim(),map.GetValueOrDefault(nodes.FirstOrDefault()??"")??"",
                Str(x,"id"),Bytes(x),DateTimeOffset.TryParse(Str(x,"start"),out var start)?start:null));
        }
        if(rows.Count==0&&obj.GetArrayLength()>0)throw new InvalidDataException();
        return rows;
    }

    public static List<Session> Import(string text)
    {
        if(text.TrimStart().StartsWith('{')||text.TrimStart().StartsWith("[{")||text.TrimStart().StartsWith("[\n"))return Parse(text);
        var list=new List<Session>();
        var pattern=new Regex(@"\[(TCP|UDP)\]\s+(\S+?):(\d+)(?:\(([^)\r\n]*)\))?\s+-->\s+([^:\s]+):(\d+)\s+(.*?)\s+using\s+([^\r\n]+)",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(150));
        foreach(var line in text.Split('\n').Take(8000))
        {
            if(line.Length>4096)continue;
            var m=pattern.Match(line);
            if(!m.Success)continue;
            string Field(int n)=>Clean(m.Groups[n].Value);
            var exit=Regex.Match(Field(8),@"\[([^]]+)\]$");
            string node=exit.Success?exit.Groups[1].Value:Field(8);
            if(!ushort.TryParse(Field(3),out var source)||!ushort.TryParse(Field(6),out var target))continue;
            list.Add(new(Field(4),Domain(Field(5)),Address(Field(2)),source,Address(Field(5)),target,
                Field(1).ToUpperInvariant(),"",0,[node],Field(7),""));
        }
        if(list.Count==0)throw new InvalidDataException();
        return list;
    }

    async Task<string> Get(int port,string path,string? secret,CancellationToken ct)
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,$"http://127.0.0.1:{port}/{path}");
        if(!string.IsNullOrWhiteSpace(secret))req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",secret);
        using var resp=await client.SendAsync(req,ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }
    public async Task<Feed> Read(int port,CancellationToken ct)
    {
        if(port<=0)return new([], "未接入 · 仅显示 Windows 能看到的第一站");
        try
        {
            string? secret=demo?null:Environment.GetEnvironmentVariable("NETLENS_SECRET")??Environment.GetEnvironmentVariable("NETLENS_SECRET",EnvironmentVariableTarget.User);
            if(!string.IsNullOrEmpty(secret))
            {
                bool expected=Native.Sockets(false).Any(s=>s.State==2&&s.Port==port&&IPAddress.IsLoopback(s.Local)&&OwnerIsCore(s.Pid));
                if(!expected)return new([],"控制地址与本机代理内核不匹配，未发送认证信息");
            }
            string data=await Get(port,"connections",secret,ct);
            if(knownPort!=port||Environment.TickCount64>=nextTypes)
            {
                types.Clear();knownPort=port;nextTypes=Environment.TickCount64+30000;
                try{
                    using var doc=JsonDocument.Parse(await Get(port,"proxies",secret,ct));
                    types=ReadTypes(doc.RootElement);
                }
                catch(Exception e) when(e is HttpRequestException or JsonException or OperationCanceledException){}
            }
            var rows=Parse(data,types,out var total);
            return new(rows,$"FlClash 已接入 · {rows.Count} 条内核记录",true,Total:total);
        }
        catch(HttpRequestException ex) when(ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        { return new([],"需要认证 · 请在本机设置 NETLENS_SECRET"); }
        catch(Exception ex) when(ex is JsonException or FormatException or InvalidDataException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception)
        { return new([],"暂未接通 · 请核对本机控制端口，不是上网用的代理端口"); }
    }
    static bool OwnerIsCore(int pid)
    {
        try {using var proc=Process.GetProcessById(pid);return Routing.Core(proc.ProcessName);}
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
}

internal static class DnsHints
{
    public static async Task<Dictionary<string,string[]>> LocalCache(CancellationToken ct)
    {
        const string script="[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-DnsClientCache -ErrorAction SilentlyContinue | ForEach-Object { if ($_.Data -and $_.Entry) { [Console]::WriteLine(('{0} {1}' -f $_.Data,$_.Entry)) } }";
        using var process=new Process{StartInfo=new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"))
            {CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8}};
        foreach(var a in new[]{"-NoProfile","-NonInteractive","-Command",script})process.StartInfo.ArgumentList.Add(a);
        process.StartInfo.Environment.Remove("NETLENS_SECRET");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(5500);
        try
        {
            process.Start();
            var output=await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return output.Split('\n',StringSplitOptions.TrimEntries).Select(s=>s.Split(' ',2))
                .Where(s=>s.Length==2&&IPAddress.TryParse(s[0],out _)&&Uri.CheckHostName(s[1])==UriHostNameType.Dns)
                .GroupBy(s=>s[0]).ToDictionary(g=>g.Key,g=>g.Select(x=>x[1]).Distinct().ToArray());
        }
        catch(OperationCanceledException) { if(!process.HasExited)process.Kill(); return new(); }
        catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException){return new();}
    }
}
