using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace NetLens;

internal record ProbeRequest(string? Url, string? Mode);
internal record Stage(string Name, string Status, long Ms, string Detail, string Advice);
internal record Report(string Mode, bool Reached, int? Status, List<Stage> Steps);
internal record Diagnosis(string Site, List<Report> Reports, string Summary);

internal static class Diagnostics
{
    public static Uri Normalize(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2048 || text.Contains('\\') ||
            !Uri.TryCreate(text.Contains("://") ? text : "https://" + text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo != "" ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            uri.IdnHost.Contains('%') || uri.IdnHost.Contains('@'))
            throw new ArgumentException("请输入单个 HTTP 或 HTTPS 网站，使用默认端口，不含用户信息。");
        return new UriBuilder(uri.Scheme, uri.IdnHost).Uri;
    }

    public static async Task<Diagnosis> Run(ProbeRequest input, CancellationToken token)
    {
        Uri site = Normalize(input.Url);
        var prefs = ProxySettings.Read();
        var proxy = site.Scheme == "https" ? prefs.Https : prefs.Http;
        if (input.Mode is not ("direct" or "proxy" or "compare")) throw new ArgumentException("请选择诊断路径。");
        if (input.Mode == "proxy" && proxy == null) throw new ArgumentException("Windows 未设置适用于该网站的手动 HTTP 代理。");
        List<Task<Report>> tests = new();
        if (input.Mode != "proxy") tests.Add(Check(site, null, token));
        if (input.Mode != "direct" && proxy != null) tests.Add(Check(site, proxy, token));
        var rows = (await Task.WhenAll(tests)).ToList();
        var summary = rows.Count == 2 ? (rows[0].Reached, rows[1].Reached) switch
        {
            (true,true) => "两条路径均收到网站响应，对比下方 HTTP 状态和耗时。若只有某个软件失败，请核对它自己的代理与 DNS 设置。",
            (false,true) => "只有手动代理路径收到响应。请检查出问题的软件是否使用该代理，以及系统的 DNS 和 VPN 分流规则。",
            (true,false) => "只有不使用手动代理的测试收到响应。检查代理客户端的监听端口、上游节点和网站分流规则。",
            _ => "两条路径都未收到网站响应。先查看各路径第一个失败步骤，确认是本机出口还是代理入口出错。"
        } : rows[0].Reached ? "网络链路已收到 HTTP 响应。网站是否允许访问，请看最后一步。" : "未收到网站响应。下方标出了停止的位置与排查建议。";
        if (input.Mode == "compare" && proxy == null) summary += " 未发现可用的 Windows 手动 HTTP 代理，仅测试未指定手动代理的路径。";
        return new(site.GetLeftPart(UriPartial.Authority),rows,summary);
    }

