using System.Windows.Forms.Integration;

namespace NetLens;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.FirstOrDefault() is "--enable-startup" or "--disable-startup" or "--startup-status")
                return Startup.Command(args[0]);
            if (args.FirstOrDefault()=="--startup-test")return PlusTests.Shortcut();
            if (args.FirstOrDefault()=="--self-test") return Tests.Run().GetAwaiter().GetResult();
            if (args.FirstOrDefault()=="--meter-test") return UsageTests.Background();
            ApplicationConfiguration.Initialize();
            if (args.FirstOrDefault()=="--widget-test") return Widget.SmokeTest();
            if (args.FirstOrDefault()=="--desktop-test") return Dashboard.SmokeTest();

            using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\NetLens.Show.3", out bool first);
            if (!first) { activate.Set(); return 0; }
            using var sampler = new Sampler(record:true);
            using var widget = new Widget(sampler);
            Dashboard? window = null;
            void Open(string tab)
            {
                if (window == null)
                {
                    window = new Dashboard(sampler,widget);
                    ElementHost.EnableModelessKeyboardInterop(window);
                    window.Closed += (_,_)=>{ window=null; if(!Application.MessageLoop)return; widget.DockCorner(); };
                }
                window.Switch(tab);
                if (window.WindowState==System.Windows.WindowState.Minimized)
                    window.WindowState=System.Windows.WindowState.Normal;
                window.Show();
                window.Activate();
                widget.Hide();
            }
            widget.OpenPage += Open;
            using var menu = new ContextMenuStrip();
            menu.Items.Add("显示 / 收起悬浮窗", null, (_, _) => widget.Toggle());
            menu.Items.Add("查看网站去向", null, (_, _) => Open("home"));
            menu.Items.Add("流量中心 · 排行与预算", null, (_, _) => Open("stats"));
            menu.Items.Add("每日流量", null, (_, _) => Open("daily"));
            menu.Items.Add("网站打不开？", null, (_, _) => Open("probe"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出爪爪看板", null, (_, _) => Application.Exit());
            using var tray = new NotifyIcon
            {
                Text = "爪爪看板 · 双击显示小窗，右键查看更多",
                Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                ContextMenuStrip = menu, Visible = true
            };
            tray.DoubleClick += (_, _) => widget.DockCorner();
            widget.ContextMenuStrip = menu;
            using var notices=new System.Windows.Forms.Timer{Interval=15000};
            notices.Tick+=(_,_)=>{
                var meter=sampler.Traffic!;
                if(meter.Plan.Limit==0)return;
                var today=DateOnly.FromDateTime(DateTime.Today);
                var used=meter.Plan.Used(meter.Book.History(),today);
                var next=meter.Plan.Check(today,used);
                if(next!=meter.Plan && meter.ChangePlan(next))
                    tray.ShowBalloonTip(8000,"爪爪看板 · 本月"+next.Label+"用量",
                        $"已达预算的 {next.Notified}%  ·  已记录 {Volume.Human(used!.Value)}，预算 {Volume.Human(next.Limit)}。",ToolTipIcon.Warning);
            };
            notices.Start();
            if(!args.Contains("--tray"))widget.DockCorner();
            else _=widget.Handle;
            var wait = ThreadPool.RegisterWaitForSingleObject(activate, (_,_) =>
            {
                if (!widget.IsDisposed && widget.IsHandleCreated)
                    widget.BeginInvoke(new Action(widget.DockCorner));
            },null,Timeout.Infinite,false);
            if (args.Contains("--stats")) Open("stats");
            else if (args.Contains("--daily")) Open("daily");
            else if (args.Contains("--dashboard")) Open("home");
            try { Application.Run(); }
            finally { wait.Unregister(null); window?.Close(); }
            return 0;
        }
        catch (Exception e)
        {
            if (args.Any(a=>a.EndsWith("-test"))) Console.Error.WriteLine(e);
            else MessageBox.Show(e.Message,"爪爪看板启动失败",MessageBoxButtons.OK,MessageBoxIcon.Error);
            return 1;
        }
    }
}
