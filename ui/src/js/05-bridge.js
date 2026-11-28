/* ==================== 宿主桥（C# → 页面） ====================
   2026-11-29：C# 不再直接拼 switchTab() / chestList / itemSearch 这类内部实现，
   统一走 window.nk.*。以后改页面函数名，只改这个文件，C# 的 Eval 字符串不用跟着改，
   ui-lint 也会检查这里暴露的入口名。 */
window.nk = {
  /** 浮窗点箱子 → 回到箱子页并定位到这个坐标（返回 false = 坐标不合法） */
  jumpChest: function (coord) {
    try {
      const safe = String(coord || '').replace(/[^0-9,\-]/g, '');
      if (!safe) return false;
      if (typeof switchTab === 'function') switchTab('chest');
      setTimeout(function () {
        try {
          const list = (typeof chestList !== 'undefined' && chestList) ? chestList : [];
          const c = list.find(function (x) { return x.coord === safe; });
          if (c) { curChest = c; switchChestView('one'); renderChestSide(); loadChestItems(); }
        } catch (e) { console.error('[nk.jumpChest]', e); }
      }, 400);
      return true;
    } catch (e) { console.error('[nk.jumpChest]', e); return false; }
  },
  /** 浮窗点物品 → 回到箱子页按物品检索（返回 false = 物品 id 不合法） */
  searchItem: function (itemId) {
    try {
      const safe = String(itemId || '').replace(/[^A-Za-z0-9:_.\-]/g, '');
      if (!safe) return false;
      if (typeof switchTab === 'function') switchTab('chest');
      setTimeout(function () {
        try {
          const q = document.getElementById('isQ');
          if (q) { q.value = safe; itemSearch(safe); }
        } catch (e) { console.error('[nk.searchItem]', e); }
      }, 450);
      return true;
    } catch (e) { console.error('[nk.searchItem]', e); return false; }
  }
};
