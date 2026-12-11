# -*- coding: utf-8 -*-
"""奶块中枢 API 自检 v2：按前端真实端点逐个验证"""
import json, urllib.request, urllib.parse, sys, re, io, os

BASE = "http://127.0.0.1:18800"
HTML = r"F:\奶块中枢\ui\index.html"

def call(path, method="GET", body=None):
    url = BASE + path
    data = json.dumps(body).encode("utf-8") if body is not None else None
    headers = {"Content-Type": "application/json"} if body is not None else {}
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=15) as r:
            return r.status, r.read(), r.headers.get("Content-Type","")
    except urllib.error.HTTPError as e:
        return e.code, e.read(), ""
    except Exception as e:
        return -1, str(e).encode(), ""

rows = []
def add(name, path, ok, detail=""):
    rows.append((name, path, ok, detail))

def is_json(raw):
    try:
        json.loads(raw.decode("utf-8")); return True
    except Exception:
        return False

def check_json(name, path):
    st, raw, ct = call(path)
    ok = st == 200 and is_json(raw)
    d = ""
    if ok:
        try:
            v = json.loads(raw.decode("utf-8"))
            d = ("list[%d]" % len(v)) if isinstance(v, list) else ("keys:" + ",".join(list(v.keys())[:4]) if isinstance(v, dict) else str(v)[:30])
        except Exception: pass
    else:
        d = "HTTP %s %s" % (st, raw[:60])
    add(name, path, ok, d)

# ---------- 静态资源 ----------
st, raw, ct = call("/")
add("首页 HTML", "/", st == 200 and b"<html" in raw.lower(), "%d bytes" % len(raw))
st, raw, ct = call("/bg")
add("背景图", "/bg", st == 200 and raw[:2] == b"\xff\xd8", "%d bytes" % len(raw))
st, raw, ct = call("/icon/items_christmas_fix_table.png")
add("物品图标", "/icon/x.png", st == 200 and raw[:8] == b"\x89PNG\r\n\x1a\n", "%d bytes" % len(raw))
st, raw, ct = call("/icon/__nope__.png")
add("兜底图标", "/icon/__nope__.png", st == 200 and raw[:8] == b"\x89PNG\r\n\x1a\n", "%d bytes（应为 no_icon）" % len(raw))
st, raw, ct = call("/icon/%2e%2e%2f%2e%2e%2fetc%2fpasswd")
add("路径穿越防护", "/icon/..%2f..%2fetc", not (b"root:" in raw), "返回 %d bytes，未泄露系统文件" % len(raw))

# ---------- 读接口 ----------
check_json("概览", "/api/overview")
check_json("箱子列表", "/api/chests")
check_json("聚合排行", "/api/rank")
check_json("账号分组", "/api/accounts/groups")
check_json("账号列表", "/api/accounts?group=all")
check_json("设置", "/api/settings")
check_json("聊天(日志)", "/api/chat/tail?limit=5")
check_json("聊天(实时)", "/api/chat/live?limit=5")
check_json("聊天(文件)", "/api/chat?limit=5")
check_json("采集状态", "/api/capture/status")
check_json("采集箱子", "/api/capture/chests")
check_json("宝石效果", "/api/gem/effects")
check_json("宝石计算", "/api/gem/calc")
check_json("镶嵌数据", "/api/gem/inlay")
check_json("镶嵌元数据", "/api/gem/inlay/meta")
check_json("反馈列表", "/api/feedback/list")

# v3.34：本地登录层已删除。账号必须直接可读（不再是「未登录返回 0 条」），
# 登录端点必须不存在（404 / 非 JSON），否则说明旧代码没删干净。
st, raw, ct = call("/api/accounts?group=all")
try:
    n = len(json.loads(raw.decode("utf-8")))
except Exception:
    n = -1
add("账号无需登录即可读", "/api/accounts", n > 0, "返回 %d 条（>0）" % n)

st, raw, ct = call("/api/auth/status")
add("登录端点已移除", "/api/auth/status", not (st == 200 and is_json(raw)),
    "HTTP %s（应为 404）" % st)

st, raw, ct = call("/api/auth/login", "POST", {"name": "x", "password": "y"})
add("登录接口已移除", "/api/auth/login", not (st == 200 and is_json(raw)),
    "HTTP %s（应为 404）" % st)

# settings.json 不应再写 autoLogin 字段
st, raw, ct = call("/api/settings")
try:
    sv = json.loads(raw.decode("utf-8"))
    no_autologin = ("autoLogin" not in sv) and ("autoLoginUser" not in sv)
except Exception:
    sv, no_autologin = {}, False
add("设置无自动登录字段", "/api/settings", no_autologin, "keys: " + ",".join(list(sv.keys())))

# 单箱物品
st, raw, ct = call("/api/chests")
coord = ""
try:
    lst = json.loads(raw.decode("utf-8"))
    if isinstance(lst, list) and lst: coord = lst[0].get("coord","")
except Exception: pass
if coord:
    check_json("单箱物品", "/api/chest/items?coord=" + urllib.parse.quote(coord))
else:
    add("单箱物品", "/api/chest/items", False, "无坐标可取")

# ---------- 写接口（安全可逆） ----------
st, raw, ct = call("/api/feedback/save", "POST",
                   {"kind":"自检","text":"自动化自检写入的测试反馈（可删）","contact":"","version":"v3.19"})
add("反馈写入", "/api/feedback/save", st == 200 and b'"ok":true' in raw, raw[:50].decode("utf-8","replace"))

# ---------- 账号写接口回归（v3.34 去掉登录层后仍然必须能写） ----------
st, raw, ct = call("/api/accounts/save", "POST",
                   {"group":"自检分组","name":"自检临时账号","account":"selfcheck","password":"x"})
