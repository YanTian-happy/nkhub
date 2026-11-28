/* ==================== 百宝箱 ==================== */
let boxTool = null;

const TOOL_META = {
  phrases:  { title: '常用词组', hint: '点复制直接进剪贴板' },
  gemcalc:  { title: '宝石点数计算', hint: '按孔位记录宝石与点数，对照目标算差值' },
  geminlay: { title: '装备镶嵌数据表', hint: '填成品与垫子属性，判断哪些垫子必吞' },
  gemsim:   { title: '装备模拟', hint: '模拟宝石镶嵌：随机生成或自定义宝石，看它顶掉哪一颗、还是随机替换' },
  village:  { title: '玩家村庄查询', hint: '输入玩家 UID 与区服，查他在哪些村庄有贡献' },
  catalog:  { title: '奶块数据总览', hint: '建材 / 装备 / 炼金 / 植物……全物品按类浏览，点条目看详情' },
};

