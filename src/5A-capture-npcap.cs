// NkHub · 5A-capture-npcap.cs
// 2026-12-10：抓包后端扩展——链路层（Npcap）+ 多网卡原始套接字。
//
// 背景（真实诊断包结论）：部分环境（游戏加速器 / VPN / 虚拟网卡 / WFP 代理）里，
// SIO_RCVALL 原始套接字只回显「本机发出」的包，服务器下发的包一帧也收不到。
// 箱子内容（msgid 0x0234）只在服务器下发方向出现，于是表现就是「永远识别不到箱子」，
// 而界面还一直显示「抓包中」，用户完全看不出问题。
//
// 对策：
//   1) 装了 Npcap（Wireshark 自带，https://npcap.com）就优先走它 —— 抓链路层，双向都有；
//   2) 没有 Npcap 就回落到原始套接字，但**每块本机网卡都开一个**（不再只绑默认出口网卡），
//      避免「多网卡时抓错了网卡」这一类单向问题；
//   3) 后端与实际绑定的网卡都进 /api/capture/status 和诊断包，便于远程判断。
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace NkHub
{
    public static partial class Capture
    {
        /// <summary>当前抓包后端："npcap"（链路层）或 "raw"（原始套接字）</summary>
        public static string Backend = "raw";
        /// <summary>后端细节（网卡名 / 失败原因），诊断包和状态接口里都会带</summary>
        public static string BackendNote = "";

        static IntPtr _pcap;
        static int _pcapDlt;
        static readonly List<Socket> _socks = new List<Socket>();
        static readonly object _sockLock = new object();
        static HashSet<string> _localIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool _wpcapLoaded;
        static string _wpcapPath = "";

        /// <summary>这个地址是不是本机的（用于判定方向：本机发出 = 上行）</summary>
        public static bool IsLocalIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return false;
            if (_localIps != null && _localIps.Contains(ip)) return true;
            return LocalIp.Length > 0 && ip == LocalIp;
        }

        static HashSet<string> CollectLocalIps(string primary)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                            string s = ua.Address.ToString();
                            if (s.StartsWith("169.254.", StringComparison.Ordinal)) continue;  // APIPA，抓不到东西
                            set.Add(s);
                        }
                    }
                    catch { Diag.Swallowed++; }
                }
            }
            catch { Diag.Swallowed++; }
            if (!string.IsNullOrEmpty(primary) && primary != "0.0.0.0") set.Add(primary);
            return set;
        }

        // ==================== 原始套接字（每块网卡一个） ====================

        /// <summary>
        /// 原始套接字后端：对每块本机 IPv4 网卡各开一个 SIO_RCVALL 套接字。
        /// 只绑默认出口网卡时，游戏流量若走另一块网卡就完全抓不到（表现为单向/空抓）。
        /// </summary>
        static void StartRawSockets(string primary)
        {
            Backend = "raw";
            _localIps = CollectLocalIps(primary);
            if (_localIps.Count == 0 && !string.IsNullOrEmpty(primary)) _localIps.Add(primary);
            BackendNote = "原始套接字 · " + string.Join(",", new List<string>(_localIps).ToArray());

            int opened = 0;
            var failed = new StringBuilder();
            foreach (var ip in _localIps)
            {
                try
                {
                    var s = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
                    s.Bind(new IPEndPoint(IPAddress.Parse(ip), 0));
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.HeaderIncluded, true);
                    s.IOControl(unchecked((int)0x98000001), new byte[] { 1, 0, 0, 0 }, null);   // SIO_RCVALL
                    s.ReceiveBufferSize = 8 * 1024 * 1024;
                    lock (_sockLock) _socks.Add(s);
                    var th = new Thread(() => RawLoop(s)) { IsBackground = true, Name = "nk-raw-" + ip };
                    th.Start();
                    opened++;
                }
                catch (Exception ex)
                {
                    if (failed.Length > 0) failed.Append("; ");
                    failed.Append(ip).Append(": ").Append(ex.Message);
                }
            }
            if (opened == 0)
                throw new InvalidOperationException("原始套接字绑定失败（需要管理员权限）" +
                    (failed.Length > 0 ? "：" + failed : ""));
        }

        static void RawLoop(Socket s)
        {
            var buf = new byte[65535];
            while (Running)
            {
                int n;
                try { n = s.Receive(buf); }
                catch { if (!Running) break; continue; }
                ProcessPacket(buf, 0, n);
            }
        }

        // ==================== Npcap（Wireshark 的抓包驱动） ====================

        static class NpcapApi
        {
            [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int pcap_findalldevs(out IntPtr alldevs, StringBuilder errbuf);
            [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern void pcap_freealldevs(IntPtr alldevs);
            [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
            internal static extern IntPtr pcap_open_live(string device, int snaplen, int promisc, int to_ms, StringBuilder errbuf);
            [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int pcap_datalink(IntPtr p);
            [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int pcap_next_ex(IntPtr p, out IntPtr pkt_header, out IntPtr pkt_data);
            [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern void pcap_close(IntPtr p);
            [DllImport("wpcap.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern void pcap_breakloop(IntPtr p);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PcapIf
        {
            public IntPtr Next;
            public IntPtr Name;          // char*
            public IntPtr Description;   // char*
            public IntPtr Addresses;     // pcap_addr*
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PcapAddr
        {
            public IntPtr Next;
            public IntPtr Addr;          // sockaddr*
            public IntPtr Netmask;
            public IntPtr Broadaddr;
            public IntPtr Dstaddr;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetDllDirectoryW(string path);

        /// <summary>找并加载 wpcap.dll：先按系统搜索路径，再试 Npcap 的默认安装目录</summary>
        static bool LoadWpcap()
        {
            if (_wpcapLoaded) return true;
            var dirs = new List<string>();
            try
            {
                string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
                if (!string.IsNullOrEmpty(sys)) dirs.Add(Path.Combine(sys, "Npcap"));
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(win)) dirs.Add(Path.Combine(win, "System32", "Npcap"));
            }
            catch { Diag.Swallowed++; }
            dirs.Add(@"C:\Windows\System32\Npcap");

            try { if (LoadLibraryW("wpcap.dll") != IntPtr.Zero) { _wpcapLoaded = true; _wpcapPath = "系统搜索路径"; return true; } }
            catch { Diag.Swallowed++; }

            foreach (var d in dirs)
            {
                try
                {
                    string f = Path.Combine(d, "wpcap.dll");
                    if (!File.Exists(f)) continue;
                    SetDllDirectoryW(d);
                    if (LoadLibraryW(f) != IntPtr.Zero) { _wpcapLoaded = true; _wpcapPath = d; return true; }
                }
                catch { Diag.Swallowed++; }
                finally { try { SetDllDirectoryW(null); } catch { Diag.Swallowed++; } }
            }
            return false;
        }

        static bool DeviceHasIp(IntPtr addrs, string ip)
        {
            if (string.IsNullOrEmpty(ip) || addrs == IntPtr.Zero) return false;
            IntPtr cur = addrs;
            int guard = 0;
            while (cur != IntPtr.Zero && guard++ < 64)
            {
                PcapAddr a;
                try { a = Marshal.PtrToStructure<PcapAddr>(cur); } catch { return false; }
                if (a.Addr != IntPtr.Zero)
                {
                    try
                    {
                        var buf = new byte[16];
                        Marshal.Copy(a.Addr, buf, 0, 16);
                        int fam = BitConverter.ToUInt16(buf, 0);
                        if (fam == 2)   // AF_INET
                        {
                            string s = buf[4] + "." + buf[5] + "." + buf[6] + "." + buf[7];
                            if (string.Equals(s, ip, StringComparison.Ordinal)) return true;
                        }
                    }
                    catch { Diag.Swallowed++; }
                }
                cur = a.Next;
            }
            return false;
        }

        /// <summary>尝试用 Npcap 起抓包；没有 Npcap / 打不开网卡都返回 false（调用方回落原始套接字）</summary>
        static bool TryStartNpcap()
        {
            BackendNote = "";
            if (!LoadWpcap())
            {
                BackendNote = "未装 Npcap（已回落原始套接字）";
                return false;
            }

            // 允许用环境变量强制指定网卡（排障用）：NKHUB_NPCAP_DEV=\Device\NPF_{GUID}
            string forced = null;
            try { forced = Environment.GetEnvironmentVariable("NKHUB_NPCAP_DEV"); } catch { Diag.Swallowed++; }

            IntPtr alldevs = IntPtr.Zero;
            var err = new StringBuilder(512);
            try
            {
                if (NpcapApi.pcap_findalldevs(out alldevs, err) != 0 || alldevs == IntPtr.Zero)
                {
                    BackendNote = "Npcap 枚举网卡失败：" + err.ToString().Trim();
                    return false;
                }
            }
            catch (Exception ex)
            {
                BackendNote = "Npcap 不可用：" + ex.Message;
                return false;
            }

            string best = null, bestDesc = null, first = null, firstDesc = null;
            try
            {
                IntPtr cur = alldevs;
                int guard = 0;
                while (cur != IntPtr.Zero && guard++ < 128)
                {
                    PcapIf d;
                    try { d = Marshal.PtrToStructure<PcapIf>(cur); } catch { break; }
                    string name = d.Name == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(d.Name);
                    string desc = d.Description == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(d.Description);
                    if (!string.IsNullOrEmpty(name) && name.IndexOf("NPF_Loopback", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        if (forced != null && string.Equals(name, forced, StringComparison.OrdinalIgnoreCase))
                        {
                            best = name; bestDesc = desc;
                            break;
                        }
                        if (best == null && DeviceHasIp(d.Addresses, LocalIp)) { best = name; bestDesc = desc; }
                        if (first == null) { first = name; firstDesc = desc; }
                    }
                    cur = d.Next;
                }
            }
            finally
            {
                try { NpcapApi.pcap_freealldevs(alldevs); } catch { Diag.Swallowed++; }
            }

            if (best == null) { best = first; bestDesc = firstDesc; }
            if (string.IsNullOrEmpty(best)) { BackendNote = "Npcap 没找到可用网卡"; return false; }

            var err2 = new StringBuilder(512);
            IntPtr h;
            try { h = NpcapApi.pcap_open_live(best, 65535, 1, 200, err2); }
            catch (Exception ex) { BackendNote = "Npcap 打开网卡失败：" + ex.Message; return false; }
            if (h == IntPtr.Zero)
            {
                BackendNote = "Npcap 打开网卡失败：" + err2.ToString().Trim();
                return false;
            }

            _pcap = h;
            try { _pcapDlt = NpcapApi.pcap_datalink(h); } catch { _pcapDlt = 1; }
            Backend = "npcap";
            BackendNote = "Npcap（" + _wpcapPath + "）· " + (string.IsNullOrEmpty(bestDesc) ? best : bestDesc);
            return true;
        }

        static void NpcapLoop()
        {
            var buf = new byte[65536];
            IntPtr hdr, data;
            while (Running)
            {
                int rc;
                try { rc = NpcapApi.pcap_next_ex(_pcap, out hdr, out data); }
                catch { if (!Running) break; continue; }
                if (rc == 0) continue;       // 超时，继续等下一次
                if (rc < 0) break;           // 出错 / 被关闭

                int caplen;
                try { caplen = Marshal.ReadInt32(hdr, 16); } catch { continue; }   // pcap_pkthdr: ts(16) + caplen
                if (caplen <= 0) continue;
                if (caplen > buf.Length) caplen = buf.Length;
                try { Marshal.Copy(data, buf, 0, caplen); } catch { continue; }

                int ip = LinkIpOffset(buf, caplen, _pcapDlt);
                if (ip < 0) { Interlocked.Increment(ref Packets); continue; }   // ARP/IPv6 等
                ProcessPacket(buf, ip, caplen);
            }
        }

        /// <summary>
        /// 从链路层帧算出 IPv4 头偏移；不是 IPv4 返回 -1。
        /// dlt 取 pcap_datalink：1=以太网（含 802.1Q/QinQ 标签）、101=裸 IP、0=回环（4 字节地址族）。
        /// </summary>
        internal static int LinkIpOffset(byte[] b, int n, int dlt)
        {
            if (b == null) return -1;
            switch (dlt)
            {
                case 1:   // DLT_EN10MB
                {
                    if (n < 14) return -1;
                    int type = (b[12] << 8) | b[13];
                    int off = 14;
                    int guard = 0;
                    while ((type == 0x8100 || type == 0x88A8 || type == 0x9100) && n >= off + 4 && guard++ < 4)
                    {
                        type = (b[off + 2] << 8) | (b[off + 3]);
                        off += 4;
                    }
                    if (type != 0x0800) return -1;
                    return off;
                }
                case 101: // DLT_RAW
                case 12:  // DLT_RAW (部分平台)
                    return (n >= 20 && (b[0] >> 4) == 4) ? 0 : -1;
                case 0:   // DLT_NULL：4 字节地址族
                    return (n >= 24 && (b[4] >> 4) == 4) ? 4 : -1;
                default:
                    return -1;
            }
        }

        /// <summary>停掉所有抓包套接字/句柄（Stop 调用）</summary>
        static void CloseCaptureBackend()
        {
            try
            {
                lock (_sockLock)
                {
                    foreach (var s in _socks) { try { s.Close(); } catch { Diag.Swallowed++; } }
                    _socks.Clear();
                }
            }
            catch { Diag.Swallowed++; }
            try
            {
                if (_pcap != IntPtr.Zero)
                {
                    try { NpcapApi.pcap_breakloop(_pcap); } catch { Diag.Swallowed++; }
                    try { NpcapApi.pcap_close(_pcap); } catch { Diag.Swallowed++; }
                }
            }
            catch { Diag.Swallowed++; }
            _pcap = IntPtr.Zero;
        }
    }
}
