import re, glob, os, collections

def varint(b,i):
    s=0;v=0
    while i<len(b):
        c=b[i];i+=1;v|=(c&0x7F)<<s
        if not(c&0x80): return v,i
        s+=7
        if s>63: return None,i
    return None,i
def s64(v): return v-(1<<64) if v>=(1<<63) else v

def load(p):
    fr=[];cur=None
    for line in open(p, encoding="utf-8", errors="replace"):
        line=line.rstrip("\n")
        m=re.match(r"^(\d\d:\d\d:\d\d\.\d{3}) (S>C|C>S) (.+?) len=(\d+) hits=(\d+)$", line)
        if m:
            cur={"t":m.group(1),"ep":m.group(3),"len":int(m.group(4)),"full":None}
            fr.append(cur);continue
        if cur and line.startswith("  FULL "):
            try: cur["full"]=bytes.fromhex(line[7:].strip())
            except Exception: pass
    return fr

dump=sorted(glob.glob(r"F:\奶块中枢\build\dump\capture_*.log"), key=os.path.getmtime)[-1]
print("dump:", os.path.basename(dump))
frames=load(dump)
srv=[f for f in frames if f["full"] and f["ep"].startswith("118.196")]
buf=b"".join(f["full"] for f in srv)
print("下行总字节:", len(buf))

# 找坐标三元组位置
def coord_at(b,i):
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

pos=[];i=0
while i<len(buf)-12:
    c=coord_at(buf,i)
    if c: pos.append(c); i=c[3]
    else: i+=1
print("坐标点:", [(p[0],p[1],p[2]) for p in pos])

if pos:
    st=pos[0][3]
    print("\n=== 坐标之后前 96 字节 ===")
    print(buf[st:st+96].hex(" "))
    # 解析顶层字段序列（粗略）
    print("\n=== 顶层字段扫描（坐标点起）===")
    j=st
    n=len(buf)
    cnt=0
    while j<n-4 and cnt<40:
        tag=buf[j]
        f=tag>>3; wt=tag&7
        if f==0 or f>40: j+=1; continue
        if wt==0:
            v,p2=varint(buf,j+1)
            if v is None: j+=1; continue
            print(f"  @{j} field{f} varint {v} ({s64(v) if v>=(1<<63) else v})")
            j=p2; cnt+=1
        elif wt==2:
            L,p2=varint(buf,j+1)
            if L is None or L<0 or p2+L>n: j+=1; continue
            seg=buf[p2:p2+L]
            txt=""
            if all(32<=c<127 for c in seg[:40]) and len(seg)>3:
                txt=" = " + seg[:40].decode("ascii","replace")
            print(f"  @{j} field{f} len={L}{txt}")
            j=p2+L; cnt+=1
        else:
            j+=1
