# -*- coding: utf-8 -*-
r"""
前端静态自检（不依赖 Node）：
  1. <script> / <style> 标签配对
  2. 花括号 / 方括号 / 圆括号平衡（跳过字符串与注释）
  3. 关键函数是否被定义（按 index.html 里实际使用的名字检查）
  4. 事件处理器引用的 id 是否存在于 HTML
用法: python tools\ui-lint.py
"""
import re, sys, os

HTML = os.path.join(os.path.dirname(__file__), "..", "ui", "index.html")

# 必须存在的函数（一旦被删，初始化就会中断）
REQUIRED = [
    # 基础
    "esc", "nf", "ico", "toast", "api", "post",
    # 物品渲染
    "itemMeta", "itemCell", "gemCell", "aggCard",
    # 页签 / 侧栏（v4.58：账号/聊天/百宝箱左栏已删除，只剩箱子页侧栏）
    "routeSide", "renderChestSide",
    # 总览
    "loadOverview", "setSrv", "loadRank", "findItem", "showItemModal",
    # 账号
    "loadAccGroups", "setAccEditMode", "copyText", "fallbackCopy",
    "loadAccounts", "openAccEditor", "closeAccEditor", "saveAccEditor",
    "openGroupMgr", "closeGroupMgr", "addGroup",
    # 箱子
    "loadChests", "renderChestStats", "switchChestView",
    "loadAggCards", "loadChestItems",
    # 聊天刷新频率
    "showSplash", "openNotice", "closeNotice", "bindNotice", "openAbout", "bindAbout",
    "copyText", "fallbackCopy",
    "loadNoticeOff", "saveNoticeOff", "loadTraySetting", "bindTraySetting", "renderHomeHero", "renderGlance",
    "loadFreqSetting", "paintFreqCard", "applyChatGate", "bindFreqCard",
    "refreshChatTip", "switchTab", "bindImport", "closeImport", "previewImport", "commitImport", "fileToBase64", "chatQuery", "chatChTag",
    # 聊天
    "loadChat", "loadChatTail", "loadChatLog", "loadChatLive", "renderChat",
    # 采集
    "pollCap",
    # 设置（v3.34 起没有本地登录，相关函数已移除）
    "applyIconSize", "getSetting", "setSetting",
    "renderSettings", "openSettings", "closeSettings",
    # 在线功能（v3.35）
    "loadOnlineIntro", "bindOnlineSettings", "checkUpdate", "saveOnlineField", "pushFeedback",
    # 装备镶嵌数据表
    "loadGemInlay", "renderGemInlay",
    "renderGiStats", "renderGiResult", "giVerdictFor", "giRowHtml", "giMatCard",
    "clearGiProd", "clearGiMat", "addGiMat", "giProdTotal", "giEmptyGem", "giEnsure",
    "openGiPicker", "renderGiPickBody", "applyGiPick", "closeGiPicker", "clearGiPick",
    "refreshGiLive", "gemAt", "giCats", "giCatOf", "saveGemInlay",
    # 宝石高亮
    "loadGemHi", "saveGemHi", "gemChipStyle", "openGemHi",
    "renderGemHiList", "showGemPicker",
    # 更多菜单 / 其它
    "closeMore", "exportRank", "showInfo",
    # 风险层（v0.21.22，取代连点页）
    "loadDigBoost", "dbRefreshStatus", "dbSet", "dbPollStart",
]


