import re, glob, os, sqlite3, collections

def varint(b,i):
    s=0;v=0
    while i<len(b):
        c=b[i];i+=1;v|=(c&0x7F)<<s
        if not(c&0x80): return v,i
        s+=7
        if s>63: return None,i
    return None,i
def s64(v): return v-(1<<64) if v>=(1<<63) else v

ITEM=re.compile(rb'^[a-z][a-z0-9_]{1,15}:[a-z0-9_]+$')

def load(p):
    fr=[];cur=None
    for line in open(p, encoding="utf-8", errors="replace"):
        line=line.rstrip("\n")
        m=re.match(r"^(\d\d:\d\d:\d\d\.\d{3}) (S>C|C>S) (.+?) len=(\d+) hits=(\d+)$", line)
        if m:
            cur={"dir":m.group(2),"ep":m.group(3),"full":None}; fr.append(cur); continue
        if cur and line.startswith("  FULL "):
            try: cur["full"]=bytes.fromhex(line[7:].strip())
            except Exception: pass
    return fr

def parse_items(b, start, end):
    out={}
    i=start
    while i<end-8:
        if b[i]!=0x12: i+=1; continue
        p=i+1; L,j=varint(b,p)
        if L is None or L<8 or j+L>end: i+=1; continue
        e=j+L
        if b[j]!=0x08: i+=1; continue
        q=j+1; slot,q2=varint(b,q)
        if slot is None or q2>=e or b[q2]!=0x12: i+=1; continue
        q3=q2+1; L2,q4=varint(b,q3)
        if L2 is None or q4+L2>e: i+=1; continue
        raw=b[q4:q4+L2]
        if not ITEM.match(raw): i+=1; continue
        r=q4+L2
        if r>=e or b[r]!=0x18: i+=1; continue
        rr=r+1; cnt,rr2=varint(b,rr)
        if cnt is None or rr2>e: i+=1; continue
        out[slot]=(raw.decode(),cnt)
        i=e
    return out

dump=sorted(glob.glob(r"F:\奶块中枢\build\dump\capture_*.log"), key=os.path.getmtime)[-1]
print("dump:", os.path.basename(dump))
fr=load(dump)
srv=[f for f in fr if f["full"] and f["ep"].startswith("118.196")]
buf=b"".join(f["full"] for f in srv)
print("下行字节:", len(buf))

# 长度块扫描
found=[]
i=0; n=len(buf)
while i < n-6:
    if buf[i]!=0x12: i+=1; continue
    p=i+1; L,j=varint(buf,p)
    if L is None or L<200 or L>65536: i+=1; continue
    if j+L>n: i+=1; continue
    if buf[j]!=0x0A: i+=1; continue
    slots=parse_items(buf, j, j+L)
    if len(slots)>=3:
        found.append((i,L,len(slots),slots))
    i=j+L

print("容器块命中:", len(found))
for (pos,L,cnt,slots) in found[:6]:
    tot=sum(c for _,c in slots.values())
    print(f"  @{pos} len={L} 槽位={cnt} 总量={tot}")

if found:
    slots=found[0][3]
    # 与 db 对账
    con=sqlite3.connect(r'file:C:\Users\Administrator\Downloads\data\warehouse.db?mode=ro', uri=True)
    con.row_factory=sqlite3.Row
    best=[]
    for r in con.execute("SELECT cx,cy,cz,label FROM chests"):
        key=(r['cx'],r['cy'],r['cz'])
        dbi={x['slot']:x['item_id'] for x in con.execute(
            "SELECT slot,item_id FROM chest_items WHERE cx=? AND cy=? AND cz=?", key)}
        hit=sum(1 for s,(iid,c) in slots.items() if dbi.get(s)==iid)
        best.append((hit/len(slots), key, r['label'], hit))
    best.sort(reverse=True)
    print("\n=== 内容指纹匹配 Top3 ===")
    for sc,key,label,hit in best[:3]:
        print(f"  {sc*100:5.1f}%  {key}  {label}  (命中 {hit}/{len(slots)})")
    con.close()