    static async Task Write(Stream stream, string lines, CancellationToken ct) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes(lines), ct);

    // Read just the headers, keeping any TLS bytes after a CONNECT response untouched.
    static async Task<int> Status(Stream stream, CancellationToken ct)
    {
        byte[] one = new byte[1];
        var head = new StringBuilder();
        for (int n = 0; n < 32768; n++)
        {
            if (await stream.ReadAsync(one,ct) == 0) break;
            head.Append((char)one[0]);
            if (head.Length >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n')
            {
                var line = head.ToString().Split('\n',2)[0].Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if (line.Length >= 2 && line[0].StartsWith("HTTP/") && int.TryParse(line[1],out int code) && code is >= 100 and <= 599) return code;
                break;
            }
        }
        throw new IOException("未收到有效响应头");
    }

    static string Tip(int code) => code switch
    {
        401 or 403 => "网站要求认证或拒绝访问。检查登录状态、访问权限和出口地区。",
        404 => "网站首页不存在；用浏览器确认实际页面路径。",
        405 or 501 => "网站可能不支持 HEAD 方法；用浏览器确认页面，不代表网络中断。",
        407 => "代理要求身份验证，请检查代理客户端。",
        429 => "请求频率受限，请稍后再试。",
        >= 500 => "服务端或上游网关异常。对比另一条路径，若一致请稍后再试。",
        >= 400 => "已收到 HTTP 错误响应，请核对网站要求和浏览器返回内容。",
        >= 300 => "收到重定向或缓存响应，未跟随跳转。可单独诊断跳转后的域名。",
        _ => ""
    };

    internal static async Task<Report> Check(Uri site, ProxyEndpoint? proxy, CancellationToken cancellation)
    {
        var steps = new List<Stage>();
        string mode = proxy == null ? "不指定手动代理" : "使用手动代理";
        string host = proxy?.Host ?? site.IdnHost;
        int port = proxy?.Port ?? site.Port;
        bool secure = site.Scheme == "https";
        string phase = proxy != null ? "代理地址" : "DNS 解析";
        string advice = proxy != null ? "检查 Windows 代理服务器的地址是否正确。" : "确认域名拼写。检查当前网卡的 DNS 和 VPN 的分流 DNS，比较代理路径。";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var ct = timeout.Token;
        var clock = Stopwatch.StartNew();
        void Begin(string name,string tip,int ms = 5500)
        {
            phase = name; advice = tip;
            clock.Restart();
            timeout.CancelAfter(ms);
        }
        void Add(string detail,string status = "ok",string hint = "") =>
            steps.Add(new(phase,status,clock.ElapsedMilliseconds,detail,hint));
        string target = "";
        TcpClient? tcp = null;
        SslStream? tls = null;
        try
        {
            Begin(phase,advice);
            bool literal = IPAddress.TryParse(host,out var literalIp);
            IPAddress[] ips = literal ? [literalIp!] : await Dns.GetHostAddressesAsync(host,ct);
            if (ips.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            string detail = literal ? $"{host}（IP，无需解析）" : $"{host} → {string.Join("、",ips.Take(3))}";
            Add(proxy == null ? detail : $"{proxy.Display} · {detail}；网站域名交给代理解析");
            Begin("路由选择","没有找到到达下一站的路由。检查网卡状态和 VPN 默认路由。");
            var options = ips.Select(ip => (ip, best:Native.Best(ip))).Where(t => t.best != null).ToList();
            if (options.Count == 0) throw new SocketException((int)SocketError.NetworkUnreachable);
            var adapters = Sampler.Adapters();
            string Describe(Decision best)
            {
                var name = adapters.Find(n => n.Index == best.Route.Index)?.Name ?? $"接口 {best.Route.Index}";
                return $"{best.Source} → {name} · {best.Route.Prefix} → {best.Route.Gateway}";
            }
            Add(!IPAddress.IsLoopback(options[0].ip) ? Describe(options[0].best!) :
                proxy == null ? "目标在这台电脑上，不经过外部网络。" :
                $"先交给这台电脑上的代理 {proxy.Display}，代理之后的路线由它决定。");
            Begin(proxy == null ? "TCP 连接" : "连接代理",proxy == null ?
                "检查目标端口是否可用、当前出口和 VPN 分流。若代理成功，核对软件代理设置。" :
                "检查代理客户端是否运行，Windows 手动代理端口是否与客户端监听端口一致。", 10000);
            var errors = new List<string>();
            foreach (var (ip,best) in options.Take(3))
            {
                target = new IPEndPoint(ip,port).ToString();
                tcp = new TcpClient(ip.AddressFamily);
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(3100);
                try
                {
                    await tcp.ConnectAsync(ip,port,attempt.Token);
                    if (ip != options[0].ip) steps[^1] = steps[^1] with { Detail = "切换到可连接地址：" + Describe(best!) };
                    break;
                }
                catch (Exception e) when (e is SocketException or OperationCanceledException)
                {
                    tcp.Dispose(); tcp = null;
                    errors.Add(target + " " + Error(e));
                }
            }
            if (tcp == null)
            {
                Add(string.Join("；",errors),"fail",advice);
                return new(mode,false,null,steps);
            }
            Add($"{tcp.Client.LocalEndPoint} → {target}" + (errors.Count == 0 ? "" : "；此前尝试：" + string.Join("；",errors)));
            Stream stream = tcp.GetStream();
            string authority = site.HostNameType == UriHostNameType.IPv6 ? $"[{site.IdnHost}]" : site.IdnHost;
            if (proxy != null && secure)
            {
                Begin("代理隧道","代理已接收连接，但没有建立到网站的隧道。检查代理节点、上游 DNS、分流与认证。",8000);
                await Write(stream,$"CONNECT {authority}:443 HTTP/1.1\r\nHost: {authority}:443\r\n\r\n",ct);
                int rc = await Status(stream,ct);
                if (rc / 100 != 2)
                {
                    Add($"CONNECT · HTTP {rc}","fail",rc == 407 ? Tip(rc) : advice);
                    return new(mode,false,rc,steps);
                }
                Add($"CONNECT {authority}:443 · HTTP {rc}");
            }
            if (secure)
            {
                Begin("TLS 握手","检查系统日期、证书信任链和代理的 HTTPS 检查设置。请保留证书验证。",8000);
                tls = new SslStream(stream,false);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                    TargetHost = site.IdnHost, ApplicationProtocols = [SslApplicationProtocol.Http11]
                },ct);
                stream = tls;
                Add($"{tls.SslProtocol} · 证书校验通过");
            }
            Begin("HTTP 响应","连接已建立，但没有收到有效的 HTTP 响应。用浏览器检查首页，确认服务可用且支持 HEAD。",8000);
            string path = proxy != null && !secure ? $"http://{authority}/" : "/";
            await Write(stream,$"HEAD {path} HTTP/1.1\r\nHost: {authority}\r\nConnection: close\r\nUser-Agent: NetLens/1.0\r\n\r\n",ct);
            int http = await Status(stream,ct);
            var proxyFailure = !secure && proxy != null && http is 407 or 502 or 503 or 504;
            Add($"HEAD / · HTTP {http}" + (proxy != null && !secure ? "（可能来自代理）" : ""),
                proxyFailure ? "fail" : http >= 300 ? "warn" : "ok",Tip(http));
            return new(mode,!proxyFailure,http,steps);
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or IOException or AuthenticationException or NetworkInformationException)
        {
            cancellation.ThrowIfCancellationRequested();
            Add(Error(e),"fail",advice);
            return new(mode,false,null,steps);
        }
        finally { tls?.Dispose(); tcp?.Dispose(); }
    }

    static string Error(Exception e) => e switch
    {
        OperationCanceledException => "等待超时",
        SocketException {SocketErrorCode: SocketError.ConnectionRefused} => "连接被拒绝",
        SocketException {SocketErrorCode: SocketError.HostNotFound} => "未找到域名",
        SocketException s => $"{s.SocketErrorCode} ({s.ErrorCode})",
        AuthenticationException => "证书验证或安全协商失败",
        _ => "连接中断或响应格式异常"
    };
}
