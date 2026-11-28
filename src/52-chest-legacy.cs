// NkHub · 旧字节流箱子识别（兼容路径，含历史身份启发式）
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
        // 物品 id：命名空间:名称，如 default:alcohol / farming:tomato
        /// <summary>
        /// v0.11.4：玩家装备栏/资料面板会被伪装成容器抓进来。
        /// 判据（据游戏规则）：精灵装备 **等级 0 不绑定**（可以放进箱子），
        /// **等级 ≥ 1 就绑定到玩家**，不可能出现在箱子里。
        /// 所以只要发现「等级 ≥ 1 的精灵装备」，这个容器就是玩家面板，整段丢弃。
        /// 数据里精灵等级来自 field19 的 elf 解析（code|suit|lvl|raw）。
        /// </summary>
        static bool LooksLikePlayerPanel(Dictionary<int, string[]> slots, Dictionary<int, string> elf)
        {
            if (slots == null) return false;
            foreach (var kv in slots)
            {
                string id = (kv.Value != null && kv.Value.Length > 0) ? (kv.Value[0] ?? "") : "";
                if (id.IndexOf("fairy_equip_", StringComparison.Ordinal) < 0) continue;
                int lvl = 0;
                string ev;
                if (elf != null && elf.TryGetValue(kv.Key, out ev) && !string.IsNullOrEmpty(ev))
                {
                    var p = ev.Split('|');
                    if (p.Length >= 3) int.TryParse(p[2], out lvl);
                }
                if (lvl >= 1) return true;   // 已绑定 → 玩家面板
            }
            // v0.11.5：玩家装备栏只有 6 个部位（头/身/腿/脚/副手/戒指），
            // 且清一色是装备。真箱子最少 8 格、物品混杂。
            return false;
        }

        /// <summary>旧字节流路径的身份判定：收礼箱 / 玩家装备栏 / 背包 / 货架。
        /// 2026-11-27 起只服务旧路径；报文级快照直接落库，不经过这里。</summary>
        static bool LegacyIdentityOk(Dictionary<int, string[]> slots, Dictionary<int, string> elf,
                                     bool isShelf, bool hasCoord, int ctype)
        {
            // v0.12.2：收礼箱 / 发礼箱
            try
            {
                foreach (var kv in slots)
                {
                    string iid = (kv.Value != null && kv.Value.Length > 0) ? (kv.Value[0] ?? "") : "";
                    if (iid == "default:receive_gift_box" || iid == "default:send_gift_box"
                        || iid.IndexOf("gift", StringComparison.OrdinalIgnoreCase) >= 0)
                    { GiftSkipped++; return false; }
                }
            }
            catch { Diag.Swallowed++; }

            int ctypeNow = ctype != 0 ? ctype : ContainerType;

            // v0.11.4：等级 ≥1 的精灵装备是绑定的 → 玩家装备栏
            if (LooksLikePlayerPanel(slots, elf)) { PlayerPanelSkipped++; return false; }

            // v4.32：货架不进箱子列表
            if (isShelf) { StallSkipped++; return false; }

            // v0.21.3：玩家面板 / 背包报文
            try
            {
                bool bagLike = LooksLikePlayerPanel(slots, elf) ||
                               (!hasCoord && ctypeNow == 0 && slots != null && slots.Count >= 2);
                if (bagLike) { PlayerPanelSkipped++; return false; }
            }
            catch { Diag.Swallowed++; }
            return true;
        }

        /// <summary>
        /// v3.65：找裸的 08 x 10 y 18 z（扁平箱子格式，坐标前面没有 0a len 包裹）
        /// </summary>
        static bool TryFlatPos(byte[] b, int from, int n, out int cx, out int cy, out int cz)
        {
            cx = cy = cz = 0;
            int start = Math.Max(0, from);
            int end = Math.Min(n - 4, start + 8192);
            for (int i = start; i < end; i++)
            {
                if (b[i] != 0x08) continue;
                int p = i + 1; long x;
                if (!ReadVarint(b, ref p, n, out x)) continue;
                if (p >= n || b[p] != 0x10) continue;
                int q = p + 1; long y;
                if (!ReadVarint(b, ref q, n, out y)) continue;
                if (q >= n || b[q] != 0x18) continue;
                int r = q + 1; long z;
                if (!ReadVarint(b, ref r, n, out z)) continue;
                int tx = (int)x, ty = (int)y, tz = (int)z;
                if (Math.Abs(tx) < 200000 && Math.Abs(tz) < 200000 && Math.Abs(ty) < 8192)
                {
                    cx = tx; cy = ty; cz = tz;
                    return true;
                }
            }
            return false;
        }

        /// <summary>解析 12 len 08 slot 12 len "id" 18 count 28 x 结构</summary>
        /// <summary>v3.70：解析一条物品记录 12 len [08 格 12 id 18 数量]</summary>
        static bool ParseOneItem(byte[] b, int i, int n, out int end, out int slot, out string id, out long cnt,
                                 out string elfCode, out int elfSuit, out int elfLevel, out string elfRaw)
        {
            end = i; slot = 0; id = null; cnt = 0;
            elfCode = null; elfSuit = 0; elfLevel = 0; elfRaw = null;
            LastDurable = 0; LastGems = ""; EnchIds.Clear(); GemPayloads.Clear();
            LastPriceItem = ""; LastPriceCnt = 0;   // v0.18.0：货架售价
            LastState = 0;                          // v0.19：货架状态位（field13）
            if (i + 4 >= n || b[i] != 0x12) return false;
            int p = i + 1; long L;
            if (!ReadVarint(b, ref p, n, out L) || L < 6 || p + L > n) return false;
            int e = p + (int)L;
            if (b[p] != 0x08) return false;
            int q = p + 1; long sl;
            if (!ReadVarint(b, ref q, e, out sl)) return false;
            if (q >= e || b[q] != 0x12) return false;
            q++; long L2;
            if (!ReadVarint(b, ref q, e, out L2) || q + L2 > e) return false;
            string sid = Encoding.ASCII.GetString(b, q, (int)L2);
            if (!ItemRx.IsMatch(sid)) return false;
            int r = q + (int)L2;
            long c = 0;
            if (r < e && b[r] == 0x18) { int rr = r + 1; ReadVarint(b, ref rr, e, out c); }
            end = e; slot = (int)sl; id = sid; cnt = c;
            // v0.10.13：正确扫字段（先用 ReadVarint 跳过 count 的值）
            //   field5(0x28)  = 耐久（已损耗，越大越破）
            //   field6(0x30)  = 词条 id，重复出现几个就有几条词条
            //   field19(9a01) = 宝石 {uid,[{效果id,等级}...]}
            try
            {
                EnchIds.Clear();
                int k2 = r + 1; long skipCnt;
                ReadVarint(b, ref k2, e, out skipCnt);
                while (k2 < e)
                {
                    long tag; int p3 = k2;
                    if (!ReadVarint(b, ref p3, e, out tag)) break;
                    int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                    if (wt == 0)
                    {
                        long v;
                        if (!ReadVarint(b, ref p3, e, out v)) break;
                        if (fld == 5) LastDurable = (int)v;
                        else if (fld == 6) EnchIds.Add((int)v);
                        else if (fld == 16) LastPriceCnt = v;   // v0.18.0：售价数量
                        else if (fld == 13) LastState = (int)v;  // v0.19：货架状态（2 = 已售出）
                        k2 = p3;
                    }
                    else if (wt == 2)
                    {
                        long L3;
                        if (!ReadVarint(b, ref p3, e, out L3)) break;
                        int e3 = (int)Math.Min(p3 + L3, e);
                        if (fld == 19)
                        {
                            string gp = ParseGemPayload(b, p3, e3);
                            if (!string.IsNullOrEmpty(gp))
                            {
                                GemPayloads.Add(gp);
                                LastGems = string.Join(";", GemPayloads.ToArray());
                            }
                        }
                        else if (fld == 15 && e3 > p3 && e3 - p3 <= 64)
                        {
                            // v0.18.0：售价物品（default:diamond / default:big_diamond …）
                            string ps = Encoding.ASCII.GetString(b, p3, e3 - p3);
                            if (LooksLikePriceItem(b, k2, e))
                                LastPriceItem = ps;
                        }
                        k2 = e3;
                    }
                    else if (wt == 5) { k2 = p3 + 4; }
                    else if (wt == 1) { k2 = p3 + 8; }
                    else break;
                }
            }
            catch { Diag.Swallowed++; }
            // v3.91：在记录剩余部分里找精灵词条 0a len <CODE> 10 <suit> [18 x] [20 lvl]
            int scanEnd = Math.Min(n, e + 64);
            for (int k = Math.Max(r + 1, q + (int)L2 + 1); k < scanEnd - 6; k++)
            {
                if (b[k] != 0x0A) continue;
                int p2 = k + 1; long len2;
                if (!ReadVarint(b, ref p2, scanEnd, out len2) || len2 < 2 || len2 > 12) continue;
                int e2 = p2 + (int)len2;
                if (e2 + 3 > scanEnd) continue;
                bool ascii = true;
                for (int t = p2; t < e2; t++)
                    if (b[t] < 0x20 || b[t] > 0x7E) { ascii = false; break; }
                if (!ascii || b[e2] != 0x10) continue;
                int q2 = e2 + 1; long suit;
                if (!ReadVarint(b, ref q2, scanEnd, out suit)) continue;
                int rr = q2; int lv = 0;
                if (rr < scanEnd && b[rr] == 0x18) { int t = rr + 1; long f3; ReadVarint(b, ref t, scanEnd, out f3); rr = t; }
                if (rr < scanEnd && b[rr] == 0x20) { int t = rr + 1; long l2; ReadVarint(b, ref t, scanEnd, out l2); lv = (int)l2; rr = t; }
                elfCode = Encoding.ASCII.GetString(b, p2, (int)len2);
                elfSuit = (int)suit;
                elfLevel = lv;
                { int take = Math.Min(rr - k, 32); var tmp = new byte[take]; Array.Copy(b, k, tmp, 0, take); elfRaw = Hex(tmp, take); }
                break;
            }
            return true;
        }

        /// <summary>v0.10.12：解析 field19 —— 08 uid 12 04 08 id 10 lvl [12 04 08 id 10 lvl]…
        /// 返回 "uid|id:lvl,id:lvl" 形式，供后续映射名字</summary>
        static string ParseGemPayload(byte[] b, int start, int end)
        {
            try
            {
                long uid = 0;
                var eff = new List<string>();
                int i = start;
                while (i < end)
                {
                    byte t = b[i];
                    if (t == 0x08)
                    {
                        int p = i + 1; long v;
                        if (!ReadVarint(b, ref p, end, out v)) break;
                        uid = v; i = p;
                    }
                    else if (t == 0x12)
                    {
                        int p = i + 1; long L;
                        if (!ReadVarint(b, ref p, end, out L)) break;
                        int e2 = Math.Min(p + (int)L, end);
                        long id = 0, lvl = 0;
                        int q = p;
                        while (q < e2)
                        {
                            if (b[q] == 0x08) { int q2 = q + 1; long v; if (!ReadVarint(b, ref q2, e2, out v)) break; id = v; q = q2; }
                            else if (b[q] == 0x10) { int q2 = q + 1; long v; if (!ReadVarint(b, ref q2, e2, out v)) break; lvl = v; q = q2; }
                            else break;
                        }
                        if (id > 0) eff.Add(id + ":" + lvl);
                        i = e2;
                    }
                    else break;
                }
                if (eff.Count == 0) return "";
                return uid + "|" + string.Join(",", eff.ToArray());
            }
            catch { return ""; }
        }

        /// <summary>v0.10.11：诊断用 —— 把物品记录的原始字节写进 parse.log</summary>
        static void LogItemRaw(byte[] b, int start, int end, string id, int slot, long count)
        {
            if (!ParseItemRawLog) return;
            try
            {
                var sb2 = new StringBuilder();
                sb2.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(" ITEM slot=").Append(slot)
                   .Append(" id=").Append(id).Append(" cnt=").Append(count).Append(" hex=");
                for (int k = start; k < end && k < start + 200; k++) sb2.Append(b[k].ToString("x2"));
                sb2.AppendLine();
                lock (_plLock)
                {
                    File.AppendAllText(Path.Combine(Store.DataDir, "parse.log"), sb2.ToString(), new UTF8Encoding(false));
                }
            }
            catch { Diag.Swallowed++; }
        }

        /// <summary>v3.70：在流里收集坐标头与物品记录</summary>
        static void ScanStreamItems(StreamBuf sb, byte[] b, int from, int n)
        {
            int i = from;
            while (i < n - 6)
            {
                byte t = b[i];
                if (t == 0x08)
                {
                    int fx, fy, fz;
                    if (TryFlatPos(b, i, n, out fx, out fy, out fz))
                    {
                        // v0.11.2：诊断——记录容器头部的原始字节（用于区分真箱子和玩家背包）
                        if (ParseItemRawLog)
                        {
                            try
                            {
                                // v0.11.7：只记「像容器」的（坐标后紧跟的 field2 长度 > 64 字节），
                                // 否则日志会被地图地形数据淹没
                                int q2 = i;
                                long tv;
                                bool big = false;
                                for (int skip = 0; skip < 6; skip++)
                                {
                                    if (!ReadVarint(b, ref q2, n, out tv)) break;
                                    if (q2 >= n) break;
                                    byte tag = b[q2];
                                    q2++;
                                    if (tag == 0x12)
                                    {
                                        long L2;
                                        if (ReadVarint(b, ref q2, n, out L2) && L2 > 64) big = true;
                                        break;
                                    }
                                }
                                // v0.11.8：地图地形块的坐标都是三位数（538~546），直接跳过
                                // v0.12.0：解析容器类型 -> 08 x 10 y 18 z 12 len 0a len 08 type
                                int ctype = -1;
                                try
                                {
                                    int qq = i; long tv2;
                                    for (int sk = 0; sk < 3; sk++)
                                    {
                                        ReadVarint(b, ref qq, n, out tv2);   // tag
                                        ReadVarint(b, ref qq, n, out tv2);   // value (x/y/z)
                                    }
                                    ReadVarint(b, ref qq, n, out tv2);       // tag 0x12
                                    ReadVarint(b, ref qq, n, out tv2);       // container len
                                    ReadVarint(b, ref qq, n, out tv2);       // tag 0x0a
                                    ReadVarint(b, ref qq, n, out tv2);       // inner len
                                    ReadVarint(b, ref qq, n, out tv2);       // tag 0x08
                                    long v5; ReadVarint(b, ref qq, n, out v5);
                                    ctype = (int)v5;
                                    ContainerType = ctype;
                                }
                                catch { Diag.Swallowed++; }
                                if (big && Math.Abs(fx) > 1000)
                                {
                                    int hl = Math.Min(96, n - i);
                                    var hb = new StringBuilder();
                                    for (int k = i; k < i + hl; k++) hb.Append(b[k].ToString("x2"));
                                    lock (_plLock)
                                    {
                                        File.AppendAllText(Path.Combine(Store.DataDir, "parse.log"),
                                            DateTime.Now.ToString("HH:mm:ss.fff") + " CTX " + fx + "," + fy + "," + fz + " type=" + ctype +
                                            " hex=" + hb.ToString() + Environment.NewLine, new UTF8Encoding(false));
                                    }
                                }
                            }
                            catch { Diag.Swallowed++; }
                        }
                        if (sb.Items.Count >= 1 || sb.CurIsContainer) FlushStream(sb);   // 换箱子前先落上一个（v4.32：空箱也记）
                        CoordsSeen++;
                        try {
                            int z0 = i; // 记录坐标起点的后 16 字节，便于排查为什么不认容器
                            if (CoordSamples.Count < 30)
                                CoordSamples.Enqueue(fx + "," + fy + "," + fz + " => " + BitConverter.ToString(b, z0, Math.Min(16, n - z0)));
                        } catch { Diag.Swallowed++; }
                        sb.CurX = fx; sb.CurY = fy; sb.CurZ = fz; sb.CurHasPos = true;
                        // v4.32：容器报文 = 坐标后面紧跟 field2(0x12) 长度域；有它才是箱子（可能是 0 件）
                        // v4.35：原来最后多了一个 q++，跳过 0x12 本身，导致容器判定永远不成立
                        int q = i + 1; long tmp;
                        ReadVarint(b, ref q, n, out tmp); q++;   // 跳过 0x10
                        ReadVarint(b, ref q, n, out tmp); q++;   // 跳过 0x18
                        ReadVarint(b, ref q, n, out tmp);        // 读完 z，q 正好指向 z 后面的字节
                        if (q < n && b[q] == 0x12 && q + 1 < n && Math.Abs(fy) <= 400 && fx > 0 && fx < 20000 && fz > 0 && fz < 20000)
                        {
                            long plen; int q2 = q + 1;
                            // 2026-11-26 回退到 11 月中旬（60MB 版）判据：容器 = 12 <len> 后面跟 inner payload，
                            // 且 payload 首字节是 0a（旧客户端）/ 2c（8.10 客户端）；不再据此跨帧等待。
                            // plen == 0 仍算容器（空储物箱也要登记）。
                            if (ReadVarint(b, ref q2, n, out plen) && plen <= 200000
                                && (plen == 0 || (plen >= 4 && q2 < n && (b[q2] == 0x0A || b[q2] == 0x2C))))
                            {
                                sb.CurIsContainer = true; ContainerFlags++;
                                // v0.23.05 保留：锁定容器头坐标，后续帧的坐标不再覆盖
                                sb.ContainerX = fx; sb.ContainerY = fy; sb.ContainerZ = fz;
                                sb.HasContainerPos = true;
                                // v0.23.02 保留：payload = 0a <len> 08 <type>…，把类型记进流缓冲，
                                // 用来判定 30 格储物箱 / 150 格海盗箱
                                if (plen > 0)
                                {
                                    try
                                    {
                                        int r = q2 + 1; long innerLen;
                                        if (ReadVarint(b, ref r, n, out innerLen) && r < n && b[r] == 0x08)
                                        {
                                            r++;
                                            long tv;
                                            if (ReadVarint(b, ref r, n, out tv)) sb.CurType = (int)tv;
                                        }
                                    }
                                    catch { Diag.Swallowed++; }
                                }
                            }
                        }
                        int p = i + 1; long v;
                        ReadVarint(b, ref p, n, out v); p++;
                        ReadVarint(b, ref p, n, out v); p++;
                        ReadVarint(b, ref p, n, out v);
                        i = Math.Min(n, p);
                        continue;
                    }
                }
                else if (t == 0x7A)
                {
                    // v4.30：杂货架的商品记录带 field15 价格物品（7a <len> "default:diamond"），普通箱子没有
                    if (LooksLikePriceItem(b, i, n)) sb.IsShelf = true;
                }
                else if (t == 0x12)
                {
                    int end, slot; string id; long cnt;
                    string ecode, eraw; int esuit, elvl;
                    if (ParseOneItem(b, i, n, out end, out slot, out id, out cnt,
                                     out ecode, out esuit, out elvl, out eraw))
                    {
                        // v4.31：价格字段在物品记录**内部**，外层循环看不到 0x7A，
                        // 所以要在 [i, end) 这段记录里找
                        if (!sb.IsShelf && HasPriceField(b, i, end)) sb.IsShelf = true;
                        sb.Items[slot] = new[] { id, cnt.ToString() };
                        // v0.18.0：货架商品连同售价一起收（同一格被后一帧覆盖时以最新为准）
                        if (sb.IsShelf)
                            sb.ShelfItems[slot] = new ShelfRaw
                            {
                                id = id,
                                cnt = cnt,
                                priceItem = LastPriceItem ?? "",
                                priceCnt = LastPriceCnt,
                                state = LastState
                            };
                        if (LastDurable > 0) sb.Dur[slot] = LastDurable;
                        if (!string.IsNullOrEmpty(LastGems)) sb.Gems[slot] = LastGems;
                        if (EnchIds.Count > 0) sb.Ench[slot] = string.Join(",", EnchIds.Select(x => x.ToString()).ToArray());
                        try { LogItemRaw(b, i, end, id, slot, cnt); } catch { Diag.Swallowed++; }
                        if (ecode != null) sb.Elf[slot] = ecode + "|" + esuit + "|" + elvl + "|" + eraw;
                        sb.LastItemAt = DateTime.Now;
                        i = end;
                        continue;
                    }
                }
                i++;
            }
        }

        /// <summary>v3.70：流空闲就把累积的物品落成一个箱子</summary>
        static void FlushStreamIfIdle(StreamBuf sb, bool force)
        {
            // 不再等跨帧收全、也不再要求空槽记录。
            if (sb.Items.Count < 1 && !sb.CurIsContainer) return;   // 空箱子（0 件）也要记
            if (!force && (DateTime.Now - sb.LastItemAt).TotalMilliseconds < 120) return;
            FlushStream(sb);
        }

        static void FlushStream(StreamBuf sb)
        {
            if (sb.Items.Count < 1 && !sb.CurIsContainer) { sb.Items.Clear(); return; }
            var snapshot = new Dictionary<int, string[]>();
            foreach (var kv in sb.Items) snapshot[kv.Key] = kv.Value;
            // v0.23.05：容器头坐标优先；没有容器头才用最近坐标
            bool hasContainerPos = sb.HasContainerPos;
            int px = hasContainerPos ? sb.ContainerX : sb.CurX;
            int py = hasContainerPos ? sb.ContainerY : sb.CurY;
            int pz = hasContainerPos ? sb.ContainerZ : sb.CurZ;
            bool hp = hasContainerPos || sb.CurHasPos;
            sb.HasContainerPos = false;
            var elfSnap = new Dictionary<int, string>(sb.Elf);
            var durSnap = new Dictionary<int, int>(sb.Dur);          // v0.10.12
            var gemSnap = new Dictionary<int, string>(sb.Gems);
            var enchSnap = new Dictionary<int, string>(sb.Ench);      // v0.10.13
            sb.Dur.Clear(); sb.Gems.Clear(); sb.Ench.Clear();
            bool isShelf = sb.IsShelf;              // v4.30
            int ctype = sb.CurType;                 // v0.23.02：容器类型（30/150 格）
            sb.MaxSlot = -1;
            sb.IsShelf = false;
            sb.CurIsContainer = false;              // v4.32
            sb.FullFrame = false;
            sb.CurType = 0;                         // v0.23.02：本次容器的类型用掉即清
            sb.Items.Clear();
            sb.Elf.Clear();
            // v0.18.0：货架不再丢弃 —— 单独记进 shelves.json（含商品与售价），不进箱子列表
            if (isShelf)
            {
                var shelfSnap = new Dictionary<int, ShelfRaw>(sb.ShelfItems);
                sb.ShelfItems.Clear();
                if (hp) { try { EmitShelf(px, py, pz, shelfSnap, durSnap, gemSnap, enchSnap); } catch { Diag.Swallowed++; } }
                return;
            }
            sb.ShelfItems.Clear();
            // 2026-11-26：箱子统一由报文级解析（0x0234 整块）落库，旧的字节流扫描只剩货架这一路，
            // 否则两条路径会各写一份，出现「条数忽多忽少 / 又变回并集」。
            if (ChestViaMessages) return;
            // v0.21.8：没有坐标的容器基本就是玩家面板/背包（箱子一定带坐标）。
            if (!hp)
            {
                // v0.23.10：背包功能已移除——无坐标容器只留诊断样本，不再写背包
                try { RememberContainer(snapshot, durSnap, 0, false, "-", "noCoord"); } catch { Diag.Swallowed++; }
                return;
            }
            if (snapshot.Count == 0) EmptyEmitted++;   // v4.34
            try { EmitLegacyContainer(snapshot, px, py, pz, true, elfSnap, isShelf, durSnap, gemSnap, enchSnap, ctype); } catch { Diag.Swallowed++; }
        }

        static Dictionary<int, string[]> ParseItems(byte[] b, int start, int n)
        {
            var res = new Dictionary<int, string[]>();
            int i = start;
            while (i < n - 8)
            {
                if (b[i] != 0x12) { i++; continue; }
                int p = i + 1;
                long L;
                if (!ReadVarint(b, ref p, n, out L) || L < 8 || p + L > n) { i++; continue; }
                int end = p + (int)L;
                if (b[p] != 0x08) { i++; continue; }
                int q = p + 1;
                long slot;
                if (!ReadVarint(b, ref q, end, out slot)) { i++; continue; }
                if (q >= end || b[q] != 0x12) { i++; continue; }
                q++;
                long L2;
                if (!ReadVarint(b, ref q, end, out L2) || q + L2 > end) { i++; continue; }
                string sid = Encoding.ASCII.GetString(b, q, (int)L2);
                if (!ItemRx.IsMatch(sid)) { i++; continue; }
                int r = q + (int)L2;
                if (r >= end || b[r] != 0x18) { i++; continue; }
                int rr = r + 1;
                long cnt;
                if (!ReadVarint(b, ref rr, end, out cnt)) { i++; continue; }
                res[(int)slot] = new[] { sid, cnt.ToString() };
                i = end;
            }
            return res;
        }

    }
}
