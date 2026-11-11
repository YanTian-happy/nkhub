import re, glob, os, sqlite3, collections

def varint(b, i):
    shift=0; val=0
    while i < len(b):
        c=b[i]; i+=1
        val |= (c & 0x7F) << shift
        if not (c & 0x80): return val, i
        shift += 7
        if shift > 63: return None, i
    return None, i
def signed64(v): return v - (1<<64) if v >= (1<<63) else v

def parse_dump(path):
    frames=[]; cur=None
    for line in open(path, encoding="utf-8", errors="replace"):
        line=line.rstrip("\n")
        m=re.match(r"^(\d\d:\d\d:\d\d\.\d{3}) (S>C|C>S) (.+?) len=(\d+) hits=(\d+)$", line)
        if m:
            cur={"t":m.group(1),"dir":m.group(2),"ep":m.group(3),"len":int(m.group(4)),"full":None}
            frames.append(cur); continue
        if cur is None: continue
        if line.startswith("  FULL "):
            try: cur["full"]=bytes.fromhex(line[7:].strip())
            except Exception: pass
    return frames

def parse_items(buf):
    items=[]; i=0; n=len(buf)
    while i < n-8:
        if buf[i]!=0x12: i+=1; continue
        L,j=varint(buf,i+1)
        if L is None or L<8 or j+L>n: i+=1; continue
        end=j+L
        if buf[j]!=0x08: i+=1; continue
        slot,p=varint(buf,j+1)
        if slot is None or p>=end or buf[p]!=0x12: i+=1; continue
        L2,q=varint(buf,p+1)
        if L2 is None or q+L2>end: i+=1; continue
        try: s=buf[q:q+L2].decode("ascii")
        except Exception: i+=1; continue
        if not s.startswith("default:"): i+=1; continue
        r=q+L2
        if r>=end or buf[r]!=0x18: i+=1; continue
        cnt,t=varint(buf,r+1)
        if cnt is None or t>end: i+=1; continue
        items.append((slot,s,cnt)); i=end
    return items

def find_coords(buf):
    out=[]
    for i in range(len(buf)-12):
        if buf[i]!=0x08: continue
        cx,j=varint(buf,i+1)
        if cx is None or not (8000<=cx<=9500): continue
        if j>=len(buf) or buf[j]!=0x10: continue
        cy,k=varint(buf,j+1)
        if cy is None: continue
        cy=signed64(cy)
        if not (-40<=cy<=40): continue
        if k>=len(buf) or buf[k]!=0x18: continue
        cz,l=varint(buf,k+1)
        if cz is None or not (4500<=cz<=5800): continue
        out.append((cx,cy,cz))
    return out

dump = sorted(glob.glob(r"F:\奶块中枢\build\dump\capture_*.log"), key=os.path.getmtime)[-1]
frames = parse_dump(dump)
cand = [f for f in frames if f["full"] and find_coords(f["full"])]

print("含坐标的帧:", len(cand))
slots = {}
for f in cand:
    for (slot, iid, cnt) in parse_items(f["full"]):
        slots[slot] = (iid, cnt)     # 后出现的覆盖前面的
print("抓包还原槽位数:", len(slots))
print("还原物品总量  :", sum(c for _, c in slots.values()))
print()
print("=== 抓包还原内容（前 20 槽）===")
for s in sorted(slots)[:20]:
    iid, cnt = slots[s]
    print(f"  槽 {s:3}  {iid:42} x{cnt}")

# 对比 warehouse.db
db = r"C:\Users\Administrator\Downloads\data\warehouse.db"
if os.path.exists(db):
    con = sqlite3.connect(f"file:{db}?mode=ro", uri=True); con.row_factory = sqlite3.Row
    cur = con.cursor()
    row = cur.execute("SELECT * FROM chests WHERE cx=8681 AND cy=-4 AND cz=5191").fetchone()
    print()
    print("=== warehouse.db 中的同一箱子 ===")
    if row:
        print(f"  标签: {row['label']}  格数 {row['slot_count']}  物品种类 {row['item_entries']}")
        dbi = cur.execute("SELECT slot,name,count,item_id FROM chest_items WHERE cx=8681 AND cy=-4 AND cz=5191 ORDER BY slot").fetchall()
        print(f"  db 记录 {len(dbi)} 条")
        print("  --- 前 20 槽 ---")
        for r in dbi[:20]:
            print(f"  槽 {r['slot']:3}  {r['item_id']:42} x{r['count']}")
        # 对比
        same=diff=0; missing=[]
        for r in dbi:
            if r["slot"] in slots:
                iid, cnt = slots[r["slot"]]
                if iid == r["item_id"] and cnt == r["count"]: same += 1
                else: diff += 1
            else: missing.append(r["slot"])
        print()
        print(f"=== 对账结果 ===")
        print(f"  完全一致: {same}")
        print(f"  不一致  : {diff}")
        print(f"  抓包缺失: {len(missing)} 个槽 {missing[:10]}")
    else:
        print("  db 里没有这个箱子（可能未被仓库工具扫描过）")
    con.close()
else:
    print("warehouse.db 不存在")
