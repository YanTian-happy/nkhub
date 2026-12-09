// NkHub · 报文级箱子识别（msgid 0x0234，field2 整块解析）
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
        static bool SkipField(byte[] b, ref int p, int e, int wt)
        {
            if (wt == 0) { long v; return ReadVarint(b, ref p, e, out v); }
            if (wt == 1) { p += 8; return p <= e; }
            if (wt == 5) { p += 4; return p <= e; }
            return false;
        }

        /// <summary>从流里切报文，只处理 0x0234 容器（91 A7）</summary>
        static void ScanContainerMessages(StreamBuf sb, byte[] b, int total)
        {
            int i = Math.Max(0, sb.MsgScan);
            while (i + 6 <= total)
            {
                // 报文头 = [len_lo ^0xA5][len_hi ^0xA5][91][A7]，所以 91 在 i+2、报文起点就是 i
                if (b[i + 2] != 0x91 || b[i + 3] != 0xA7) { i++; continue; }
                int msgStart = i;
                int len = ((b[msgStart] ^ 0xA5) << 8) | (b[msgStart + 1] ^ 0xA5);
                // 2026-12-09：150 格箱装满装备/宝石时一条报文可能超过 30KB（旧上限会整条跳过）；
                // 两字节长度域最大 65535，提高到 65000 仍保留 f1=坐标/f2=容器块 的结构校验。
                if (len < 20 || len > 65000) { if (len > 65000) MsgTooLarge++; i++; continue; }
                // body 必须是 f1 (0x0A) 坐标子消息，否则是数据里凑巧出现的 91 A7
                if (msgStart + 5 > total || b[msgStart + 4] != 0x0A) { i++; continue; }
                if (msgStart + len > total)
                {
                    // 丢过段、这条报文起点在缺口之前 → 永远补不齐，直接跳过
                    if (sb.GapAt >= 0 && msgStart < sb.GapAt)
                    {
                        MsgStallSkips++;
                        i++;
                        sb.MsgScan = i;
                        continue;
                    }
                    sb.MsgScan = msgStart; MsgWaiting++;   // 报文未收齐，等后续 TCP 段
                    // 2026-11-27：等的同时先把「已经完整到达的槽位」并进去。
                    // 150 格箱尾段可能永久丢失（实测 4419 字节差 183），没有这条兜底箱子永远空白；
                    // 用并集写库（不等完整快照），同一箱后续帧补齐 / 收齐后再整块覆盖。
                    // 2026-12-09：抽成 TryEmitPartialTail，TCP 缺口补不上强制跳过时也走这一份兜底。
                    try { TryEmitPartialTail(sb, b, total, msgStart); }
                    catch { Diag.Swallowed++; }
                    return;
                }
                bool ok = false;
                try { ok = ParseContainerMessage(sb, b, msgStart + 4, msgStart + len); }
                catch { ok = false; }
                if (!ok) MsgParseFail++;
                i = ok ? (msgStart + len) : (i + 1);
                sb.MsgScan = i;
            }
            sb.MsgScan = Math.Min(i, total);
            // 2026-11-27 兜底看门狗：扫描位置落后缓冲区超过 60KB 说明卡在一条永远补不齐的报文上
            // （实测 150 格箱差 183 字节，整条流从此不再解析）。直接跳到队尾，后面的报文照常解析。
            if (total - sb.MsgScan > 60000)
            {
                sb.MsgScan = total;
                MsgStallSkips++;
            }
        }

        /// <summary>
        /// 2026-12-09：把「缓冲区末尾这条没收齐的容器报文」已经完整到达的槽位先并集落库。
        /// msgStart 已知时直接用它；不知道时从 sb.MsgScan 往后找第一个长度超出缓冲区的 0x0234 头。
        /// 返回是否真的解析并落库（PartialSig 相同 = 这版字节已经并过，不重复落）。
        /// </summary>
        static bool TryEmitPartialTail(StreamBuf sb, byte[] b, int total, int msgStart = -1)
        {
            if (b == null || total <= 6) return false;
            if (msgStart < 0)
            {
                int i = Math.Max(0, sb.MsgScan);
                while (i + 6 <= total)
                {
                    if (b[i + 2] == 0x91 && b[i + 3] == 0xA7 && b[i + 4] == 0x0A)
                    {
                        int len = ((b[i] ^ 0xA5) << 8) | (b[i + 1] ^ 0xA5);
                        if (len >= 20 && len <= 65000 && i + len > total) { msgStart = i; break; }
                    }
                    i++;
                }
                if (msgStart < 0) return false;
            }
            int sig = total * 31 + msgStart;
            if (sig == sb.PartialSig) return false;
            sb.PartialSig = sig;
            return ParseContainerMessageEx(sb, b, msgStart + 4, total, true);
        }

        /// <summary>解析一条 0x0234 容器报文 body；成功返回 true 并落库</summary>
        static bool ParseContainerMessage(StreamBuf sb, byte[] b, int s, int e)
        {
            return ParseContainerMessageEx(sb, b, s, e, false);
        }

        /// <summary>解析一条 0x0234 容器报文 body。
        /// partial=true 时允许报文没收齐：已经完整的槽位先收下，按「并集」落库（不覆盖旧数据），
        /// 等整条收齐后再用完整快照覆盖。实测 150 格箱尾段可能永久丢失，没有这条兜底就整箱空白。</summary>
        static bool ParseContainerMessageEx(StreamBuf sb, byte[] b, int s, int e, bool partial)
        {
            int cx = 0, cy = 0, cz = 0;
            bool hasCoord = false, hasPayload = false;
            int ctype = 0;
            var slots = new Dictionary<int, string[]>();
            var dur = new Dictionary<int, int>();
            var gems = new Dictionary<int, string>();
            var ench = new Dictionary<int, string>();
            var elf = new Dictionary<int, string>();

            int p = s;
            while (p < e)
            {
                long tag;
                if (!ReadVarint(b, ref p, e, out tag)) break;
                int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                if (fld <= 0) break;
                if (wt != 2) { if (!SkipField(b, ref p, e, wt)) break; continue; }
                long L;
                if (!ReadVarint(b, ref p, e, out L)) break;
                if (L < 0 || p + L > e)
                {
                    if (!partial) break;
                    L = e - p;              // 截断：只解析已经到齐的部分
                }
                int vs = p, ve = p + (int)L;
                p = ve;
                if (fld == 1) hasCoord = ReadCoordMessage(b, vs, ve, out cx, out cy, out cz);
                else if (fld == 2)
                {
                    hasPayload = true;
                    ParseContainerPayload(b, vs, ve, slots, dur, gems, ench, elf, ref ctype, partial);
                }
            }
            if (!hasCoord || !hasPayload) return false;
            sb.CurX = cx; sb.CurY = cy; sb.CurZ = cz; sb.CurHasPos = true;   // 诊断/兼容
            sb.CurType = ctype;
            if (partial)
            {
                if (slots.Count == 0) return false;
                MsgContainers++;
                MsgSlotTotal += slots.Count;
                try { EmitChestSnapshot(slots, cx, cy, cz, elf, dur, gems, ench, ctype, true); }
                catch { return false; }
                return true;
            }
            MsgContainers++;
            MsgSlotTotal += slots.Count;
            try { EmitChestSnapshot(slots, cx, cy, cz, elf, dur, gems, ench, ctype); }
            catch { return false; }
            return true;
        }

        static bool ReadCoordMessage(byte[] b, int s, int e, out int cx, out int cy, out int cz)
        {
            cx = cy = cz = 0;
            bool hx = false, hy = false, hz = false;
            int p = s;
            while (p < e)
            {
                long tag;
                if (!ReadVarint(b, ref p, e, out tag)) return false;
                int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                if (wt != 0) { if (!SkipField(b, ref p, e, wt)) return false; continue; }
                long v;
                if (!ReadVarint(b, ref p, e, out v)) return false;
                if (fld == 1) { cx = (int)v; hx = true; }
                else if (fld == 2) { cy = (int)v; hy = true; }
                else if (fld == 3) { cz = (int)v; hz = true; }
            }
            return hx && hy && hz && PlausibleCoord(cx, cy, cz);
        }

        /// <summary>容器 payload：f1 = 内容子消息（f1=容量类型，f2×N=槽位记录）</summary>
        static void ParseContainerPayload(byte[] b, int s, int e,
            Dictionary<int, string[]> slots, Dictionary<int, int> dur,
            Dictionary<int, string> gems, Dictionary<int, string> ench,
            Dictionary<int, string> elf, ref int ctype, bool partial = false)
        {
            int p = s;
            while (p < e)
            {
                long tag;
                if (!ReadVarint(b, ref p, e, out tag)) return;
                int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                if (wt != 2) { if (!SkipField(b, ref p, e, wt)) return; continue; }
                long L;
                if (!ReadVarint(b, ref p, e, out L)) return;
                if (L < 0 || p + L > e) { if (!partial) return; L = e - p; }
                int vs = p, ve = p + (int)L;
                p = ve;
                if (fld == 1) ParseContainerContent(b, vs, ve, slots, dur, gems, ench, elf, ref ctype, partial);
            }
        }

        /// <summary>容器内容：f1=容量类型(28/7/8)，f2×N=槽位记录</summary>
        static void ParseContainerContent(byte[] b, int s, int e,
            Dictionary<int, string[]> slots, Dictionary<int, int> dur,
            Dictionary<int, string> gems, Dictionary<int, string> ench,
            Dictionary<int, string> elf, ref int ctype, bool partial = false)
        {
            int p = s;
            while (p < e)
            {
                long tag;
                if (!ReadVarint(b, ref p, e, out tag)) return;
                int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                if (wt == 0)
                {
                    long v;
                    if (!ReadVarint(b, ref p, e, out v)) return;
                    if (fld == 1) ctype = (int)v;
                    continue;
                }
                if (wt != 2) { if (!SkipField(b, ref p, e, wt)) return; continue; }
                long L;
                if (!ReadVarint(b, ref p, e, out L)) return;
                if (L < 0 || p + L > e) { if (!partial) return; L = e - p; }
                int vs = p, ve = p + (int)L;
                p = ve;
                if (fld == 2) ParseSlotRecord(b, vs, ve, slots, dur, gems, ench, elf);
            }
        }

        /// <summary>槽位记录（实报文结构）：f1=slot，f2=itemId 字符串，f3=数量，f5=耐久，
        /// f6=词条id，f19=宝石；空槽位 f2 长度为 0（12 00）。</summary>
        static void ParseSlotRecord(byte[] b, int s, int e,
            Dictionary<int, string[]> slots, Dictionary<int, int> dur,
            Dictionary<int, string> gems, Dictionary<int, string> ench,
            Dictionary<int, string> elf)
        {
            int slot = -1;
            long cnt = 0;
            int durable = 0;
            string iid = null, gemPayload = "";
            var enchIds = new List<int>();
            int p = s;
            while (p < e)
            {
                long tag;
                if (!ReadVarint(b, ref p, e, out tag)) break;
                int fld = (int)(tag >> 3), wt = (int)(tag & 7);
                if (wt == 0)
                {
                    long v;
                    if (!ReadVarint(b, ref p, e, out v)) break;
                    if (fld == 1) slot = (int)v;
                    else if (fld == 3) cnt = v;
                    else if (fld == 5) durable = (int)v;
                    else if (fld == 6) enchIds.Add((int)v);
                    continue;
                }
                if (wt != 2) { if (!SkipField(b, ref p, e, wt)) break; continue; }
                long L;
                if (!ReadVarint(b, ref p, e, out L)) break;
                if (L < 0 || p + L > e) break;
                int vs = p, ve = p + (int)L;
                p = ve;
                if (ve <= vs) continue;                 // 空槽位（12 00）
                if (fld == 2)
                {
                    // 物品 id 就直接是这一段的 ASCII，不再套子消息
                    if (iid == null)
                    {
                        var sid = Encoding.ASCII.GetString(b, vs, ve - vs);
                        if (ItemRx.IsMatch(sid)) iid = sid;
                    }
                }
                else if (fld == 19)
                {
                    try { gemPayload = ParseGemPayload(b, vs, ve) ?? ""; } catch { Diag.Swallowed++; }
                }
            }
            if (slot < 0 || iid == null) return;
            slots[slot] = new[] { iid, cnt.ToString() };
            if (durable > 0) dur[slot] = durable;
            if (!string.IsNullOrEmpty(gemPayload)) gems[slot] = gemPayload;
            if (enchIds.Count > 0) ench[slot] = string.Join(",", enchIds.Select(x => x.ToString()).ToArray());
            string elfStr = ScanElfInItem(b, s, e);
            if (elfStr != null) elf[slot] = elfStr;
        }

        /// <summary>物品子消息里找精灵词条 0a len CODE 10 suit [18 x] [20 lvl]</summary>
        static string ScanElfInItem(byte[] b, int s, int e)
        {
            int end = Math.Min(e, s + 96);
            for (int k = s; k < end - 6; k++)
            {
                if (b[k] != 0x0A) continue;
                int p2 = k + 1; long len2;
                if (!ReadVarint(b, ref p2, end, out len2) || len2 < 2 || len2 > 12) continue;
                int e2 = p2 + (int)len2;
                if (e2 + 3 > end) continue;
                bool ascii = true;
                for (int t = p2; t < e2; t++)
                    if (b[t] < 0x20 || b[t] > 0x7E) { ascii = false; break; }
                if (!ascii || b[e2] != 0x10) continue;
                int q2 = e2 + 1; long suit;
                if (!ReadVarint(b, ref q2, end, out suit)) continue;
                int rr = q2; int lv = 0;
                if (rr < end && b[rr] == 0x18) { int t = rr + 1; long f3; ReadVarint(b, ref t, end, out f3); rr = t; }
                if (rr < end && b[rr] == 0x20) { int t = rr + 1; long l2; ReadVarint(b, ref t, end, out l2); lv = (int)l2; rr = t; }
                string code = Encoding.ASCII.GetString(b, p2, (int)len2);
                int take = Math.Min(rr - k, 32);
                var tmp = new byte[take];
                Array.Copy(b, k, tmp, 0, take);
                return code + "|" + suit + "|" + lv + "|" + Hex(tmp, take);
            }
            return null;
        }

    }
}
