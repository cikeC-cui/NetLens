using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using static System.Runtime.InteropServices.Marshal;

namespace NetLens;

internal record SocketRow(int Pid, int State, IPAddress Local, int Port, IPAddress Remote, int Target);
internal record Route(int Index, string Prefix, string Gateway, uint Metric);
internal record Decision(Route Route, string Source);

// Windows x64: offsets from SOCKADDR_INET, MIB_IPFORWARD_ROW2 and TCP owner PID tables.
internal static class Native
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr buffer, ref int size, int sort, int family, int tableClass, int reserved);
    [DllImport("iphlpapi.dll")]
    static extern uint GetIpForwardTable2(ushort family, out IntPtr table);
    [DllImport("iphlpapi.dll")]
    static extern void FreeMibTable(IntPtr table);
    [DllImport("iphlpapi.dll")]
    static extern uint GetBestRoute2(IntPtr luid, int index, IntPtr source, byte[] dest, uint options, [Out] byte[] row, [Out] byte[] bestSource);

    static IPAddress Ip(ReadOnlySpan<byte> data, bool v6)
    {
        if (!v6) return new IPAddress(data[..4]);
        var ip = new IPAddress(data[..16], BitConverter.ToUInt32(data[16..]));
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    static IPAddress SockAddr(ReadOnlySpan<byte> data) =>
        data[0] == 23 ? Ip(data[8..], true) : Ip(data[4..], false);

    static Route ParseRoute(ReadOnlySpan<byte> row)
    {
        string gateway = SockAddr(row[44..]).ToString();
        return new(BitConverter.ToInt32(row[8..]), $"{SockAddr(row[12..])}/{row[40]}",
            gateway is "0.0.0.0" or "::" ? "在链路上" : gateway, BitConverter.ToUInt32(row[84..]));
    }

    public static List<Route> Routes()
    {
        uint rc = GetIpForwardTable2(0, out var table);
        if (rc != 0) throw new Win32Exception((int)rc);
        try
        {
            var result = new List<Route>();
            int size = ReadInt32(table);
            byte[] row = new byte[104];
            for (int i = 0; i < size; i++)
            {
                Copy(table + 8 + i * 104, row, 0, 104);
                result.Add(ParseRoute(row));
            }
            return result;
        }
        finally { FreeMibTable(table); }
    }

    public static Decision? Best(IPAddress dest)
    {
        byte[] address = new byte[28], row = new byte[104], source = new byte[28];
        bool v6 = dest.AddressFamily == AddressFamily.InterNetworkV6;
        address[0] = (byte)(v6 ? 23 : 2);
        dest.GetAddressBytes().CopyTo(address, v6 ? 8 : 4);
        if (v6) BitConverter.GetBytes((uint)dest.ScopeId).CopyTo(address, 24);
        return GetBestRoute2(IntPtr.Zero, 0, IntPtr.Zero, address, 0, row, source) == 0 ?
            new(ParseRoute(row), SockAddr(source).ToString()) : null;
    }

    public static List<SocketRow> Sockets(bool v6)
    {
        var sockets = new List<SocketRow>();
        int family = v6 ? 23 : 2, stride = v6 ? 56 : 24;
        int size = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            IntPtr buffer = size == 0 ? IntPtr.Zero : AllocHGlobal(size);
            try
            {
                uint rc = GetExtendedTcpTable(buffer, ref size, 0, family, 5, 0);
                if (rc == 122) { size += stride * 128; continue; }
                if (rc != 0) throw new Win32Exception((int)rc);
                int count = ReadInt32(buffer);
                byte[] b = new byte[stride];
                for (int i = 0; i < count; i++)
                {
                    Copy(buffer + 4 + i * stride, b, 0, stride);
                    int state = BitConverter.ToInt32(b, v6 ? 48 : 0);
                    if (state is not (2 or 3 or 5)) continue;
                    int Port(int offset) => b[offset] * 256 + b[offset + 1];
                    sockets.Add(new(BitConverter.ToInt32(b, stride - 4), state,
                        Ip(b.AsSpan(v6 ? 0 : 4), v6), Port(v6 ? 20 : 8),
                        Ip(b.AsSpan(v6 ? 24 : 12), v6), Port(v6 ? 44 : 16)));
                }
                return sockets;
            }
            finally { if (buffer != IntPtr.Zero) FreeHGlobal(buffer); }
        }
        throw new Win32Exception(122);
    }
}
