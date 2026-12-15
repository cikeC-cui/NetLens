using System.Runtime.InteropServices;

namespace NetLens;

internal static class Startup
{
    public static string Shortcut
    {
        get
        {
            var folder=Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if(string.IsNullOrEmpty(folder))throw new IOException("找不到当前用户的启动目录");
            return Path.Combine(folder,"NetLens-流量看板.lnk");
        }
    }
    static bool Link(string file,bool create)
    {
        var type=Type.GetTypeFromProgID("WScript.Shell")??throw new IOException("系统不支持快捷方式");
        dynamic shell=Activator.CreateInstance(type)!;
        try
        {
            dynamic link=shell.CreateShortcut(file);
            try
            {
                if(create)
                {
                    link.TargetPath=Environment.ProcessPath!;
                    link.Arguments="--tray";
                    link.WorkingDirectory=AppContext.BaseDirectory;
                    link.Description="爪爪看板 · 登录后在托盘统计流量";
                    link.Save();
                }
                return string.Equals((string)link.TargetPath,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)
                    && (string)link.Arguments=="--tray";
            }
            finally{Marshal.FinalReleaseComObject(link);}
        }
        finally{Marshal.FinalReleaseComObject(shell);}
    }
    public static bool IsEnabled(string? path=null)
    {
        string file=path??Shortcut;
        if(!File.Exists(file))return false;
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0 || !Link(file,false))
            throw new IOException("同名快捷方式不是当前版本，未更改");
        return true;
    }
    public static void Set(bool on,string? path=null)
    {
        string file=path??Shortcut;
        if(IsEnabled(file)==on)return;
        if(on)Link(file,true);else File.Delete(file);
        if(IsEnabled(file)!=on)throw new IOException("启动项验证失败");
    }
    public static int Command(string mode)
    {
        try
        {
            if(mode!="--startup-status")Set(mode=="--enable-startup");
            Console.WriteLine(IsEnabled()?"STARTUP_ON --tray":"STARTUP_OFF");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine("STARTUP_ERROR "+e.Message);return 2;}
    }
}
