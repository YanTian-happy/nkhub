# -*- coding: utf-8 -*-
"""
本地联调用的假服务端：模拟「更新源静态目录 + 反馈接收端」。
只用于验证客户端的三个在线功能，不参与打包。

    python tools\\online-templates\\serve-mock.py

它提供：
    GET  /latest.json     版本清单（version 故意写成 9.99，保证「有更新」）
    GET  /items.json      物品库增量（含一个假物品 + 一个假图标）
    GET  /icons/<name>    图标
    GET  /nkhub.exe       当前 build 里的 exe（用于测试下载与 sha256 校验）
    POST /feedback        接收反馈，原样打印到控制台并追加到 _received.jsonl
"""
import http.server, socketserver, json, os, hashlib, io

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
EXE = os.path.join(ROOT, "build", "nkhub.exe")
RECV = os.path.join(os.path.dirname(__file__), "_received.jsonl")
PORT = 19001

# 1x1 透明 PNG
PNG = bytes.fromhex(
    "89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c489"
    "0000000d49444154789c6360000002000100ffff03000006000557bfabd40000000049454e44ae426082"
)


def latest():
    sha = ""
    size = 0
    if os.path.exists(EXE):
        b = open(EXE, "rb").read()
        size = len(b)
        sha = hashlib.sha256(b).hexdigest()
    return {
        "version": "9.99",
        "notes": "这是联调用的假版本：验证检查更新、下载、sha256 校验、替换脚本生成。",
        "url": "http://127.0.0.1:%d/nkhub.exe" % PORT,
        "sha256": sha,
        "size": size,
        "publishedAt": "2026-11-07",
    }


def items():
    return {
        "version": "2026-11-07",
        "items": {
            "mock_new_item_001": {"name": "联调测试物品", "icon": "mock_new_item_001.png"},
        },
    }


class H(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _send(self, code, data, ct):
        self.send_response(code)
        self.send_header("Content-Type", ct)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        p = self.path.split("?")[0]
        if p == "/latest.json":
            self._send(200, json.dumps(latest(), ensure_ascii=False).encode(), "application/json")
        elif p == "/items.json":
            self._send(200, json.dumps(items(), ensure_ascii=False).encode(), "application/json")
        elif p.startswith("/icons/"):
            self._send(200, PNG, "image/png")
        elif p == "/nkhub.exe" and os.path.exists(EXE):
            self._send(200, open(EXE, "rb").read(), "application/octet-stream")
        else:
            self._send(404, b"404", "text/plain")

    def do_POST(self):
        n = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(n).decode("utf-8", "replace")
        if self.path.split("?")[0] == "/feedback":
            print("[反馈] " + raw[:800])
            with io.open(RECV, "a", encoding="utf-8") as f:
                f.write(raw + "\n")
            self._send(200, b'{"ok":true}', "application/json")
        else:
            self._send(404, b"404", "text/plain")


socketserver.TCPServer.allow_reuse_address = True
if __name__ == "__main__":
    with socketserver.TCPServer(("127.0.0.1", PORT), H) as httpd:
        print("mock online server: http://127.0.0.1:%d" % PORT)
        httpd.serve_forever()
