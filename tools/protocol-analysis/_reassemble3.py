import re, glob, os, sqlite3, collections

ITEM_RE = re.compile(rb'^[a-z][a-z0-9_]{1,15}:[a-z0-9_]+$')

def varint(b,i):
    shift=0; val=0
    while i<len(b):
        c=b[i]; i+=1; val |= (c&0x7F)<<shift
        if not (c&0x80): return val,i
        shift+=7
        if shift>63: return None,i
    return None,i
def s64(v): return v-(1<<64) if v>=(1<<63) else v

def load(path):
    fr=[]; cur=None
    for line in open(path, encoding="utf-8", errors="replace"):
        line=line.rstrip("\n")
        m=re.match(r"^(\d\d:\d\d:\d\d\.\d{3}) (S>C|C>S) (.+?) len=(\d+) hits=(\d+)$", line)
        if m:
            cur={"t":m.group(1),"dir":m.group(2),"ep":m.group(3),"len":int(m.group(4)),"full":None}
            fr.append(cur); continue
        if cur is None: continue
        if line.startswith("  FULL "):
            try: cur["full"]=bytes.fromhex(line[7:].strip())
            except Exception: pass
    return fr

def coords_at(b,i):
    if b[i]!=0x08: return None
    cx,j=varint(b,i+1)
    if cx is None or not(8000<=cx<=9500): return None
    if j>=len(b) or b[j]!=0x10: return None
    cy,k=varint(b,j+1)
    if cy is None: return None
    cy=s64(cy)
    if not(-40<=cy<=40): return None
    if k>=len(b) or b[k]!=0x18: return None
    cz,l=varint(b,k+1)
    if cz is None or not(4500<=cz<=5800): return None
    return cx,cy,cz,l

def items_in(b,start):
    out=[]; i=start; n=len(b)
    while i<n-8:
        if b[i]!=0x12: i+=1; continue
        L,j=varint(b,i+1)
        if L is None or L<8 or j+L>n: i+=1; continue
        end=j+L
        if b[j]!=0x08: i+=1; continue
        slot,p=varint(b,j+1)
        if slot is None or p>=end or b[p]!=0x12: i+=1; continue
        L2,q=varint(b,p+1)
        if L2 is None or q+L2>end: i+=1; continue
        raw=b[q:q+L2]
        if not ITEM_RE.match(raw): i+=1; continue
        sid=raw.decode("ascii")
        r=q+L2
        if r>=end or b[r]!=0x18: i+=1; continue
        cnt,t=varint(b,r+1)
        if cnt is None or t>end: i+=1; continue
        out.append((slot,sid,cnt)); i=end
    return out

dump=sorted(glob.glob(r"F:\奶块中枢\build\dump\capture_*.log"), key=os.path.getmtime)[-1]
frames=load(dump)
streams=collections.defaultdict(list)
for f in frames:
    if f["full"]:
        s,_,d=f["ep"].partition("->"); streams[(s,d)].append(f)

results=collections.defaultdict(dict)
for key,fs in streams.items():
    buf=b"".join(f["full"] for f in fs)
    marks=[]; i=0
    while i<len(buf)-12:
        c=coords_at(buf,i)
        if c: marks.append(c); i=c[3]
        else: i+=1
    for (cx,cy,cz,pos) in marks:
        for slot,sid,cnt in items_in(buf,pos):
            results[(cx,cy,cz)][slot]=(sid,cnt)

print("=== 放宽命名空间后的重组 ===")
for coord,slots in results.items():
    print(f"  坐标 {coord}: {len(slots)} 槽位, 总量 {sum(c for _,c in slots.values())}")

db=r"C:\Users\Administrator\Downloads\data\warehouse.db"
if os.path.exists(db):
    con=sqlite3.connect(f"file:{db}?mode=ro", uri=True); con.row_factory=sqlite3.Row
    cur=con.cursor()
    for coord,slots in results.items():
        cx,cy,cz=coord
        row=cur.execute("SELECT label,slot_count,item_entries FROM chests WHERE cx=? AND cy=? AND cz=?",(cx,cy,cz)).fetchone()
        dbi=cur.execute("SELECT slot,item_id,count FROM chest_items WHERE cx=? AND cy=? AND cz=? ORDER BY slot",(cx,cy,cz)).fetchall()
        print(f"\n=== 对账 {cx},{cy},{cz} ===")
        if not row: print("  db 无此箱子"); continue
        print(f"  标签 {row['label']} · db {len(dbi)} 条")
        same=0; bad=[]
        for r in dbi:
            s=r["slot"]
            if s in slots and slots[s][0]==r["item_id"] and slots[s][1]==r["count"]: same+=1
            else: bad.append((s,r["item_id"],r["count"],slots.get(s)))
        print(f"  ✅ 一致 {same}/{len(dbi)} = {same*100//max(len(dbi),1)}%   差异 {len(bad)}")
        for b in bad[:10]: print(f"    槽{b[0]:3} db={b[1]}x{b[2]} 抓包={b[3]}")
    con.close()

# 命名空间统计
ns=collections.Counter()
for slots in results.values():
    for sid,_ in slots.values(): ns[sid.split(":")[0]]+=1
print("\n=== 命名空间分布 ===")
for k,v in ns.most_common(): print(f"  {k}: {v}")
