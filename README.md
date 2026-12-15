# 爪爪看板 · Windows 原生版

双击 **NetLens.exe**。小窗点“看软件走哪条路”进入原生窗口，点“网站打不开？”进入体检。右下角爪印图标可退出。关闭主窗口会回到小窗。使用本机已有的 .NET 9 Desktop Runtime，无须浏览器、管理员权限或抓包驱动。

## 流量中心

点击顶部或托盘菜单「流量中心」，也可用 NetLens.exe --stats 直达。

- 网速：最近 60 秒实体网卡收发速度，每秒采样，绿色下载、橙色上传，不叠加 TUN。
- 软件排行榜：统计 FlClash 可见的连接，包括其报告的直连；未上报进程名的归「未知软件」。节点按代理出口名称汇总，不含直连和策略组。可查今天、昨天、近 7 天、本月；占比仅指榜内占比，不是全部网卡的占比。每类每天超过 512 个名称后其余合并。短连接可能漏记。
- 预算默认不设。可选代理、Wi-Fi 或全部实体网卡，GB 按 1024 MB；每月 1 日重算。达到 80%、100% 分别提醒，跨两档只提醒最高档。提醒受 Windows 通知设置影响，不限速、不断网。配置保存在本地 NetLens 目录的 budget.json。
- 启动项：勾选「开机启动」会在当前用户的启动目录创建 NetLens-流量看板.lnk，登录后用 --tray 进入托盘。取消勾选即可关闭。移动程序前先取消，到新位置再勾选。支持 --startup-status、--enable-startup 和 --disable-startup。
- 升级沿用原账本，旧记录不回填排行榜。回退前如需保留排行请备份账本，旧版写入时可能丢失新字段。避免同时运行多个版本。

## 每日流量

打开主窗口，点「每日流量」，或在右下角爪印上点右键。每格是当天下载加上传，↓ 下载、↑ 上传，单位按 1024 换算。点历史行看当天的收发明细，「回到今天」重新跟随日期。

