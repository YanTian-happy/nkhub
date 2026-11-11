import re, glob, os
def varint(b,i):
    s=0;v=0
    while i<len(b):
        c=b[i];i+=1;v|=(c&0x7F)<<s
        if not(c&0x80): return v,i
        s+=7
        if s>63: return None,i
    return None,i
def load(p):
    fr=[];cur=None
    for line in open(p, encoding="utf-8", errors="replace"):
        line=line.rstrip("\n")
        m=re.match(r"^(\d\d:\d\d:\d\d\.\d{3}) (S>C|C>S) (.+?) len=(\d+) hits=(\d+)$", line)
        if m: cur={"ep":m.group(3),"full":None}; fr.append(cur); continue
        if cur and line.startswith("  FULL "):
            try: cur["full"]=bytes.fromhex(line[7:].strip())
            except Exception: pass
    return fr

dump=sorted(glob.glob(r"F:\奶块中枢\build\dump\capture_*.log"), key=os.path.getmtime)[-1]
fr=load(dump)
buf=b"".join(f["full"] for f in fr if f["full"] and f["ep"].startswith("118.196"))

heads=[i for i in range(len(buf)-6) if buf[i]==0xA5 and buf[i+4]==0x08 and buf[i+5]==0x07]
print("聊天消息数:", len(heads))

def parse(body):
    out={}
    i=0; n=len(body)
    while i<n-2:
        tag=body[i]; f=tag>>3; wt=tag&7
        if wt==0:
            v,p=varint(body,i+1)
            if v is None: break
            out.setdefault(f,[]).append(v); i=p
        elif wt==2:
            L,p=varint(body,i+1)
            if L is None or p+L>n: break
            out.setdefault(f,[]).append(body[p:p+L]); i=p+L
        elif wt==5: i+=5
        elif wt==1: i+=9
        else: break
    return out

for k, h in enumerate(heads[:8]):
    nxt = heads[k+1] if k+1 < len(heads) else len(buf)
    body = buf[h+6:nxt]
    top = parse(body)
    inner = b""
    if 2 in top and isinstance(top[2][0], bytes): inner = top[2][0]
    ip = parse(inner) if inner else {}
    def s(f):
        v = ip.get(f) or top.get(f)
        if not v: return None
        b0 = v[0]
        if isinstance(b0, bytes):
            try: return b0.decode("utf-8")
            except Exception: return b0[:20].hex()
        return b0
    text = None
    if 2 in ip and isinstance(ip[2][0], bytes):
        sub = parse(ip[2][0])
        if 2 in sub and isinstance(sub[2][0], bytes):
            try: text = sub[2][0].decode("utf-8")
            except Exception: text = None
    print(f"\n#{k} f1={s(1)} f6={s(6)} f9={s(9)} f10={s(10)} uid={s(3)} nick={s(4)}")
    print("   正文:", (text or "")[:60])
