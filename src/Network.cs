using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NetLens;

internal record Adapter(int Index, string Name, string Kind, string Type, string[] Ips, string[] Dns, string Description);
internal record ProxyEndpoint(string Host, int Port)
{
    public string Display => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";
    public bool Local => Host == "localhost" || (IPAddress.TryParse(Host, out var addr) && IPAddress.IsLoopback(addr));
    public bool Matches(IPAddress address, int port) => port == Port &&
        ((IPAddress.IsLoopback(address) && Local) || Host == address.ToString());
}
internal record ProxySettings(bool Enabled, bool Pac, ProxyEndpoint? Http, ProxyEndpoint? Https)
{
    public static ProxySettings Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        bool on = key?.GetValue("ProxyEnable") is 1;
        string value = on ? key?.GetValue("ProxyServer") as string ?? "" : "";
        return new(on, !string.IsNullOrWhiteSpace(key?.GetValue("AutoConfigURL") as string), Parse(value,"http"), Parse(value,"https"));
    }
    public static ProxyEndpoint? Parse(string value, string scheme)
    {
        string? selected = value;
        if (value.Contains('='))
            selected = value.Split(';',StringSplitOptions.TrimEntries).FirstOrDefault(s => s.StartsWith(scheme + "=",StringComparison.OrdinalIgnoreCase))?.Split('=',2)[1];
        if (string.IsNullOrWhiteSpace(selected)) return null;
        if (!selected.Contains("://")) selected = "http://" + selected;
        if (!Uri.TryCreate(selected, UriKind.Absolute, out var u) || u.Scheme != "http" || u.UserInfo != "" ||
            u.Port < 1 || u.PathAndQuery != "/" || u.Fragment.Length > 0) return null;
        return new(u.IdnHost, u.Port);
    }
}

internal record Proc(string Name, string? Icon);
internal record Link(int Pid, string Local, int Port, string Remote, int Target, int State,
    int? Peer, int? Nic, string Kind, string Channel, string Basis, Decision? Best);
internal record Speed(long Time, double Down, double Up);
internal record Glance(string Network, bool Proxy, int Vpns, Speed? Speed);
internal record Snapshot(DateTimeOffset At, List<Adapter> Adapters, List<Route> Routes,
    ProxySettings Proxy, string[] Owners, Dictionary<int,Proc> Apps, List<Link> Links,
    Speed[] Rates, string RateSource, List<string> Notes);

internal sealed class Sampler : IDisposable
{
    readonly object gate = new();
    readonly Queue<Speed> rates = new();
    readonly System.Threading.Timer timer;
    readonly Dictionary<(int, string), string?> icons = new();
    Dictionary<string, (long rx,long tx)> last = new();
    long lastTime;
    string rateSource = "";
    public volatile bool WidgetVisible;
    public volatile Glance Mini = new("正在读取…", false, 0, null);
    long activeUntil;
    Snapshot? previous;
    long stamp;

    internal readonly TrafficMonitor? Traffic;
    public Sampler(bool record=false,TrafficMonitor? monitor=null)
    {
        Traffic=monitor??(record?new TrafficMonitor():null);
        timer = new(_ => Measure(), null, 0, 1000);
    }
    public void Dispose()
    {
        using var finished=new ManualResetEvent(false);
        if(timer.Dispose(finished))finished.WaitOne();
        Traffic?.Dispose();
    }

