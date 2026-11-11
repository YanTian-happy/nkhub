using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NkHub
{
    /// <summary>
    /// v3.56：极简 SQLite 只读解析器（不依赖 System.Data.SQLite.dll）。
    /// 只做三件事：读 sqlite_master、按 rootpage 遍历表 b-tree、解出每行的列值。
    /// 支持：UTF-8、INTEGER/REAL/TEXT/NULL、溢出页、WAL 已合并的库。
    /// 不支持：加密库、UTF-16 文本、损坏文件修复。
    /// </summary>
    public class MiniSqlite
    {
        public class Row
        {
            public List<object> Values = new List<object>();
            public object this[int i] { get { return i >= 0 && i < Values.Count ? Values[i] : null; } }
            public string Str(int i)
            {
                var v = this[i];
                return v == null || v is DBNull ? "" : Convert.ToString(v);
            }
            public int Int(int i)
            {
                var v = this[i];
                if (v == null) return 0;
                int x; int.TryParse(Convert.ToString(v), out x); return x;
            }
            public double Dbl(int i)
            {
                var v = this[i];
                if (v == null) return 0;
                double x; double.TryParse(Convert.ToString(v), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out x);
                return x;
            }
        }

        public class Table
        {
            public string Name;
            public long RootPage;
            public List<string> Columns = new List<string>();
            public List<Row> Rows = new List<Row>();
        }

        readonly byte[] _db;
        int _pageSize = 4096;
        int _usableSize;

        public MiniSqlite(string path)
        {
            // v3.56：仓库管理中枢会独占打开这个库，所以用共享读打开（FileShare.ReadWrite）
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var ms = new MemoryStream();
                fs.CopyTo(ms);
                _db = ms.ToArray();
            }
            if (_db.Length < 100) throw new Exception("不是 SQLite 文件");
            if (Encoding.ASCII.GetString(_db, 0, 15) != "SQLite format 3")
                throw new Exception("不是 SQLite 文件");
            _pageSize = (_db[16] << 8) | _db[17];
            if (_pageSize == 1) _pageSize = 65536;
            _usableSize = _pageSize - _db[20];
        }

        long PageOffset(long pageNo) { return (long)(pageNo - 1) * _pageSize; }

        int U16(long off) { return (_db[off] << 8) | _db[off + 1]; }
        int U32s(long off) { return (_db[off] << 24) | (_db[off + 1] << 16) | (_db[off + 2] << 8) | _db[off + 3]; }

        /// <summary>读 varint，返回字节数</summary>
        int Varint(long off, out long val)
        {
            val = 0;
            int i = 0;
            for (; i < 9; i++)
            {
                byte b = _db[off + i];
                if (i == 8) { val = (val << 8) | b; return 9; }
                val = (val << 7) | (long)(b & 0x7F);
                if ((b & 0x80) == 0) return i + 1;
            }
            return i;
        }

        /// <summary>读 sqlite_master，返回表清单</summary>
        public List<Table> ReadMaster()
        {
            var tables = new List<Table>();
            // sqlite_master 固定在 100 字节文件头之后，是它自己的 b-tree 根。
            // 注意：page 1 通常带 100 字节文件头，但本库 page1 直接用 100 偏移即可，
            // WalkBtree 内部不再叠加页头。
            var rows = WalkMaster();
            foreach (var r in rows)
            {
                string type = r.Str(0), name = r.Str(1), sql = r.Str(4);
                if (type != "table") continue;
                long root = r.Values.Count > 3 ? Convert.ToInt64(r.Values[3]) : 0;
                var t = new Table { Name = name, RootPage = root };
                if (!string.IsNullOrEmpty(sql))
                {
                    int a = sql.IndexOf('(');
                    int b = sql.LastIndexOf(')');
                    if (a > 0 && b > a)
                    {
                        foreach (var part in sql.Substring(a + 1, b - a - 1).Split(','))
                        {
                            string p = part.Trim();
                            if (p.Length == 0) continue;
                            string upper = p.ToUpperInvariant();
                            if (upper.StartsWith("PRIMARY") || upper.StartsWith("FOREIGN") ||
                                upper.StartsWith("UNIQUE") || upper.StartsWith("CHECK") ||
                                upper.StartsWith("CONSTRAINT")) continue;
                            string col = p.Split(' ')[0].Trim('"', '[', ']', '`');
                            t.Columns.Add(col);
                        }
                    }
                }
                tables.Add(t);
            }
            return tables;
        }

        /// <summary>遍历一张表的全部行</summary>
        public List<Row> WalkTable(int rootPage)
        {
            return WalkBtree(rootPage);
        }

        /// <summary>按页号遍历 b-tree（page 1 特殊：页头在偏移 100）</summary>
        List<Row> WalkBtree(long pageNo)
        {
            var rows = new List<Row>();
            WalkPage(pageNo, rows, 0);
            return rows;
        }

        /// <summary>遍历 sqlite_master（根页 1）</summary>
        List<Row> WalkMaster()
        {
            var rows = new List<Row>();
            WalkPage(1, rows, 0);
            return rows;
        }

        void WalkPage(long pageNo, List<Row> rows, int depth)
        {
            if (pageNo <= 0 || depth > 40) return;
            long baseOff = PageOffset(pageNo);
            if (baseOff + 100 > _db.Length) return;
            // page 1 的 b-tree 页头从文件偏移 100 开始
            long hdrOff = baseOff + (pageNo == 1 ? 100 : 0);
            if (hdrOff + 12 > _db.Length) return;
            byte hdrType = _db[hdrOff];
            int cellCount = U16(hdrOff + 3);
            long ptrStart = hdrOff + (hdrType == 2 ? 12 : 8);

            if (hdrType == 13)   // leaf table
            {
                for (int i = 0; i < cellCount; i++)
                {
                    int ptr = U16(ptrStart + i * 2);
                    long cell = baseOff + ptr;
                    long payloadLen; int n1 = Varint(cell, out payloadLen);
                    long rowid; int n2 = Varint(cell + n1, out rowid);
                    var row = ReadPayload(cell + n1 + n2, (int)payloadLen);
                    if (row != null) rows.Add(row);
                }
            }
            else if (hdrType == 5)   // interior table
            {
                for (int i = 0; i < cellCount; i++)
                {
                    int ptr = U16(ptrStart + i * 2);
                    long cell = baseOff + ptr;
                    int childPage = U32s(cell);
                    WalkPage(childPage, rows, depth + 1);
                }
                int rightPtr = U32s(hdrOff + 8);
                WalkPage(rightPtr, rows, depth + 1);
            }
        }

        /// <summary>读一行记录的 payload（含溢出页续接）</summary>
        Row ReadPayload(long off, int len)
        {
            var buf = new byte[len];
            int copied = 0;
            // 内联部分大小
            int u = _usableSize;
            int maxLocal = u - 35;
            int local;
            if (len <= maxLocal) local = len;
            else
            {
                int minLocal = ((u - 12) * 32 / 255) - 23;
                int k = minLocal + ((len - minLocal) % (u - 4));
                local = (k <= maxLocal) ? k : minLocal;
            }
            if (local > len) local = len;
            Array.Copy(_db, off, buf, 0, local);
            copied = local;

            if (copied < len)
            {
                // 溢出页链
                long nextOff = off + local;
                int nextPage = U32s(nextOff);
                int guard = 0;
                while (copied < len && nextPage > 0 && guard++ < 10000)
                {
                    long pb = PageOffset(nextPage);
                    nextPage = U32s(pb);
                    int chunk = Math.Min(_usableSize - 4, len - copied);
                    Array.Copy(_db, pb + 4, buf, copied, chunk);
                    copied += chunk;
                }
            }
            return DecodeRecord(buf);
        }

        Row DecodeRecord(byte[] b)
        {
            var row = new Row();
            int p = 0;
            long hdrLen; int n = VarintB(b, p, out hdrLen); p += n;
            int hdrStart = p;
            int hdrEnd = (int)hdrLen;
            var types = new List<long>();
            while (p < hdrEnd)
            {
                long t; int m = VarintB(b, p, out t); p += m;
                types.Add(t);
            }
            int body = hdrEnd;
            foreach (var t in types)
            {
                if (t == 0) { row.Values.Add(null); continue; }            // NULL
                if (t >= 1 && t <= 6)                                      // int
                {
                    int size = (t == 1) ? 1 : (t == 2) ? 2 : (t == 3) ? 3 : (t == 4) ? 4 : (t == 5) ? 6 : 8;
                    long v = 0;
                    for (int i = 0; i < size; i++) v = (v << 8) | b[body + i];
                    if (size < 8 && (v & (1L << (size * 8 - 1))) != 0)    // sign extend
                        v -= (1L << (size * 8));
                    row.Values.Add(v);
                    body += size;
                }
                else if (t == 7)                                           // float
                {
                    long bits = 0;
                    for (int i = 0; i < 8; i++) bits = (bits << 8) | b[body + i];
                    row.Values.Add(BitConverter.ToDouble(BitConverter.GetBytes(bits), 0));
                    body += 8;
                }
                else if (t == 8) { row.Values.Add(0L); }
                else if (t == 9) { row.Values.Add(1L); }
                else                                               // text / blob
                {
                    int size = (int)((t - 12) / 2);
                    string s = Encoding.UTF8.GetString(b, body, size);
                    row.Values.Add(s);
                    body += size;
                }
            }
            return row;
        }

        int VarintB(byte[] b, int p, out long val)
        {
            val = 0;
            int i = 0;
            for (; i < 9; i++)
            {
                byte c = b[p + i];
                if (i == 8) { val = (val << 8) | c; return 9; }
                val = (val << 7) | (long)(c & 0x7F);
                if ((c & 0x80) == 0) return i + 1;
            }
            return i;
        }
    }
}
