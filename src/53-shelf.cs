// NkHub · 货架识别与落库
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
        /// <summary>v4.31：在一条物品记录 [from,to) 内部找价格字段</summary>
        static bool HasPriceField(byte[] b, int from, int to)
        {
            for (int k = from; k + 3 < to; k++)
                if (b[k] == 0x7A && LooksLikePriceItem(b, k, to)) return true;
            return false;
        }

        /// <summary>v4.30：0x7A <len> "<ns:name>" —— 杂货架商品的价格物品字段</summary>
        static bool LooksLikePriceItem(byte[] b, int i, int n)
        {
            if (i + 3 >= n) return false;
            int len = b[i + 1];
            if (len < 4 || len > 64 || i + 2 + len > n) return false;
            int colon = -1;
            for (int k = i + 2; k < i + 2 + len; k++)
            {
                byte c = b[k];
                if (c == (byte)':') { colon = k - (i + 2); continue; }
                bool ok = (c >= (byte)'a' && c <= (byte)'z') || (c >= (byte)'0' && c <= (byte)'9') || c == (byte)'_';
                if (!ok) return false;
            }
            return colon > 0 && colon < len - 1;   // 必须是 "命名空间:名称" 形状
        }

        static bool HasStallBlockId(byte[] buf)
        {
            if (buf == null || buf.Length < 16) return false;
            string t = Encoding.ASCII.GetString(buf, 0, Math.Min(buf.Length, 4096));
            for (int i = 0; i < StallIds.Length; i++)
                if (t.IndexOf(StallIds[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>v0.18.0：货架落库 —— 按坐标合并，同一个货架再开一次就整体刷新商品与售价</summary>
        static void EmitShelf(int px, int py, int pz, Dictionary<int, ShelfRaw> items,
                              Dictionary<int, int> dur = null, Dictionary<int, string> gems = null,
                              Dictionary<int, string> ench = null)
        {
            if (items == null || items.Count == 0) return;
            ShelfEmitted++;
            double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int wid = CurrentWorldId;   // v0.20：抓包时所在世界（0 = 未知）
            int kept = 0;
            lock (Store.ShelfLock)
            {
                ShelfRec s = Store.Shelves.FirstOrDefault(v => v.x == px && v.y == py && v.z == pz);
                if (s == null)
                {
                    s = new ShelfRec { x = px, y = py, z = pz, first = now };
                    Store.Shelves.Add(s);
                }
                if (wid > 0) s.world = wid;
                s.last = now;
                s.hits++;
                var list = new List<ShelfItemRec>();
                foreach (var kv in items.OrderBy(k => k.Key))
                {
                    var r = kv.Value;
                    if (r == null || string.IsNullOrEmpty(r.id)) continue;
                    string pn = "";
                    try { pn = Store.NameOf(r.priceItem); } catch { Diag.Swallowed++; }
                    var rec = new ShelfItemRec
                    {
                        slot = kv.Key,
                        itemId = r.id,
                        name = Store.NameOf(r.id),
                        count = (int)r.cnt,
                        priceItem = r.priceItem ?? "",
                        priceName = pn,
                        priceCount = (int)r.priceCnt,
                        state = r.state
                    };
                    // v0.20：具体属性 —— 与箱子明细同一套解析结果，按槽位对齐
                    try
                    {
                        var ci = new ChestItem { itemId = r.id };
                        int dv;
                        if (dur != null && dur.TryGetValue(kv.Key, out dv) && dv > 0) ci.durable = dv;
                        string gv, ev;
                        if (gems != null && gems.TryGetValue(kv.Key, out gv)) ApplyGems(ci, gv);
                        if (ench != null && ench.TryGetValue(kv.Key, out ev)) ApplyEnchants(ci, ev);
                        rec.durable = ci.durable;
                        rec.gems = ci.gems;
                        rec.enchants = ci.enchants;
                    }
                    catch { Diag.Swallowed++; }
                    list.Add(rec);
                }
                if (list.Count > 0) { s.items = list; kept = list.Count; }
            }
            if (kept > 0) Store.ScheduleSaveShelves();
            try { Server.Broadcast("shelf_sync", new { x = px, y = py, z = pz, count = kept }); } catch { Diag.Swallowed++; }
        }

    }
}