    static string Kind(NetworkInterface nic)
    {
        string id = nic.Name + " " + nic.Description;
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel ||
            Regex.IsMatch(id,@"wireguard|openvpn|tailscale|zerotier|nordlynx|wintun|anyconnect|vpn|clash|mihomo|sing-box|fortinet|globalprotect|tap-windows|\btun\d*\b|隧道",RegexOptions.IgnoreCase)) return "vpn";
        if (Regex.IsMatch(id,@"virtual|vmware|vethernet|hyper-v|wsl|docker|虚拟|loopback|wi-fi direct",RegexOptions.IgnoreCase)) return "virtual";
        return "physical";
    }

    static NetworkInterface[] Active() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToArray();

    void Measure()
    {
        lock (gate)
        {
            if (Traffic==null && !WidgetVisible && Environment.TickCount64 > activeUntil)
            {
                lastTime = 0;
                last.Clear();
                rates.Clear();
                return;
            }
            try
            {
                var active = Active();
                var nics = active.Where(n => Kind(n) == "physical" &&
                    !n.Description.Contains("WAN Miniport",StringComparison.OrdinalIgnoreCase) &&
                    n.GetIPProperties().UnicastAddresses.Count > 0).ToArray();
                rateSource = string.Join("、",nics.Select(n => n.Name));
                var now = Environment.TickCount64;
                var current = new Dictionary<string,(long,long)>();
                var samples = new List<NicSample>();
                double rx = 0, tx = 0;
                foreach (var nic in nics)
                {
                    var s = nic.GetIPStatistics();
                    current[nic.Id] = (s.BytesReceived,s.BytesSent);
                    samples.Add(new(nic.Id,nic.NetworkInterfaceType==NetworkInterfaceType.Wireless80211,
                        new(s.BytesReceived,s.BytesSent)));
                    if (!last.TryGetValue(nic.Id, out var old)) continue;
                    rx += Math.Max(0, s.BytesReceived - old.rx);
                    tx += Math.Max(0, s.BytesSent - old.tx);
                }
                Traffic?.Book.Network(DateTime.Now,samples);
                if(now-lastTime>5000 || nics.Length==0)rates.Clear();
                if (lastTime > 0 && now > lastTime && now-lastTime<=5000 && nics.Length>0)
                {
                    double seconds = (now - lastTime) / 1000d;
                    rates.Enqueue(new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), rx / seconds, tx / seconds));
                    while (rates.Count > 60) rates.Dequeue();
                }
                last = current;
                lastTime = now;
                var settings = ProxySettings.Read();
                bool wifi = nics.Any(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211);
                string network = nics.Length == 0 ? "没发现普通网卡" :
                    wifi ? "Wi-Fi 已连接" : nics[0].Name + " 已连接";
                Mini = new(network, settings.Enabled || settings.Pac, active.Count(n => Kind(n) == "vpn"),
                    nics.Length == 0 ? null : rates.LastOrDefault());
            }
            catch (Exception e) when (e is NetworkInformationException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                rateSource = ""; last.Clear(); rates.Clear();lastTime=0; Mini = new("暂时读不到网卡",false,0,null);
            }
        }
    }

    internal Speed[] RecentSpeeds()
    {
        lock(gate)return rates.ToArray();
    }

    public static List<Adapter> Adapters()
    {
        List<Adapter> result = new();
        foreach (var n in Active())
        {
            try
            {
                var p = n.GetIPProperties();
                int index = n.Supports(NetworkInterfaceComponent.IPv4) ? p.GetIPv4Properties().Index : p.GetIPv6Properties().Index;
                var addresses = p.UnicastAddresses.Select(a => a.Address).OrderBy(ip => ip.AddressFamily)
                    .Select(ip => ip.ToString()).ToArray();
                if (addresses.Length == 0) continue;
                result.Add(new(index,n.Name,Kind(n),n.NetworkInterfaceType.ToString(),addresses,
                    p.DnsAddresses.Select(ip => ip.ToString()).ToArray(), n.Description));
            }
            catch (NetworkInformationException) { }
        }
        return result;
    }

    Proc ReadProcess(int pid)
    {
        string name = $"PID {pid}";
        try
        {
            using var process = Process.GetProcessById(pid);
            name = process.ProcessName;
            if (icons.TryGetValue((pid,name),out var cached)) return new(name,cached);
            icons[(pid,name)] = null;
            string? path = process.MainModule?.FileName;
            if (path != null && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") &&
                new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed)
            {
                using var icon = Icon.ExtractAssociatedIcon(path);
                if (icon != null)
                {
                    using var bmp = icon.ToBitmap();
                    using var stream = new MemoryStream();
                    bmp.Save(stream,ImageFormat.Png);
                    icons[(pid,name)] = Convert.ToBase64String(stream.ToArray());
                }
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or NotSupportedException) { }
        return new(name, icons.GetValueOrDefault((pid,name)));
    }

    public Snapshot Capture()
    {
        lock (gate)
        {
            activeUntil = Environment.TickCount64 + 12000;
            if (previous != null && Environment.TickCount64 - stamp < 700) return previous;
            var notes = new List<string>();
            List<SocketRow> all = new();
            foreach (bool v6 in new[] { false, true })
            {
                try { all.AddRange(Native.Sockets(v6)); }
                catch (System.ComponentModel.Win32Exception) { notes.Add(v6 ? "IPv6 连接表读取失败" : "IPv4 连接表读取失败"); }
            }
            var adapters = Adapters();
            var settings = ProxySettings.Read();
            var endpoints = new[] {settings.Http,settings.Https}.OfType<ProxyEndpoint>().Distinct().ToArray();
            List<Route> routes = new();
            try { routes = Native.Routes(); }
            catch (System.ComponentModel.Win32Exception) { notes.Add("路由表读取失败"); }
            var listeners = all.Where(c => c.State == 2).ToLookup(c => c.Port);
            var pairs = all.Where(c => c.State == 5).ToLookup(c => (c.Local,c.Port,c.Remote,c.Target));
            var localIPs = adapters.SelectMany(a => a.Ips).ToHashSet();
            bool Local(IPAddress addr) => IPAddress.IsLoopback(addr) || localIPs.Contains(addr.ToString());
            bool Listening(SocketRow c) => listeners[c.Port].Any(l => l.Pid == c.Pid &&
                (l.Local.Equals(c.Local) || l.Local.Equals(IPAddress.Any) || l.Local.Equals(IPAddress.IPv6Any)));
            var apps = new Dictionary<int,Proc>();
            Proc App(int pid) => apps.TryGetValue(pid,out var p) ? p : apps[pid] = ReadProcess(pid);
            var decisions = new Dictionary<IPAddress,Decision?>();
            var links = new List<Link>();
            foreach (var c in all)
            {
                if (c.State == 2 || c.Pid <= 0 || c.Pid==Environment.ProcessId || Listening(c)) continue;
                var mine = c.Local.ToString();
                var other = c.Remote.ToString();
                var adapter = adapters.Find(a => a.Ips.Contains(mine));
                bool local = Local(c.Remote);
                var peer = local ? pairs[(c.Remote,c.Target,c.Local,c.Port)].FirstOrDefault() : null;
                if (peer != null && !Listening(peer) && c.Port < c.Target) continue;
                int? pid = peer?.Pid;
                if (local && pid == null)
                    pid = listeners[c.Target].FirstOrDefault(l => l.Local.Equals(c.Remote) || l.Local.Equals(IPAddress.Any) || l.Local.Equals(IPAddress.IPv6Any))?.Pid;
                string? service = pid is int id ? App(id).Name : null;
                bool fixedProxy = endpoints.Any(e => e.Matches(c.Remote,c.Target));
                bool guess = local && service != null && Regex.IsMatch(service,@"clash|mihomo|sing-box|v2ray|xray|shadowsocks|privoxy|hiddify",RegexOptions.IgnoreCase);
                string kind = fixedProxy || guess ? "proxy" : local ? "local" : adapter?.Kind ?? "unknown";
                string label = kind switch {
                    "proxy" => service ?? (local ? "本地代理" : "系统代理"),
                    "local" => service ?? "本机回环",
                    _ => adapter?.Name ?? "未匹配网卡"
                };
                var evidence = fixedProxy ? "目标匹配 Windows 手动代理地址" : guess ? "根据本机对端进程名推测为代理" :
                    local ? "目标是本机地址" : adapter == null ? "源地址没有匹配到活动网卡" : "套接字源地址匹配网卡，网卡类型由名称和描述推断";
                if (!local && !decisions.ContainsKey(c.Remote)) decisions[c.Remote] = Native.Best(c.Remote);
                App(c.Pid);
                links.Add(new(c.Pid,mine,c.Port,other,c.Target,c.State,pid,local ? null : adapter?.Index,
                    kind,label,evidence,decisions.GetValueOrDefault(c.Remote)));
            }
            foreach (var key in icons.Keys.Where(k => !apps.ContainsKey(k.Item1)).ToArray()) icons.Remove(key);
            var ports = endpoints.Where(p => p.Local).Select(p => p.Port).ToArray();
            var owners = ports.SelectMany(port => listeners[port]).Where(l => IPAddress.IsLoopback(l.Local) || l.Local.Equals(IPAddress.Any) || l.Local.Equals(IPAddress.IPv6Any))
                .Select(l => App(l.Pid).Name).Distinct().ToArray();
            if (ports.Length != 0 && owners.Length == 0)
                notes.Add("系统让软件去找本机代理，但没有发现接收连接的程序。请先打开代理软件，核对它的端口和 Windows 代理设置是否一致。");
            stamp = Environment.TickCount64;
            return previous = new(DateTimeOffset.Now, adapters, routes, settings, owners,
                apps, links, rates.ToArray(), rateSource, notes);
        }
    }
}
