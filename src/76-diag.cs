// NkHub : 76-diag.cs - split from 70-tools.cs on 2026-11-29 (no logic change).
// NkHub · 工具模块（版本备份 / 内存探测 / 自检 / 快捷移动 / 强化 / 物品刷新 / 学习 / 表格导出）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
#if !NET8_0_OR_GREATER
// .NET 8 没有 System.Web.Script.Serialization；用 src\JsonCompat.cs 里的替身
using System.Web.Script.Serialization;
#endif
using System.Windows.Forms;
using System.Security.Cryptography;

namespace NkHub
{
    /// <summary>静默失败计数（v0.26）：源码里所有 <c>catch { }</c> 都改成 <c>catch { Diag.Swallowed++; }</c>，
    /// 不改变行为，只让「吞掉的异常」在 <c>/api/capture/status</c> 的 <c>swallowed</c> 字段可见，便于排障。</summary>
    public static class Diag
    {
        public static long Swallowed;
    }
}
