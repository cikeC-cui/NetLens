using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;

namespace NetLens;

internal sealed class Widget : Form
{
    readonly Sampler sampler;
    readonly Bitmap pets;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly ToolTip hints = new();
    readonly Icon? paw;
    internal event Action<string>? OpenPage;
    Point? drag;
    int hover;
    Glance? painted;
    static readonly Color Ink = Color.FromArgb(76,55,45);
    static readonly Color Paper = Color.FromArgb(255,250,235);
    static readonly Color Edge = Color.FromArgb(104,75,55);
    protected override bool ShowWithoutActivation => true;
    public Widget(Sampler source)
    {
        sampler=source;
        Text="爪爪看板 · 网络小窗";
        BackColor=Paper;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None;
        ShowInTaskbar=false;
        TopMost=true;
        DoubleBuffered=true;
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("NetLens.Mascots.png")!;
        using var art=new Bitmap(stream);
        pets=new Bitmap(art,new Size(480,480*art.Height/art.Width));
        paw=Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        VisibleChanged+=(_,_)=>{
            sampler.WidgetVisible=Visible;
            timer.Enabled=Visible;
            if(Visible) Invalidate();
        };
        timer.Tick+=(_,_)=>{ if(painted!=sampler.Mini) Invalidate(); };
        FormClosing+=(_,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged+=ResetCorner;
    }
    void ResetCorner(object? sender,EventArgs e)
    {
        if(IsHandleCreated && Visible) BeginInvoke(DockCorner);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged-=ResetCorner;
            timer.Dispose();hints.Dispose();pets.Dispose();paw?.Dispose();
        }
        base.Dispose(disposing);
    }
    static Rectangle Position(Rectangle a) => new(a.Right-a.Width/4-10,a.Top+10,a.Width/4,a.Height/4);
    public void DockCorner()
    {
        Bounds=Position(Screen.PrimaryScreen!.WorkingArea);
        Show();
        BringToFront();
    }
    public bool Toggle()
    {
        if(InvokeRequired) return (bool)Invoke(new Func<bool>(Toggle))!;
        if(Visible) Hide(); else DockCorner();
        return Visible;
    }
    static GraphicsPath Round(RectangleF r,float radius)
    {
        var path=new GraphicsPath();
        float d=2*radius;
        path.AddArc(r.Left,r.Top,d,d,180,90);
        path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
        path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if(Width<=0||Height<=0)return;
        using var shape=Round(ClientRectangle,Width*.05f);
        var old=Region;
        Region=new Region(shape);
        old?.Dispose();
    }
    int Hit(Point p)
    {
        int x=p.X*480/Width,y=p.Y*258/Height;
        if(x>384&&y<52)return 1;
        if(y>=196&&y<250)return x<240?2:3;
        return 0;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(drag is Point p)
        {
            var a=Screen.FromPoint(MousePosition).WorkingArea;
            Location=new Point(Math.Clamp(MousePosition.X-p.X,a.Left,Math.Max(a.Left,a.Right-Width)),
                Math.Clamp(MousePosition.Y-p.Y,a.Top,Math.Max(a.Top,a.Bottom-Height)));
            return;
        }
        int h=Hit(e.Location);
        if(h==hover)return;
        hover=h;Cursor=h==0?Cursors.SizeAll:Cursors.Hand;
        hints.SetToolTip(this,h switch {1=>"收进右下角的托盘，双击爪印可恢复",2=>"看看哪个软件在用代理",3=>"查一查网站卡在哪一步",_=>"拖动可以换位置"});
        Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e){hover=0;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if(e.Button==MouseButtons.Left&&Hit(e.Location)==0){drag=e.Location;Capture=true;}
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if(e.Button!=MouseButtons.Left)return;
        if(drag!=null){drag=null;Capture=false;return;}
        switch(Hit(e.Location))
        {
            case 1: Hide();break;
            case 2: OpenPage?.Invoke("home");break;
            case 3: OpenPage?.Invoke("probe");break;
        }
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if(key==Keys.Escape){Hide();return true;}
        if(key==Keys.Enter){OpenPage?.Invoke("home");return true;}
        return base.ProcessCmdKey(ref msg,key);
    }
    internal static string Rate(double? b)
    {
        if(b is not double v)return "—";
        string[] units=["B/s","KB/s","MB/s","GB/s"];
        int i=0;
        while(v>=1024&&i<3){v/=1024;i++;}
        return v.ToString(v<10&&i!=0?"0.0":"0")+" "+units[i];
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        float sx=Width/480f,sy=Height/258f;
        float unit=Math.Min(sx,sy);
        var data=painted=sampler.Mini;
        void Box(float x,float y,float w,float h,float radius,Color fill,float border=0)
        {
            using var path=Round(new(x*sx,y*sy,w*sx,h*sy),radius*unit);
            using var brush=new SolidBrush(fill);g.FillPath(brush,path);
            if(border>0){using var pen=new Pen(Edge,border*unit);g.DrawPath(pen,path);}
        }
        void Say(string s,float x,float y,float w,float h,float size,bool bold=true,Color? color=null,bool center=false)
        {
            using var font=new Font("Microsoft YaHei UI",unit*size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
            using var brush=new SolidBrush(color??Ink);
            using var fmt=new StringFormat{LineAlignment=StringAlignment.Center,Alignment=center?StringAlignment.Center:StringAlignment.Near,
                FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter};
            g.DrawString(s,font,brush,new RectangleF(x*sx,y*sy,w*sx,h*sy),fmt);
        }
        Box(1.6f,1.6f,476.8f,254.8f,22,Paper,3);
        if(paw!=null)g.DrawIcon(paw,new Rectangle((int)(20*sx),(int)(12*sy),(int)(27*unit),(int)(27*unit)));
        Say("爪爪看板",52,9,180,34,20);
        Box(385,10,78,33,14,hover==1?Color.Bisque:Color.FromArgb(250,234,206));
        Say("收起  –",385,10,78,33,16,true,null,true);
        float w=Math.Min(164*sx,85*sy*pets.Width/pets.Height);
        g.DrawImage(pets,100*sx-w/2,132*sy-w*pets.Height/pets.Width,w,w*pets.Height/pets.Width);
        Say(data.Network,192,48,270,40,25);
        Say($"系统代理{(data.Proxy?"已开":"已关")}  ·  隧道网卡 {data.Vpns} 张",193,86,270,36,16,false);
        Box(17,139,218,49,14,Color.FromArgb(222,240,255));
        Box(245,139,218,49,14,Color.FromArgb(220,244,228));
        Say("↓ 下载",25,139,78,49,17,true,Color.FromArgb(39,95,144),true);
        Say(Rate(data.Speed?.Down),102,139,130,49,19,true,null,true);
        Say("↑ 上传",253,139,78,49,17,true,Color.FromArgb(29,116,90),true);
        Say(Rate(data.Speed?.Up),330,139,130,49,19,true,null,true);
        Box(17,198,218,45,14,hover==2?Color.FromArgb(255,184,92):Color.FromArgb(255,210,129),2);
        Box(245,198,218,45,14,hover==3?Color.FromArgb(255,206,193):Color.White,2);
        Say("看软件走哪条路",17,198,218,45,17,true,null,true);
        Say("网站打不开？",245,198,218,45,17,true,null,true);
    }

    internal static int SmokeTest()
    {
        using var sampler=new Sampler();
        sampler.WidgetVisible=true;
        using var w=new Widget(sampler);
        w.Opacity=0;
        w.DockCorner();
        Application.DoEvents();
        if(!w.Visible || !sampler.WidgetVisible || w.Toggle() || sampler.WidgetVisible || !w.Toggle())return 1;
        Thread.Sleep(2150);
        using var bmp=new Bitmap(w.Width,w.Height);
        w.DrawToBitmap(bmp,w.ClientRectangle);
        Directory.CreateDirectory("artifacts");
        bmp.Save(Path.Combine("artifacts","widget.png"),System.Drawing.Imaging.ImageFormat.Png);
        var a=Screen.PrimaryScreen!.WorkingArea;
        if(!w.TopMost||w.Width!=a.Width/4||w.Height!=a.Height/4||!a.Contains(w.Bounds))return 1;
        if(w.Hit(new Point(w.Width/4,w.Height*85/100))!=2||w.Hit(new Point(w.Width*3/4,w.Height*85/100))!=3)return 1;
        w.Hide();
        Console.WriteLine($"PASS widget {w.Width}x{w.Height} top-right hide restore");
        return 0;
    }
}
