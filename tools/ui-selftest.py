# -*- coding: utf-8 -*-
"""真实浏览器端到端验证：打开界面 → 检查实时通道 → 触发导入 → 看列表是否自更新。"""
import sys, time, json
from playwright.sync_api import sync_playwright

URL = "http://127.0.0.1:18800/"
logs, errors = [], []

with sync_playwright() as p:
    browser = p.chromium.launch(channel="msedge", headless=True)
    page = browser.new_page(viewport={"width": 1360, "height": 880})
    page.on("console", lambda m: logs.append(f"{m.type}: {m.text}"))
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.on("requestfailed", lambda r: logs.append(f"REQFAIL {r.url} {r.failure}"))

    page.goto(URL, wait_until="domcontentloaded")
    page.wait_for_timeout(3500)

    print("=== 页面错误 ===")
    print(errors if errors else "无")

    print("=== 实时通道 ===")
    print("liveState =", page.inner_text("#liveState"))
    print("capState  =", page.inner_text("#capStateChip"))

    print("=== 切换箱子页 ===")
    page.click('#nav button[data-tab="chest"]')
    page.wait_for_timeout(1200)
    rows = page.eval_on_selector_all("#sideList .li .t span:first-child", "els => els.slice(0,3).map(e => e.textContent)")
    print("侧栏前三:", rows)

    before = page.evaluate("() => chestList.length")
    print("chestList 长度:", before)

    # 触发一次真实导入，观察 SSE 是否让侧栏自动变化
    print("=== 触发导入（后台） ===")
    page.evaluate("""async () => {
      await fetch('/api/capture/import', {method:'POST', headers:{'Content-Type':'application/json'}, body:'{}'});
    }""")
    page.wait_for_timeout(2500)
    after_rows = page.eval_on_selector_all("#sideList .li .s", "els => els.slice(0,3).map(e => e.textContent)")
    print("导入后侧栏前三行:", after_rows)
    print("侧栏第一项时间文案:", after_rows[0] if after_rows else None)

    print("=== 控制台最后 8 条 ===")
    for l in logs[-8:]:
        print("  ", l)

    page.screenshot(path=r"F:\奶块中枢\build\v360-chest-live.png")
    browser.close()
