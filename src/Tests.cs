using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetLens;

internal static class Tests
{
    public const string Fixture="""
    {"connections":[
      {"metadata":{"type":"Tun","network":"tcp","process":"chrome.exe","sourceIP":"198.18.0.1","sourcePort":"60321","host":"news.example","destinationPort":"443"},"chains":["DIRECT","国内网站"],"rule":"DomainSuffix"},
      {"metadata":{"type":"Tun","network":"udp","process":"chrome.exe","host":"relay.example","destinationPort":443},"chains":["测试节点 A","网页分组"],"rule":"Match"},
      {"metadata":{"type":"HTTPS","network":"tcp","process":"msedge.exe","host":"shop.example","destinationPort":443},"chains":["DIRECT","规则组"]},
      {"metadata":{"type":"Mixed","network":"tcp","process":"firefox.exe","host":"video.example","destinationPort":443},"chains":["测试节点 B","分流组"]},
      {"metadata":{"type":"HTTPS","network":"tcp","process":"chat.exe","host":"media.example","destinationPort":443},"chains":["自定义名称"]},
      {"metadata":{"type":"Tun","network":"tcp","process":"reader.exe","sniffHost":"books.example","destinationPort":443},"chains":["REJECT"]}
    ]}
    """;
    public static Dictionary<string,string> Types=>new(){{"测试节点 A","Vmess"},{"测试节点 B","Shadowsocks"}};

    static void RoutingTests()
    {
        var raw=CoreFeed.Parse(Fixture,Types);
        var s=new Snapshot(DateTimeOffset.Now,[],[],new(false,false,null,null),[],new(){{1,new("chrome",null)},{2,new("FlClashCore",null)}},[],[],"",[]);
        var test=Routing.Collect(s,new(raw,"",false,true),new Dictionary<string,string[]>());
        Assert(test[0].Attaches=="TUN 接管"&&test[0].Result==Verdict.Direct,"tun-direct");
        Assert(test[1].Result==Verdict.Relay&&test[1].Protocol=="UDP","tun-relay");
        Assert(test[2].Result==Verdict.Direct&&test[3].Result==Verdict.Relay,"mixed entry");
        Assert(test[4].Result==Verdict.Unknown&&test[5].Result==Verdict.Blocked&&test[5].Site=="books.example","evidence");
        Assert(CoreFeed.PortOf("http://127.0.0.1:9090")==9090&&CoreFeed.PortOf("192.168.1.1:9090")==0,"local only");
        var logs=CoreFeed.Import("[TCP] 127.0.0.1:51600(chrome.exe) --> demo.example:443 match DomainSuffix(demo.example) using Work[DIRECT]");
        Assert(logs[0].Host=="demo.example"&&logs[0].Chain[0]=="DIRECT","log");
        for(int i=0;i<14;i++)s.Links.Add(new(1,"127.0.0.1",51600+i,"127.0.0.1",7890,5,2,null,"proxy","FlClashCore","",null));
        var groups=Routing.Group(Routing.Collect(s,new([],""),new Dictionary<string,string[]>()),s);
        Assert(groups.Count==1&&groups[0].Count==14&&groups[0].First.Result==Verdict.Unknown,"14 sockets collapsed");
        var meta=raw[2] with {Process="",Src="127.0.0.1",Port=51600,InPort=7890};
        var joined=Routing.Collect(s,new([meta],"",true),new Dictionary<string,string[]>());
        Assert(joined.Count==14&&joined[0].App=="Google Chrome"&&joined[0].Site=="shop.example","join");
        Assert(Routing.Collect(s,new([meta with{Protocol="UDP"}],""),new Dictionary<string,string[]>()).Count==15,"no false UDP joins");
        var wifi=s.Links[0] with {Kind="physical",Channel="WLAN",Remote="192.0.2.5",Target=443,Peer=null};
        var hints=new Dictionary<string,string[]>{{"192.0.2.5",["one.example","two.example"]}};
        var item=Routing.Collect(s with {Links=[wifi]},new([],""),hints).Single();
        Assert(item.Result==Verdict.Unknown&&item.Site.StartsWith("可能是"),"wifi unknown");
        Console.WriteLine("PASS tun-direct tun-proxy mixed-entry grouping domain-join dns-uncertainty");
    }
    static void Assert(bool ok, string label)
    {
        if(!ok) throw new InvalidOperationException(label);
    }

