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
        if m:
            cur={"ep":m.group(3),"full":None}; fr.append(cur); continue
        if cur and line.startswith("  FULL "):
            try: cur["full"]=bytes.fromhex(line[7:].strip())
            except Exception: pass
    return fr

dump=sorted(glob.glob(r"F:\奶块中枢\build\dump\capture_*.log"), key=os.path.getmtime)[-1]
fr=load(dump)
srv=[f for f in fr if f["full"] and f["ep"].startswith("118.196")]
buf=b"".join(f["full"] for f in srv)
print("dump:", os.path.basename(dump), "字节:", len(buf))

# 找第一个聊天头
head=None
for i in range(len(buf)-6):
    if buf[i]==0xA5 and buf[i+4]==0x08 and buf[i+5]==0x07:
        head=i; break
print("首个聊天头 @", head)
if head is None: raise SystemExit
nxt=None
for i in range(head+6, len(buf)-6):
    if buf[i]==0xA5 and buf[i+4]==0x08 and buf[i+5]==0x07:
        nxt=i; break
end = nxt if nxt else len(buf)
body=buf[head+6:end]
print("消息体长度:", len(body))
print("HEX:", body.hex(" "))
print()

# 递归打印
def dump(b, start, end, depth, prefix=""):
    i=start
    while i < end-2:
        tag=b[i]; f=tag>>3; wt=tag&7
        if f==0 or f>100: i+=1; continue
        if wt==0:
            v,p=varint(b,i+1)
            if v is None: return
            print(f"{prefix}f{f} varint = {v}")
            i=p
        elif wt==2:
            L,p=varint(b,i+1)
            if L is None or p+L>end: return
            seg=b[p:p+L]
            txt=None
            try:
                s=seg.decode("utf-8")
                if all(not c.iscontrol() for c in s): txt=s
            except Exception: pass
            if txt is not None and txt:
                print(f"{prefix}f{f} str({L}) = {txt!r}")
                i=p+L; continue
            print(f"{prefix}f{f} msg({L}) {{")
            dump(b, p, p+L, depth+1, prefix+"    ")
            print(f"{prefix}}}")
            i=p+L
        elif wt==5:
            print(f"{prefix}f{f} fixed32 = {b[i+1:i+5].hex()}"); i+=5
        elif wt==1:
            print(f"{prefix}f{f} fixed64 = {b[i+1:i+9].hex()}"); i+=9
        else: return

dump(body, 0, len(body), 0)