- Wi-Fi、有线等其他实体网卡：按 Windows 网卡累计收发字节做差，包含局域网通信。多块 Wi-Fi 网卡合计，不按热点区分。尽量排除回环、TUN 和虚拟网卡。分类依赖驱动类型和名称。
- 走代理、直连：仅统计接入的 FlClash 内核所报告的数据，不等于服务商计费，也不单独识别浏览器 VPN 插件。采样间消失的短连接、缺少节点类型等计入未分清（以内核总计数可用为前提）。无总计数时仅统计可见连接，可能少计。— 表示缺数据，0 B 表示已采样但未观察到增量。
- 例：Wi-Fi 传了 1 GB，其中一部分也经过代理。这两栏不是互斥分类，别相加，也不要用差值当直连。
- 启动后从首次采样开始，不追溯运行前用量。隐藏小窗、暂停画面或查看导入记录时仍采集实时数据，不把导入数据记到账本。退出后停止。网卡重连、控制端断开或计数重置后重建基线，可能少计。短采样跨本地午夜时按时间比例分摊。
- 每 15 秒左右及正常退出时保存到 %LOCALAPPDATA%\NetLens\daily.json，最多保留 90 个记录日。按日期保存汇总字节、软件及节点显示名称，不单独记录地址、网址或逐条访问记录。如需清空，退出程序后移走该文件。异常退出可能损失最后数秒的数据。
- 字段依据：[Mihomo 快照](https://github.com/MetaCubeX/mihomo/blob/Meta/tunnel/statistic/manager.go)、[连接计数](https://github.com/MetaCubeX/mihomo/blob/Meta/tunnel/statistic/tracker.go)。

## 怎么看 Chrome 的每个网站

1. 在 FlClash 中启用外部控制，仅限本机 127.0.0.1。记下**控制端口**，不同于 Windows 代理入口（如 7890）。不要打开局域网访问，也不要分享控制密钥。
2. 打开“网站去向”。如果已看到“FlClash 已接入”，不用再设置。否则点“接入 FlClash”，填控制端口。程序自动识别 FlClash 写到配置中的本机地址，也支持环境变量 NETLENS_CONTROLLER（本机端口或 127.0.0.1:端口）。若需要认证，请只在本机 Windows 用户环境变量中设置 NETLENS_SECRET，重新打开软件。不要把值写在命令、截图或聊天中。
3. 点“仅浏览器”，访问网站，再输入域名筛选。点“看路径”，可看到软件、接入方式、分流选择和判断依据。单个页面可能请求多个域名；域名不是浏览器标签名，也不是带路径的网址。若内核没有进程名且没有匹配的 Windows 连接，可取消“仅浏览器”按域名查找。
4. 不启用接口时可点“导入记录”，导入连接快照 JSON 或粘贴包含 [TCP]/[UDP]、--> 和 using 的连接日志。离线记录与实时数据分开。导入缺少节点类型的自定义名称时显示名称，结果保留“未确认”。

## 入口与结果是两回事

- **TUN 接管**：内核报告该条连接通过虚拟接口进入。开启 TUN 后，并非所有软件或地址都会经过它。只有网卡名称时只提示隧道或虚拟网卡。
- **代理入口**：例如 Chrome 先连到 127.0.0.1:7890。FlClash 接手后仍可选 DIRECT 或某个节点。多个相同入口会合并显示，源端口在详情中展开。
- **Wi-Fi / 网卡**：套接字的源地址属于该网卡。它可能是代理软件自己联系上游，单看网卡不能判断最终走向。
- **直连**：当前分流内核选择 DIRECT 或 Direct 类型，没有使用它的代理节点。电脑上另一个 VPN 仍可能接管后续流量。
- **走代理**：当前分流记录选用了已知代理类型的节点。节点名字不是地理定位。
- **未确认**：没有该条记录、未识别节点类型或只有 Windows 的数据。DNS 缓存只显示候选，不把共享 IP 当成确切域名。
- **仅本机 / 已拦截**：本机程序之间的通信，或记录明确显示拒绝。分流选择本身不保证请求成功。

## 体检和隐私

体检由看板自己发起，只检查 HTTP/HTTPS 默认端口的首页，去掉路径、参数和账号，不跟随跳转。可选不指定手动代理、使用手动代理或两种都试。即使不指定手动代理，也可能由 TUN 接管。浏览器自带代理、独立 DNS、PAC、例外规则和登录状态可能使结果不同。

网卡每秒采样，已接入的内核在后台约每两秒采样，完整窗口每两秒刷新，Windows 只提供 TCP 快照；若接入内核，可补充其报告的 UDP。短连接、加密解析、复用、内核未上报的连接可能缺失。不会尝试用代理进程的另一条外连猜测网页。仅展示连接元数据，不读取网页正文、浏览器历史或 Cookie，不在磁盘保存访问记录。DNS 缓存按分钟从 Windows 读取。本机控制器只读 GET /connections 和 GET /proxies；不更改路由、代理或 VPN 配置。

[内核连接字段](https://wiki.metacubex.one/api/#connections) · [TUN 配置](https://wiki.metacubex.one/config/inbound/tun/) · [链路顺序](https://github.com/MetaCubeX/mihomo/blob/Meta/constant/adapters.go)

## 从源码构建（Windows x64，需要 .NET 9 SDK）

源码：Program.cs、Dashboard.xaml、Dashboard.xaml.cs、Routing.cs、Network.cs、DailyPage.cs、Usage.cs、UsageTests.cs、StatsPage.cs、Startup.cs、TrafficStats.cs、PlusTests.cs、Native.cs、Diagnostics.cs、Widget.cs、Tests.cs、NetLens.csproj；图标 NetLens.ico、插画 Mascots.png。在仓库根目录打开 PowerShell，执行下面的命令。

```powershell
dotnet publish .\src\NetLens.csproj -c Release -o .\build
.\build\NetLens.exe --self-test
.\build\NetLens.exe --meter-test
.\build\NetLens.exe --startup-test
.\build\NetLens.exe --desktop-test
.\build\NetLens.exe --widget-test
```

构建后双击 build\NetLens.exe。--desktop-test 会在 artifacts 下生成界面截图，网卡页含本机配置，请勿公开。--meter-test 使用临时账本和本机网卡，不连接代理。--startup-test 只测试临时快捷方式，不改系统启动项。