    static async Task LocalFeed()
    {
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        using var read=new CoreFeed(demo:true);
        using var timeout=new CancellationTokenSource(7000);
        var result=read.Read(((IPEndPoint)server.LocalEndpoint).Port,timeout.Token);
        foreach(string path in new[]{"connections","proxies"})
        {
            using var peer=await server.AcceptTcpClientAsync(timeout.Token);
            var stream=peer.GetStream();
            using var input=new StreamReader(stream);
            Assert((await input.ReadLineAsync(timeout.Token))=="GET /"+path+" HTTP/1.1","read-only feed");
            while(await input.ReadLineAsync(timeout.Token) is {Length:>0} header)
                Assert(!header.StartsWith("Authorization:",StringComparison.OrdinalIgnoreCase),"isolated fixture");
            var data=Encoding.UTF8.GetBytes(path=="connections"?Fixture:"""{"proxies":{"测试节点 A":{"type":"Vmess"},"测试节点 B":{"type":"Shadowsocks"}}}""");
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: {data.Length}\r\n\r\n"));
            await stream.WriteAsync(data);
        }
        var feed=await result;
        Assert(feed.Online&&feed.Sessions.Count==6&&feed.Sessions[1].NodeType=="Vmess","mock controller");
        Console.WriteLine("PASS local GET /connections /proxies");
    }

    public static async Task<int> Run()
    {
        RoutingTests();
        UsageTests.Run();
        PlusTests.Run();
        await LocalFeed();
        Assert(Diagnostics.Normalize("example.com/a?x=1#s").AbsoluteUri == "https://example.com/", "origin only");
        foreach(string s in new[] {"", "ftp://example.org", "https://u@example.com", "http://example.com:8020/"})
        {
            try { Diagnostics.Normalize(s); throw new Exception("invalid site accepted"); }
            catch (ArgumentException) { }
        }
        Assert(ProxySettings.Parse("http=127.0.0.1:8888;https=localhost:9999","https")?.Port == 9999,"proxy");
        Assert(ProxySettings.Parse("http://u@localhost:1234","http") == null,"userinfo");
        Assert(Native.Routes().Count > 0 && Native.Best(IPAddress.Loopback)?.Route.Index > 0, "routing");
        foreach (int status in new[]{ 200,403,407 })
        {
            using var listener = new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert(Native.Sockets(false).Any(x => x.Pid==Environment.ProcessId && x.Port==port && x.State==2), "tcp table");
            bool via = status == 407;
            var req = Diagnostics.Check(via ? new Uri("https://example.com") : new Uri($"http://127.0.0.1:{port}"),
                via ? new ProxyEndpoint("127.0.0.1",port) : null, default);
            using var peer = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(6));
            var stream = peer.GetStream();
            using var input = new StreamReader(stream);
            Assert((await input.ReadLineAsync()) == (via ? "CONNECT example.com:443 HTTP/1.1" : "HEAD / HTTP/1.1"),"request");
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Test\r\nContent-Length: 0\r\n\r\n"));
            var result = await req;
            Assert(result.Status == status && result.Reached == !via && result.Steps.Last().Status == (via ? "fail" : status==403?"warn":"ok"),"HTTP classification");
        }
        // A plain HTTP response must never count as a successful HTTPS connection.
        using (var listener = new TcpListener(IPAddress.Loopback,0))
        {
            listener.Start();
            var secure = Diagnostics.Check(new Uri($"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}"),null,default);
            using var peer = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(6));
            await peer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray());
            peer.Close();
            var report = await secure;
            Assert(!report.Reached && report.Steps.Last().Name=="TLS 握手","TLS failure attribution");
        }
        Console.WriteLine("PASS input proxy route tcp http200 http403 proxy407 tls-failure");
        return 0;
    }
}