add("账号写入", "/api/accounts/save", st == 200 and b'"ok":true' in raw,
    raw[:50].decode("utf-8", "replace"))

st, raw, ct = call("/api/accounts?group=all")
try:
    names = [a.get("name") for a in json.loads(raw.decode("utf-8"))]
except Exception:
    names = []
add("写入后能读到", "/api/accounts", "自检临时账号" in names, "共 %d 个" % len(names))

st, raw, ct = call("/api/accounts/delete", "POST", {"group":"自检分组","name":"自检临时账号"})
add("账号删除", "/api/accounts/delete", st == 200 and b'"ok":true' in raw,
    raw[:50].decode("utf-8", "replace"))

st, raw, ct = call("/api/accounts?group=all")
try:
    names = [a.get("name") for a in json.loads(raw.decode("utf-8"))]
except Exception:
    names = []
add("删除后无残留", "/api/accounts", "自检临时账号" not in names, "共 %d 个" % len(names))

# ---------- 在线功能（v3.35，只测本地可控部分，不发起真实外网请求） ----------
st, raw, ct = call("/api/online/status")
try:
    ov = json.loads(raw.decode("utf-8"))
except Exception:
    ov = {}
add("在线状态", "/api/online/status", bool(ov.get("ok")) and bool(ov.get("version")),
    "v" + str(ov.get("version")) + "，待传 " + str(ov.get("pendingFeedback")))

# 地址白名单：非 https 必须拒绝保存（这条不会真的联网）
st, raw, ct = call("/api/settings/save", "POST", {"updateBase": "http://evil.example.com"})
add("更新源必须 https", "/api/settings/save", st == 200 and b'"ok":false' in raw,
    raw[:70].decode("utf-8", "replace"))

# ---------- 前端静态检查 ----------
src = io.open(HTML, encoding="utf-8").read()
# 所有 id 引用是否存在
ids_html = set(re.findall(r'\bid="([^"]+)"', src))
ids_ref = set(re.findall(r"\$\('#([A-Za-z0-9_\-]+)'\)", src))
missing = sorted(ids_ref - ids_html)
add("JS 引用的 id 都存在", "index.html", not missing, ("缺: " + ",".join(missing[:5])) if missing else "%d 个引用全部命中" % len(ids_ref))

# 函数定义与调用
defs = set(re.findall(r"function\s+([A-Za-z_$][\w$]*)\s*\(", src))
add("函数定义数", "index.html", len(defs) > 100, "%d 个" % len(defs))

# 关键新功能存在性
checks = [
    ("启动画面", 'id="splash"'),
    ("启动公告", 'id="noticeModal"'),
    ("关于弹窗", 'id="aboutModal"'),
    ("反馈弹窗", 'id="fbModal"'),
    ("反馈列表", 'id="fbListModal"'),
    ("百宝箱推荐条", 'class="boxRec"'),
    ("背景图引用", 'url("/bg")'),
    ("换栏动画", "@keyframes pageIn"),
    ("启动动画", "@keyframes spPop"),
    ("开发者 B站", "院长不睡觉"),
    # 2026-12-12：开源后 README 不再公开 QQ 号，这条检查同步删除
    # （原为「开发者 QQ」一项；且本脚本指向的 ui/index.html 在 WPF 改造时已删除，整批前端检查已失效）
    ("nkwiki 链接", "https://nkwiki.cc/"),
    ("拒绝商用", "为爱发电"),
    ("咸鱼沐笙署名", "咸鱼沐笙"),
]
for name, needle in checks:
    add(name, "index.html", needle in src, "已包含" if needle in src else "缺失 %s" % needle)

# v3.34：登录层必须彻底移除，前端不许再留入口或残留文案
removed = [
    ("无登录弹窗", 'id="authModal"'),
    ("无登录接口调用", "/api/auth"),
    ("无未登录文案", "未登录"),
    ("无自动登录开关", 'id="setAutoLogin"'),
    ("无用户复制入口", 'id="btnAccCopy"'),
]
for name, needle in removed:
    add(name, "index.html", needle not in src, "已移除" if needle not in src else "仍存在 %s" % needle)

# 在线功能入口必须存在（v3.35）
for name, needle in [("检查更新按钮", 'id="btnCheckUpdate"'),
                     ("物品库同步按钮", 'id="btnSyncItems"'),
                     ("更新源输入框", 'id="setUpdateBase"'),
                     ("反馈接收输入框", 'id="setFeedbackUrl"')]:
    add(name, "index.html", needle in src, "已包含" if needle in src else "缺失 %s" % needle)

# ---------- 单用户数据落盘核对 ----------
acc_file = os.path.join(os.environ.get("APPDATA", ""), "NkHub", "data", "accounts.json")
add("账号落在 data\\accounts.json", "accounts.json", os.path.isfile(acc_file), acc_file)
if os.path.isfile(acc_file):
    try:
        with io.open(acc_file, encoding="utf-8") as f:
            fv = json.load(f)
        fcnt = len(fv.get("accounts") or [])
    except Exception:
        fcnt = -1
    add("文件内账号数", "data\\accounts.json", fcnt > 0, "%d 个" % fcnt)

# ---------- 输出 ----------
print("=" * 104)
print("奶块中枢 自检报告")
print("=" * 104)
print("%-22s %-40s %-6s %s" % ("检查项", "对象", "结果", "详情"))
print("-" * 104)
fail = 0
for name, path, ok, detail in rows:
    if not ok: fail += 1
    print("%-22s %-40s %-6s %s" % (name, path[:40], "PASS" if ok else "FAIL", str(detail)[:46]))
print("-" * 104)
print("总计 %d 项，通过 %d，失败 %d" % (len(rows), len(rows)-fail, fail))
sys.exit(0 if fail == 0 else 1)