def strip_code(code):
    """去掉字符串、正则字面量、模板字符串与注释，只保留 JS 结构字符"""
    out = []
    i, n = 0, len(code)
    prev_sig = ''

    def skip_regex(j):
        j += 1
        in_class = False
        while j < n:
            ch = code[j]
            if ch == '\\':
                j += 2
                continue
            if ch == '[':
                in_class = True
            elif ch == ']':
                in_class = False
            elif ch == '/' and not in_class:
                j += 1
                while j < n and code[j].isalpha():
                    j += 1
                return j
            elif ch == '\n':
                return j
            j += 1
        return j

    while i < n:
        c = code[i]
        if c in ' \t\r\n':
            out.append(c)
            i += 1
            continue
        if c == '/' and i + 1 < n and code[i + 1] == '/':
            while i < n and code[i] != '\n':
                i += 1
            continue
        if c == '/' and i + 1 < n and code[i + 1] == '*':
            i += 2
            while i + 1 < n and not (code[i] == '*' and code[i + 1] == '/'):
                i += 1
            i += 2
            continue
        if c == '/' and prev_sig in ('', '(', ',', '=', ':', '[', '!', '&', '|', '?', '{', ';', '}', '+', '-', '*', '%', '<', '>'):
            i = skip_regex(i)
            prev_sig = '/'
            continue
        if c == '`':
            # 模板字符串整段跳过（内部 ${} 不参与配平，避免嵌套引号干扰）
            i += 1
            while i < n:
                if code[i] == '\\':
                    i += 2
                    continue
                if code[i] == '`':
                    i += 1
                    break
                i += 1
            prev_sig = '`'
            continue
        if c in '"\'':
            q = c
            i += 1
            while i < n:
                if code[i] == '\\':
                    i += 2
                    continue
                if code[i] == q:
                    i += 1
                    break
                i += 1
            prev_sig = q
            continue
        out.append(c)
        prev_sig = c
        i += 1
    return ''.join(out)

def main():
    src = open(HTML, encoding='utf-8').read()
    errors = []

    # 1. 标签配对
    for tag in ('script', 'style'):
        o = len(re.findall(r'<%s[\s>]' % tag, src))
        c = len(re.findall(r'</%s>' % tag, src))
        if o != c:
            errors.append(f'<{tag}> 标签不配对: {o} 开 / {c} 闭')

    m = re.search(r'<script>(.*?)</script>', src, re.S)
    if not m:
        print('[!] 找不到 <script> 块')
        return 1
    js = m.group(1)
    clean = strip_code(js)

    # 2. 括号配平
    for a, b, name in (('{', '}', '花括号'), ('[', ']', '方括号'), ('(', ')', '圆括号')):
        x, y = clean.count(a), clean.count(b)
        if x != y:
            errors.append(f'{name}不配平: {x} 个 {a} / {y} 个 {b}')

    # 3. 必备函数
    defined = set(re.findall(r'function\s+([A-Za-z_$][\w$]*)', js))
    defined |= set(re.findall(r'(?:const|let|var)\s+([A-Za-z_$][\w$]*)\s*=\s*(?:async\s*)?(?:\([^)]*\)|[A-Za-z_$][\w$]*)\s*=>', js))
    defined |= set(re.findall(r'(?:const|let|var)\s+([A-Za-z_$][\w$]*)\s*=\s*(?:async\s*)?\(', js))
    for fn in REQUIRED:
        if fn not in defined:
            errors.append(f'缺少函数: {fn}')

    # 4. 引用的 id 是否存在
    defined_ids = set(re.findall(r'id="([^"]+)"', src))
    dynamic = {'thrPub', 'thrNear', 'lvPub', 'lvNear', 'fchPub', 'fchNear'}
    used = set(re.findall(r"\$\('#([A-Za-z0-9_-]+)'\)", js))
    for uid in sorted(used - defined_ids - dynamic):
        errors.append(f'引用了不存在的 id: #{uid}')

    # 5. 顶层函数重复定义：ui\src 拼接成同一作用域，同名函数会互相覆盖
    #    （2026-11-29 实测：99-init.js 与 40-account.js 各有一份 copyText，后者覆盖前者）
    counts = {}
    for m in re.finditer(r'^function\s+([A-Za-z_$][\w$]*)', js, re.M):
        counts[m.group(1)] = counts.get(m.group(1), 0) + 1
    for name, n in sorted(counts.items()):
        if n > 1:
            errors.append(f'函数重复定义 {n} 次: {name}（拼接后后定义会覆盖先定义）')

    # 6. 宿主桥入口：C# 通过 Eval 调 window.nk.*（见 05-bridge.js），改名要两边一起改
    for name in ('jumpChest', 'searchItem'):
        if re.search(r'\b' + name + r'\s*:\s*function', js) is None:
            errors.append(f'缺少宿主桥入口 window.nk.{name}（见 ui\\src\\js\\05-bridge.js）')

    if errors:
        print(f'[!] 前端自检失败，共 {len(errors)} 项：')
        for e in errors:
            print('   -', e)
        return 1

    print(f'[OK] 前端自检通过（{len(defined)} 个函数 / {len(defined_ids)} 个 id）')
    return 0


if __name__ == '__main__':
    sys.exit(main())
