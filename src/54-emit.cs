// NkHub · 容器落库入口（报文 / 旧字节流各走各的）
// 2026-11-27 由 src\50-capture.cs 拆出（纯移动，不改逻辑）
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace NkHub
{
    public static partial class Capture
    {
        /// <summary>报文级箱子快照：只按坐标 + 槽位落库，不做任何「这是不是玩家面板/背包」的猜测。</summary>
        static void EmitChestSnapshot(Dictionary<int, string[]> slots, int px, int py, int pz,
                                      Dictionary<int, string> elf = null, Dictionary<int, int> dur = null,
                                      Dictionary<int, string> gems = null, Dictionary<int, string> ench = null,
                                      int ctype = 0)
        {
            EmitContainerCore(slots, px, py, pz, true, elf, dur, gems, ench, ctype, true, false);
        }

        /// <summary>旧字节流箱子：保留历史身份启发式（只影响旧路径，报文级不受影响）。</summary>
        static void EmitLegacyContainer(Dictionary<int, string[]> slots, int px, int py, int pz, bool hasCoord,
                                        Dictionary<int, string> elf = null, bool isShelf = false,
                                        Dictionary<int, int> dur = null, Dictionary<int, string> gems = null,
                                        Dictionary<int, string> ench = null, int ctype = 0)
        {
            if (!LegacyIdentityOk(slots, elf, isShelf, hasCoord, ctype)) return;
            EmitContainerCore(slots, px, py, pz, hasCoord, elf, dur, gems, ench, ctype, false, isShelf);
        }

        /// <summary>真实落库：合并/覆盖/广播。身份判断一律在入口层做完，这里不再判断。</summary>
        static void EmitContainerCore(Dictionary<int, string[]> slots, int px, int py, int pz, bool hasCoord,
                                      Dictionary<int, string> elf, Dictionary<int, int> dur,
                                      Dictionary<int, string> gems, Dictionary<int, string> ench,
                                      int ctype, bool snapshot, bool isShelf)
        {
            // v0.10.09：解析诊断（默认关）
            try { LogParse(px, py, pz, slots ?? new Dictionary<int, string[]>(), isShelf); } catch { Diag.Swallowed++; }

            // v0.21.5/0.21.8：最近一次容器报文 + 诊断样本
            try { RememberContainer(slots, dur, ContainerType, hasCoord, px + "," + py + "," + pz); } catch { Diag.Swallowed++; }

            var keys = slots.Keys.OrderBy(k => k)
                .Select(k => k + ":" + slots[k][0] + ":" + slots[k][1]);
            // v4.32：空箱子内容为空，签名必须带坐标，否则所有空箱会算成同一个
            string raw = px + "," + py + "," + pz + "|" + string.Join("|", keys);
            string sig;
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                var h = md5.ComputeHash(Encoding.UTF8.GetBytes(raw));
                sig = BitConverter.ToString(h).Replace("-", "").Substring(0, 12).ToLowerInvariant();
            }

            lock (Lock)
            {
                CapturedChest cc = null;
                // v3.64：扁平格式一个箱子会分成好几帧（0-46 / 47-106…），按坐标合并成同一个箱子
                if (hasCoord)
                    cc = Chests.Values.FirstOrDefault(x => x.HasCoord && x.cx == px && x.cy == py && x.cz == pz);
                if (cc == null && !Chests.TryGetValue(sig, out cc))
                {
                    cc = new CapturedChest { Sig = sig, cx = px, cy = py, cz = pz, First = DateTime.Now };
                    Chests[sig] = cc;
                }
                cc.Last = DateTime.Now;
                // 报文级解析给的是完整快照 —— 先清空再写；旧的字节流路径仍是并集合并。
                if (snapshot && hasCoord)
                {
                    cc.Slots.Clear();
                    cc.Dur.Clear(); cc.Gems.Clear(); cc.Ench.Clear(); cc.Elf.Clear();
                    cc.LastFull = true;
                }
                else cc.LastFull = false;
                // 容量：28 = 150 格海盗箱；其余（含类型未知）一律按 30 格储物箱
                if (ctype == 28) cc.Capacity = 150;
                else if (ctype != 0) cc.Capacity = 30;
                else if (snapshot && cc.Capacity <= 0) cc.Capacity = 30;
                // 兜底分类：30 格箱不可能出现 ≥30 的槽位，出现就是 150 格海盗箱
                if (snapshot && slots.Count > 0 && cc.Capacity != 150 && slots.Keys.Max() >= 30)
                    cc.Capacity = 150;
                if (dur != null) foreach (var kv in dur) cc.Dur[kv.Key] = kv.Value;   // v0.10.12
                if (gems != null) foreach (var kv in gems) cc.Gems[kv.Key] = kv.Value;
                if (ench != null) foreach (var kv in ench) cc.Ench[kv.Key] = kv.Value;   // v0.10.13
                if (isShelf) cc.Stall = true;                                            // v4.30：价格字段
                if ((DateTime.UtcNow - _stallSeenAt).TotalSeconds < 2) cc.Stall = true;   // v4.29：方块 id 兜底
                if (hasCoord)
                {
                    cc.CoordHits++;
                    cc.cx = px; cc.cy = py; cc.cz = pz;
                    cc.HasCoord = true;
                }
                _dirty = true;
                try
                {
                    Server.BoxSyncCount++;
                    Server.LastBoxSync = DateTime.Now.ToString("HH:mm:ss.fff") + " (" + px + "," + py + "," + pz + ")";
                    Server.Broadcast("box_sync", new { cx = px, cy = py, cz = pz, slots = slots.Count });
                }
                catch { Diag.Swallowed++; }
                // v3.64：按槽位并集合并（跨帧补齐）
                if (hasCoord)
                {
                    foreach (var kv in slots) cc.Slots[kv.Key] = kv.Value;
                    if (elf != null) foreach (var kv in elf) cc.Elf[kv.Key] = kv.Value;
                }
                else if (slots.Count > cc.Slots.Count)
                {
                    // 保留更完整的一次观测
                    cc.Slots = new Dictionary<int, string[]>();
                    foreach (var kv in slots) cc.Slots[kv.Key] = kv.Value;
                }
            }
            MaybeAutoImport();
        }

        /// <summary>v3.40：抓到容器后自动写进「箱子内容」（节流 3 秒，后台线程，失败静默）</summary>
        static void MaybeAutoImport()
        {
            if (!AutoImportChest) return;
            lock (_autoLock)
            {
                if ((DateTime.Now - _lastAutoImport).TotalMilliseconds < 60) return;   // v3.75：0.3s -> 0.12s
                _lastAutoImport = DateTime.Now;
            }
            ThreadPool.QueueUserWorkItem(_ => { try { ImportToStore(); } catch { Diag.Swallowed++; } });
        }

    }
}
