#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
NkHub 本地后台（运维台）
========================

只在本机跑，不对外开端口、不联网（除了你手动点「拉取反馈」去 ntfy 取一次）。

为什么是「本地」后台：
  更新源是静态文件（Gitee / GitHub raw），收不了 POST，所以真正的服务器
  一个也用不上；运营动作（写公告、算 sha256、生成 latest.json）全在本机完成，
  再手动把产物推到静态托管即可。好处是零成本、零运维、账号数据一步都不出机。

用法:
    F:\\DSH工作区\\Python\\python\\python.exe F:\\奶块中枢\\tools\\admin\\admin.py

    打开 http://127.0.0.1:19002/

数据落在:
    %APPDATA%\\NkHub\\admin\\config.json   配置（ntfy 主题、exe 路径、仓库地址）
    %APPDATA%\\NkHub\\admin\\admin.db      反馈入库 + 公告草稿

设计约束:
    - 只绑 127.0.0.1
    - 只读仓库源码与构建产物，不改 src/、ui/、data/
    - 导出只写 docs\\ 下的 announcement.json / latest.json（这两个本来就是发布产物）
"""

import csv
import hashlib
import io
import json
import os
import re
import shutil
import sqlite3
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import webbrowser
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

# ---------------------------------------------------------------- 路径

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))          # F:\奶块中枢
DOCS = os.path.join(ROOT, "docs")
def _pick_data_dir():
    """优先 %APPDATA%\\NkHub\\admin（和主程序同一个地方，便于统一备份）；
    那个目录写不进去时（某些受限环境 / 便携版）退到 tools\\admin\\_data。"""
    appdata = os.environ.get("APPDATA") or os.path.expanduser("~")
    for cand in (os.path.join(appdata, "NkHub", "admin"),
                 os.path.join(HERE, "_data")):
        try:
            os.makedirs(cand, exist_ok=True)
            probe = os.path.join(cand, ".write-probe")
            with open(probe, "w", encoding="utf-8") as f:
                f.write("x")
            os.remove(probe)
            return cand
        except Exception:
            continue
    return os.path.join(HERE, "_data")


ADMIN_DATA = _pick_data_dir()
CONFIG_PATH = os.path.join(ADMIN_DATA, "config.json")
DB_PATH = os.path.join(ADMIN_DATA, "admin.db")
INDEX_PATH = os.path.join(HERE, "index.html")


def set_data_dir(path):
    """--data-dir 覆盖数据目录（便携使用 / 受限环境测试用）。"""
    global ADMIN_DATA, CONFIG_PATH, DB_PATH
    ADMIN_DATA = os.path.abspath(path)
    CONFIG_PATH = os.path.join(ADMIN_DATA, "config.json")
    DB_PATH = os.path.join(ADMIN_DATA, "admin.db")

PORT_BASE = 19002          # 刻意避开 NkHub 的 18800-18840 和联调用的 19001
PORT_TRIES = 10

DEFAULT_CONFIG = {
    "ntfy_topic": "",
    "exe_path": os.path.join(ROOT, "build", "nkhub.exe"),
    "gitee_owner": "",
    "gitee_repo": "nkhub",
    "gitee_branch": "main",
    "download_base": "",
}

# ---------------------------------------------------------------- 小工具


def log(msg):
    print("[admin] " + msg, flush=True)


def ensure_dirs():
    os.makedirs(ADMIN_DATA, exist_ok=True)


def read_json(path, default=None):
    try:
        with open(path, "r", encoding="utf-8-sig") as f:
            return json.load(f)
    except Exception:
        return default


def write_json(path, obj):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="\n") as f:
        json.dump(obj, f, ensure_ascii=False, indent=4)
        f.write("\n")
    os.replace(tmp, path)


def load_config():
    cfg = dict(DEFAULT_CONFIG)
    got = read_json(CONFIG_PATH, {}) or {}
    if isinstance(got, dict):
        for k in DEFAULT_CONFIG:
            if k in got and got[k] is not None:
                cfg[k] = got[k]
    return cfg


def save_config(patch):
    cfg = load_config()
    for k, v in (patch or {}).items():
        if k in DEFAULT_CONFIG:
            cfg[k] = v if isinstance(v, str) else ("" if v is None else str(v))
    ensure_dirs()
    write_json(CONFIG_PATH, cfg)
    return cfg


# ---------------------------------------------------------------- 数据库

SCHEMA = """
CREATE TABLE IF NOT EXISTS feedback (
    id       TEXT PRIMARY KEY,
    got_at   TEXT NOT NULL,
    ntfy_id  TEXT,
    kind     TEXT,
    text     TEXT,
    contact  TEXT,
    version  TEXT,
    sent_at  TEXT,
    status   TEXT NOT NULL DEFAULT 'new',
    note     TEXT
);
CREATE INDEX IF NOT EXISTS idx_fb_status ON feedback(status);
CREATE TABLE IF NOT EXISTS meta (
    k TEXT PRIMARY KEY,
    v TEXT
);
"""


def db():
    ensure_dirs()
    conn = sqlite3.connect(DB_PATH, timeout=10)
    conn.row_factory = sqlite3.Row
    conn.execute("PRAGMA journal_mode=WAL")
    conn.executescript(SCHEMA)
    return conn


def meta_get(conn, key, default=""):
    row = conn.execute("SELECT v FROM meta WHERE k=?", (key,)).fetchone()
    return row["v"] if row else default


def meta_set(conn, key, value):
    conn.execute(
        "INSERT INTO meta(k,v) VALUES(?,?) "
        "ON CONFLICT(k) DO UPDATE SET v=excluded.v", (key, value))
    conn.commit()


# ---------------------------------------------------------------- 反馈解析

# 客户端（NkHub.cs BuildNtfyMessage）把一个批次的反馈拼成：
#   【类型】内容
#   联系：xxx
#   2026-11-14 20:31:02 · v0.16.0
#   （空行）
#   【类型】...
RE_KIND = re.compile(r"^【(.*?)】(.*)$")


def parse_batch(message):
    """把一条 ntfy 消息拆成若干条反馈。解析不出来就整条留作原始记录。"""
    rows, cur = [], None
    for raw in (message or "").replace("\r\n", "\n").split("\n"):
        line = raw.strip()
        m = RE_KIND.match(line)
        if m:
            if cur:
                rows.append(cur)
            cur = {"kind": m.group(1).strip(), "text": m.group(2).strip(),
                   "contact": "", "version": "", "sent_at": ""}
            continue
        if cur is None:
            continue
        if line.startswith("联系："):
            cur["contact"] = line[3:].strip()
        elif " · " in line:
            left, _, right = line.partition(" · ")
            cur["sent_at"] = left.strip()
            cur["version"] = right.strip()
        elif line:
            cur["text"] = (cur["text"] + "\n" + line).strip()
    if cur:
        rows.append(cur)

    if not rows and (message or "").strip():
        rows = [{"kind": "原始", "text": message.strip(), "contact": "",
                 "version": "", "sent_at": ""}]
    return rows


def pull_feedback():
    """去 ntfy 取一次缓存里的消息。返回值给页面展示。"""
    cfg = load_config()
    topic = (cfg.get("ntfy_topic") or "").strip()
    if not topic:
        return {"ok": False, "message": "还没填 ntfy 主题（先在右上方配置）"}

    url = "https://ntfy.sh/%s/json?poll=1&since=all" % urllib.parse.quote(topic)
    req = urllib.request.Request(url, headers={"User-Agent": "nkhub-admin/1.0"})
    try:
        with urllib.request.urlopen(req, timeout=15) as resp:
            body = resp.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        return {"ok": False, "message": "ntfy 返回 HTTP %s（主题写错了？）" % e.code}
    except Exception as e:
        return {"ok": False, "message": "连不上 ntfy：%s" % e}

    conn = db()
    added = skipped = 0
    try:
        for line in body.splitlines():
            line = line.strip()
            if not line:
                continue
            try:
                ev = json.loads(line)
            except Exception:
                continue
            if ev.get("event") != "message":
                continue
            ntfy_id = str(ev.get("id") or "")
            message = ev.get("message") or ""
            got_at = datetime.fromtimestamp(
                ev.get("time") or time.time()).strftime("%Y-%m-%d %H:%M:%S")
            for i, row in enumerate(parse_batch(message)):
                fid = "%s#%d" % (ntfy_id or got_at, i)
                cur = conn.execute(
                    "INSERT OR IGNORE INTO feedback"
                    "(id,got_at,ntfy_id,kind,text,contact,version,sent_at,status,note)"
                    " VALUES(?,?,?,?,?,?,?,?,'new','')",
                    (fid, got_at, ntfy_id, row["kind"], row["text"],
                     row["contact"], row["version"], row["sent_at"]))
                if cur.rowcount:
                    added += 1
                else:
                    skipped += 1
        conn.commit()
        meta_set(conn, "last_pull", datetime.now().strftime("%Y-%m-%d %H:%M:%S"))
    finally:
        conn.close()

    return {"ok": True, "added": added, "skipped": skipped,
            "message": "拉到 %d 条新的，%d 条已存在" % (added, skipped)}


def list_feedback(filter_="all", q=""):
    conn = db()
    try:
        sql = "SELECT * FROM feedback"
        where, args = [], []
        if filter_ in ("new", "read", "done"):
            where.append("status=?")
            args.append(filter_)
        if q:
            where.append("(text LIKE ? OR contact LIKE ? OR kind LIKE ?)")
            args += ["%%%s%%" % q] * 3
        if where:
            sql += " WHERE " + " AND ".join(where)
        sql += " ORDER BY got_at DESC, id DESC LIMIT 500"
        rows = [dict(r) for r in conn.execute(sql, args).fetchall()]
        counts = {r["status"]: r["n"] for r in conn.execute(
            "SELECT status, COUNT(*) n FROM feedback GROUP BY status")}
    finally:
        conn.close()
    return {"ok": True, "rows": rows, "counts": counts,
            "last_pull": ""}


def mark_feedback(ids, status):
    if status not in ("new", "read", "done"):
        return {"ok": False, "message": "状态只能是 new / read / done"}
    conn = db()
    try:
        for fid in ids or []:
            conn.execute("UPDATE feedback SET status=? WHERE id=?", (status, fid))
        conn.commit()
    finally:
        conn.close()
    return {"ok": True, "updated": len(ids or [])}


def export_feedback_csv():
    conn = db()
    try:
        rows = conn.execute(
            "SELECT got_at,status,kind,text,contact,version,sent_at,note "
            "FROM feedback ORDER BY got_at DESC").fetchall()
    finally:
        conn.close()
    buf = io.StringIO()
    w = csv.writer(buf)
    w.writerow(["收到时间", "状态", "类型", "内容", "联系方式", "版本", "客户端时间", "备注"])
    for r in rows:
        w.writerow([r[k] for k in r.keys()])
    # 带 BOM，Excel 打开不乱码
    return ("\ufeff" + buf.getvalue()).encode("utf-8")


# ---------------------------------------------------------------- 版本 / 公告

def current_version():
    """从 src\\NkHub.cs 读 Version 常量（只读）。"""
    path = os.path.join(ROOT, "src", "NkHub.cs")
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as f:
            text = f.read()
    except Exception as e:
        return {"ok": False, "message": "读不到 src/NkHub.cs：%s" % e}
    m = re.search(r'public\s+const\s+string\s+Version\s*=\s*"([0-9A-Za-z._\-]+)"', text)
    if not m:
        return {"ok": False, "message": "src/NkHub.cs 里没找到 Version 常量"}
    return {"ok": True, "version": m.group(1),
            "readme": readme_version(), "notice_ver": notice_version()}


def readme_version():
    try:
        with open(os.path.join(ROOT, "README.md"), "r", encoding="utf-8",
                  errors="replace") as f:
            m = re.search(r"程序当前版本：\s*v?([0-9A-Za-z._\-]+)", f.read())
        return m.group(1) if m else ""
    except Exception:
        return ""


def notice_version():
    try:
        with open(os.path.join(ROOT, "ui", "index.html"), "r", encoding="utf-8",
                  errors="replace") as f:
            m = re.search(r'id="noticeVer"[^>]*>\s*v?([0-9A-Za-z._\-]+)', f.read())
        return m.group(1) if m else ""
    except Exception:
        return ""


ANNOUNCE_PATH = os.path.join(DOCS, "announcement.json")


def notice_draft():
    """草稿优先取 SQLite 里的，没有就回落到 docs\\announcement.json。"""
    conn = db()
    try:
        raw = meta_get(conn, "notice_draft", "")
    finally:
        conn.close()
    if raw:
        try:
            return json.loads(raw)
        except Exception:
            pass
    got = read_json(ANNOUNCE_PATH, None)
    if isinstance(got, dict):
        return got
    return {"id": "", "title": "", "ver": current_version().get("version", ""),
            "items": [], "publishAt": datetime.now().strftime("%Y-%m-%d"),
            "minVersion": "0.13.0", "sticky": False}


def notice_save(draft):
    if not isinstance(draft, dict):
        return {"ok": False, "message": "格式不对"}
    clean = {
        "id": str(draft.get("id") or "").strip(),
        "title": str(draft.get("title") or "").strip(),
        "ver": str(draft.get("ver") or "").strip(),
        "items": [str(x) for x in (draft.get("items") or []) if str(x).strip()],
        "publishAt": str(draft.get("publishAt") or "").strip(),
        "minVersion": str(draft.get("minVersion") or "").strip(),
        "sticky": bool(draft.get("sticky")),
    }
    if not clean["id"]:
        clean["id"] = datetime.now().strftime("%Y%m%d-%H%M%S")
    if not clean["title"]:
        return {"ok": False, "message": "公告标题不能空"}
    if not clean["items"]:
        return {"ok": False, "message": "至少写一条「本次更新」"}
    conn = db()
    try:
        meta_set(conn, "notice_draft", json.dumps(clean, ensure_ascii=False))
    finally:
        conn.close()
    return {"ok": True, "draft": clean}


def notice_export():
    draft = notice_draft()
    ok = notice_save(draft)
    if not ok.get("ok"):
        return ok
    draft = ok["draft"]
    os.makedirs(DOCS, exist_ok=True)
    write_json(ANNOUNCE_PATH, draft)
    return {"ok": True, "path": ANNOUNCE_PATH, "draft": draft,
            "message": "已写入 docs\\announcement.json"}


# ---------------------------------------------------------------- 发版

EXE_CANDIDATES = [
    os.path.join(ROOT, "build", "nkhub.exe"),
    os.path.join(ROOT, "dist", "nkhub.exe"),
    os.path.join(ROOT, "docs", "nkhub.exe"),
]


def sha256_of(path, limit_mb=64):
    h = hashlib.sha256()
    size = 0
    limit = limit_mb * 1024 * 1024
    with open(path, "rb") as f:
        while True:
            chunk = f.read(1024 * 1024)
            if not chunk:
                break
            size += len(chunk)
            if size > limit:
                raise ValueError("文件超过 %d MB，拒绝计算" % limit_mb)
            h.update(chunk)
    return h.hexdigest(), size


def exe_info():
    cfg = load_config()
    path = (cfg.get("exe_path") or "").strip()
    found = []
    for p in EXE_CANDIDATES:
        if os.path.isfile(p):
            st = os.stat(p)
            found.append({"path": p, "size": st.st_size,
                          "mtime": datetime.fromtimestamp(st.st_mtime)
                          .strftime("%Y-%m-%d %H:%M:%S")})
    info = {"ok": True, "candidates": found, "chosen": path,
            "exists": bool(path and os.path.isfile(path))}
    if info["exists"]:
        st = os.stat(path)
        info.update({"size": st.st_size,
                     "mtime": datetime.fromtimestamp(st.st_mtime)
                     .strftime("%Y-%m-%d %H:%M:%S")})
    return info


def release_draft():
    """生成 latest.json 的内容（不落盘），页面上先看。"""
    cfg = load_config()
    exe = (cfg.get("exe_path") or "").strip()
    if not exe or not os.path.isfile(exe):
        return {"ok": False, "message": "还没找到 exe（默认找 build\\nkhub.exe）"}
    try:
        digest, size = sha256_of(exe)
    except Exception as e:
        return {"ok": False, "message": "算 sha256 失败：%s" % e}

    ver = current_version()
    base = (cfg.get("download_base") or "").strip().rstrip("/")
    if not base and cfg.get("gitee_owner"):
        base = "https://gitee.com/%s/%s/raw/%s/docs" % (
            cfg["gitee_owner"], cfg.get("gitee_repo") or "nkhub",
            cfg.get("gitee_branch") or "main")
    url = (base + "/nkhub.exe") if base else ""

    return {"ok": True, "draft": {
        "version": ver.get("version", ""),
        "notes": "",
        "url": url,
        "sha256": digest,
        "size": size,
        "publishedAt": datetime.now().strftime("%Y-%m-%d"),
    }, "exe": exe, "mtime": datetime.fromtimestamp(os.stat(exe).st_mtime)
        .strftime("%Y-%m-%d %H:%M:%S")}


def release_export(patch):
    got = release_draft()
    if not got.get("ok"):
        return got
    draft = got["draft"]
    patch = patch or {}
    for k in ("version", "notes", "url", "sha256"):
        if isinstance(patch.get(k), str) and patch[k].strip():
            draft[k] = patch[k].strip()
    if not draft["version"]:
        return {"ok": False, "message": "版本号空着（src/NkHub.cs 读不到？）"}
    if not draft["url"].startswith("http"):
        return {"ok": False, "message": "下载地址必须填 http(s) 链接"}
    write_json(os.path.join(DOCS, "latest.json"), draft)
    return {"ok": True, "path": os.path.join(DOCS, "latest.json"), "draft": draft,
            "message": "已写入 docs\\latest.json"}


def probe_sources():
    """探一下客户端里配的两个更新源还活着没（它俩现在是 404，见提交记录）。"""
    out = []
    for label, url in (
            ("GitHub 主源",
             "https://raw.githubusercontent.com/YanTian-happy/NKhub/main/docs/latest.json"),
            ("Gitee 备用源",
             "https://gitee.com/YanT114514/nkhub/raw/main/docs/latest.json"),
            ("本地 docs\\latest.json", "file:///" + os.path.join(DOCS, "latest.json").replace("\\", "/")),
    ):
        item = {"label": label, "url": url}
        started = time.time()
        if url.startswith("file://"):
            path = url[8:]
            item["ms"] = 0
            if os.path.isfile(path):
                item["status"] = "本地存在"
                item["version"] = (read_json(path, {}) or {}).get("version", "")
            else:
                item["status"] = "本地缺失"
            out.append(item)
            continue
        req = urllib.request.Request(url, headers={"User-Agent": "nkhub-admin/1.0"})
        try:
            with urllib.request.urlopen(req, timeout=8) as resp:
                item["ms"] = int((time.time() - started) * 1000)
                item["status"] = "HTTP %s" % resp.status
                try:
                    item["version"] = json.loads(
                        resp.read().decode("utf-8", "replace")).get("version", "")
                except Exception:
                    item["version"] = ""
        except urllib.error.HTTPError as e:
            item["ms"] = int((time.time() - started) * 1000)
            item["status"] = "HTTP %s" % e.code
        except Exception as e:
            item["ms"] = int((time.time() - started) * 1000)
            item["status"] = "失败：%s" % str(e)[:60]
        out.append(item)
    return {"ok": True, "sources": out}


def state():
    cfg = load_config()
    conn = db()
    try:
        counts = {r["status"]: r["n"] for r in conn.execute(
            "SELECT status, COUNT(*) n FROM feedback GROUP BY status")}
        last_pull = meta_get(conn, "last_pull", "")
    finally:
        conn.close()
    return {
        "ok": True,
        "root": ROOT,
        "version": current_version(),
        "exe": exe_info(),
        "feedback": {"counts": counts, "last_pull": last_pull},
        "config": cfg,
        "docs": {
            "announcement": os.path.isfile(ANNOUNCE_PATH),
            "latest": os.path.isfile(os.path.join(DOCS, "latest.json")),
        },
    }


# ---------------------------------------------------------------- HTTP


class Handler(BaseHTTPRequestHandler):
    server_version = "nkhub-admin/1.0"
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        pass                                    # 别刷屏；出错自己打

    # ---- 输出

    def _send(self, code, body, ctype="application/json; charset=utf-8", extra=None):
        if isinstance(body, str):
            body = body.encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        for k, v in (extra or {}).items():
            self.send_header(k, v)
        self.end_headers()
        try:
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def _json(self, obj, code=200):
        self._send(code, json.dumps(obj, ensure_ascii=False))

    def _body(self):
        try:
            n = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            return {}
        if n <= 0 or n > 8 * 1024 * 1024:
            return {}
        try:
            return json.loads(self.rfile.read(n).decode("utf-8"))
        except Exception:
            return {}

    # ---- 路由

    def do_GET(self):
        u = urllib.parse.urlparse(self.path)
        path = u.path
        qs = urllib.parse.parse_qs(u.query)
        try:
            if path in ("/", "/index.html"):
                if not os.path.isfile(INDEX_PATH):
                    return self._send(500, "缺 index.html", "text/plain; charset=utf-8")
                with open(INDEX_PATH, "rb") as f:
                    return self._send(200, f.read(), "text/html; charset=utf-8")
            if path == "/api/state":
                return self._json(state())
            if path == "/api/feedback":
                return self._json(list_feedback(
                    (qs.get("filter") or ["all"])[0], (qs.get("q") or [""])[0]))
            if path == "/api/feedback/export.csv":
                data = export_feedback_csv()
                return self._send(200, data, "text/csv; charset=utf-8", {
                    "Content-Disposition":
                        "attachment; filename=nkhub-feedback.csv"})
            if path == "/api/notice":
                return self._json({"ok": True, "draft": notice_draft()})
            if path == "/api/release":
                return self._json(release_draft())
            if path == "/api/probe":
                return self._json(probe_sources())
            if path == "/favicon.ico":
                return self._send(204, b"", "image/x-icon")
            return self._json({"ok": False, "message": "没有这个接口：%s" % path}, 404)
        except Exception as e:
            log("GET %s 出错：%s" % (path, e))
            return self._json({"ok": False, "message": "服务端出错：%s" % e}, 500)

    def do_POST(self):
        path = urllib.parse.urlparse(self.path).path
        body = self._body()
        try:
            if path == "/api/config":
                return self._json({"ok": True, "config": save_config(body)})
            if path == "/api/feedback/pull":
                return self._json(pull_feedback())
            if path == "/api/feedback/mark":
                return self._json(mark_feedback(body.get("ids"), body.get("status")))
            if path == "/api/notice/save":
                return self._json(notice_save(body))
            if path == "/api/notice/export":
                return self._json(notice_export())
            if path == "/api/release/export":
                return self._json(release_export(body))
            return self._json({"ok": False, "message": "没有这个接口：%s" % path}, 404)
        except Exception as e:
            log("POST %s 出错：%s" % (path, e))
            return self._json({"ok": False, "message": "服务端出错：%s" % e}, 500)


def serve():
    try:
        ensure_dirs()
    except OSError as e:
        print()
        print("  [!] 数据目录写不进去：%s" % ADMIN_DATA)
        print("      %s" % e)
        print("      换个目录启动即可，例如：")
        print("      %s admin.py --data-dir F:\\DSH工作区\\admin-data" %
              (sys.executable or "python"))
        return 1
    for i in range(PORT_TRIES):
        port = PORT_BASE + i
        try:
            httpd = ThreadingHTTPServer(("127.0.0.1", port), Handler)
            break
        except OSError:
            continue
    else:
        log("端口 %d-%d 都被占用，起不来" % (PORT_BASE, PORT_BASE + PORT_TRIES - 1))
        return 1

    url = "http://127.0.0.1:%d/" % port
    print()
    print("  NkHub 本地后台")
    print("  " + "=" * 46)
    print("  地址：%s" % url)
    print("  仓库：%s" % ROOT)
    print("  数据：%s" % ADMIN_DATA)
    print("  " + "=" * 46)
    print("  Ctrl+C 停止")
    print()
    threading.Timer(0.6, lambda: webbrowser.open(url)).start()
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        print("\n[admin] 已停止")
    finally:
        httpd.server_close()
    return 0


def main():
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except Exception:
        pass

    argv = sys.argv[1:]
    i = 0
    while i < len(argv):
        a = argv[i]
        if a in ("-h", "--help"):
            print(__doc__)
            return 0
        if a == "--no-open":
            global webbrowser
            class _NoOpen:
                @staticmethod
                def open(*_a, **_k):
                    return False
            webbrowser = _NoOpen
        elif a == "--data-dir" and i + 1 < len(argv):
            i += 1
            set_data_dir(argv[i])
        else:
            print("未知参数: %s（--help 看用法）" % a)
            return 2
        i += 1
    return serve()


if __name__ == "__main__":
    sys.exit(main())
