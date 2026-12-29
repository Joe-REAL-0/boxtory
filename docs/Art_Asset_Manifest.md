# Boxtory 美术资产表（I 期 / Demo · 32px 网格）

> 配套规范：`docs/Art_Direction.md`（风格与像素工法，已同步 32 网格）、`docs/Singularity_Workshop_Design.md`（内容范围）、`docs/UI_Visual_Style.md`（HUD 几何）、`docs/Inspector_Layout.md`（详情页）。
>
> 全部 ID 直接沿用设计稿的物品 ID 与建筑名，**不借旧木材系命名**。
>
> **网格基准：1 格 = 32 × 32 艺术像素。** `FactoryBoard.CellSize` 为 32；当前建筑的帧尺寸等于占地，三级传送带图集仍为 `256×96`（8×3 个 32px 帧）。下文列出 I 期目标资产与帧数，当前实现见 §H。

---

## A. 交付口径

资产分三类，只有 A 类需要交付位图：

| 类别 | 定义 | 处理方式 |
| :--- | :--- | :--- |
| **A. 位图资产** | 建筑贴图、物品图标、功能性 UI 图标、字标 | 按本表交付 PNG + 图集 |
| **B. 代码绘制** | 面板、键帽、切角、进度条、四向端口图、端口灯、状态灯、准星、斜纹、虚影、粒子、奇点扭曲带 | **不出图**。美术只交付 §B 的尺寸与配色参数 |
| **C. 字体** | 世界内数字点阵字体、HUD 中文像素字体 | 字体随游戏分发，保留上游许可证 |

**总量**：A 类约 **165 张帧**，合 **30 张图集**；C 类包含世界内点阵字、HUD 比例与等宽字，以及符号回退字体。

---

## B. 全局规格（A 类通用）

| 项 | 规格 |
| :--- | :--- |
| 世界网格 | 1 格 = **32 × 32 px** 艺术空间，与 `CellSize = 32` 世界单位 1:1 |
| 内容让边公式 | 画布 = 占地像素（32·w × 32·h）；可画区 = **（32·w − 4）×（32·h − 4）**，四周各留 2px 透明，内部不按格分割、不留缝 |
| 单格设备（1×1） | 画布 32 × 32，可画区 **28 × 28** |
| 1×2 / 2×1 设备 | 画布 32 × 64 / 64 × 32，可画区 **28 × 60 / 60 × 28** |
| Lv.2 工厂盒（2×2） | 画布 64 × 64，可画区 **60 × 60**，一张整图不切四格 |
| 传送带 | 满幅 32 × 32，**不留边**（带面必须连续） |
| 物品图标 | **16 × 16**，内容占满 16×16 可画区；棋盘按 16 px 显示，UI 以 **2× 整数放大**到 32 px |
| 小图标 | 16 × 16（信用点、研究数据、状态徽记） |
| 描边 | 外轮廓 1px `#06090D`，闭合无断线 |
| 色数 | 单帧 ≤ 16 色（铁 ≤ 8 / 材质 ≤ 5 / 信号 ≤ 2 / 描边 1）；16px 物品 ≤ 14 色 |
| 光向 | 唯一 45° 左上；功能灯为唯一自发光 |
| 缩放 | 只允许整数倍；禁止 0.9、1.625 等非整数缩放。让边一律烘焙进贴图的透明像素，不在运行时缩放 |
| 导入 | `Filter = Nearest`、`Mipmaps = Off`、`Compress = Lossless`、Alpha 二值（世界层禁半透明） |
| 格式 | PNG-8（≤ 256 色）优先，含 alpha 二值 |
| 图集 | 横向条带或多行网格，**帧宽恒为 32 / 16 的整数倍**，不留内边距；代码按整格切分 |

**命名**：
- 建筑：`bldg_<kind>_<state>_<frame>.png`
- 物品：`item_<item_id>.png`
- UI：`ui_<name>.png` / `ui_<name>_<state>.png`
- 图集：`atlas_<家族>_<宽>x<高>.png`

---

## C. 建筑资产（20 个建造条目）

帧数按 `Art_Direction §7` 的"进度驱动 8 帧"：机器 = idle ×1 + work ×8 = **9 帧**（32 网格下 288 × 32）。下表"尺寸"一律指**画布/帧**，内容按 §B 让边 2px（单格 28 × 28）。

### C.1 加工设备与结算设备

| ID | 资产 | 尺寸 / 帧数 | 图集 | 状态说明 | 优先级 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `bldg_smelter` | 冶炼炉 | 32×32 × 9 | 288×32 | idle；work ×8（炉门热光脉动，40 刻/8 帧） | P0 |
| `bldg_processor` | 加工机 | 32×32 × 9 | 288×32 | idle；work ×8（工具滑架横移） | P1 |
| `bldg_assembler` | 组装机 | 32×32 × 2 | 64×32 | 占地 1×1；待机、工作 | P2 |
| `bldg_market` | 出售站 | 32×32 × 2 | 64×32 | idle；结算闪帧（价牌 1px 抖动） | P0 |
| `bldg_research_lab` | 研究站 | 64×32 × 9 | 576×32 | idle；work ×8（两侧弯折网格交替） | P3 |
| `bldg_packer` | 打包机 | 32×64 × 9 | 288×64 | idle；work ×8（活塞压实 + 束带收紧） | P3 |
| `bldg_unpacker` | 解包机 | 32×64 × 9 | 288×64 | idle；work ×8（铡刀下切） | P3 |
| `bldg_warehouse` | 仓库 | 32×32 × 2 | 64×32 | idle；入货闪帧 | P3 |
| `bldg_buyer` | 采购站 | 32×32 × 2 | 64×32 | idle；供货（投币槽灯亮帧） | P3 |

### C.2 资源箱（六种，共用骨架）

| ID | 资产 | 尺寸 / 帧数 | 说明 | 优先级 |
| :--- | :--- | :--- | :--- | :--- |
| `bldg_source_iron` | 铁矿石箱 | 32×32 × 2 | idle；取料（矿块 1px 下落帧）。矿脉冷银 | P0 |
| `bldg_source_copper` | 铜矿石箱 | 32×32 × 2 | 矿脉铜橙 + 氧化绿点 | P1 |
| `bldg_source_singularity` | 奇点原矿箱 | 32×32 × 2 | 斗内纯黑立方 + 四角青色隔离框 | P1 |
| `bldg_source_carbon` | 碳矿石箱 | 32×32 × 2 | 黑色层理、哑光 | P2 |
| `bldg_source_gold` | 金矿石箱 | 32×32 × 2 | 金色豆粒 | P2 |
| `bldg_source_silicon` | 硅矿石箱 | 32×32 × 2 | 偏白多棱碎石 | P2 |

> 六箱共用同一轮廓与四角铁包角，只差矿脉与斗内矿块。**先画一张骨架母版**，再换材质层。

### C.3 物流

| ID | 资产 | 尺寸 / 帧数 | 说明 | 优先级 |
| :--- | :--- | :--- | :--- | :--- |
| `atlas_belt_lv1` | 一级传送带 | 8×3 格，每格 **32×32**（**256×96**） | 24 个连接形态（直行 / 转角 ×2 / 汇合 / 分叉 / 交叉位）。**沿用现有尺寸与形态表，只重画** | P0 |
| `atlas_belt_lv2` | 二级传送带 | 256×96 | 同上，边条绿 `#7BC96F`（预留） | 预留 |
| `atlas_belt_lv3` | 三级传送带 | 256×96 | 同上，边条红 `#E8554A`（预留） | 预留 |
| `bldg_splitter` | 一级分流器 | 32×32 × 3 | idle；三向箭头点亮 ×3 | P0 |
| `bldg_crossing` | 一级交叉器 | 32×32 × 3 | idle；A 道帧；B 道帧 | P3 |

### C.4 工厂盒

| ID | 资产 | 尺寸 / 帧数 | 说明 | 优先级 |
| :--- | :--- | :--- | :--- | :--- |
| `bldg_box_lv1` | Lv.1 工厂盒 | 32×32 × 3 | idle；**单腔观察窗**；腔盖轻浮帧 | P2 |
| `bldg_box_lv2` | Lv.2 工厂盒 | 64×64 × 3 | idle；**双腔观察窗 + 中隔断**；双腔交替帧 | P3 |

> Lv.2 盒是 2×2，贴图 64×64 一张整图（不切四格）。端口按钮与灯条由代码叠加。

### C.5 叠加件

| ID | 资产 | 尺寸 | 说明 | 优先级 |
| :--- | :--- | :--- | :--- | :--- |
| — | 金属底座 | 32×32 × 1 | 逐格铺满，`S3` 底 + `S0` 1px 描边 | P0 |
| — | 端口灯条 | 12×4 × 1 | 铁外壳 + 中心灯 **6×2**，四角去 1px；入口/出口**由代码换色** | P0 |
| — | 运行状态灯 | 2×2 × 1 | 代码换色（绿/橙），单图即可 | P0 |
| — | 打包束带框 | 16×16 × 3 | 等级 0 无框；一级 1 pip；二级 2 pip（叠在物品图标上） | P3 |
| `ui_packing_box` | 打包外壳 | 16×16 × 1 | 可选：替代 `ItemInfo.cs` 的程序化装箱图 | P3 |

> C.5 是纯几何时留在代码里；美术交付 1 张参考图定像素，运行时代码绘制。

---

## D. 物品资产（36 种 · 16×16 PNG）

一套 **16×16 原生 PNG 图标**：棋盘 1:1 显示（半格），UI 以 2× 整数放大到 32。图集 **8 列 × 5 行 = 128×80**，按表序排布。图像以离线绘制的硬边像素构成；禁止 SVG 或引擎后渲染生成物品像素图。

| # | 资产 | 记忆点（详见 Art_Direction §6） | 优先级 |
| :--- | :--- | :--- | :--- |
| 1 | `item_iron_ore` | 灰岩块 + 冷银矿脉 | P1 |
| 2 | `item_copper_ore` | 岩块 + 橙矿脉 + 氧化绿 | P1 |
| 3 | `item_singularity_crystal` | 纯黑立方 + 冷边光 + 弯折线 | P1 |
| 4 | `item_carbon_ore` | 黑色层理片岩 | P2 |
| 5 | `item_gold_ore` | 岩块 + 金豆粒 ≤ 4 | P2 |
| 6 | `item_silicon_ore` | 偏白多棱碎石 | P2 |
| 7 | `item_iron_ingot` | 梯形锭 + 折边高光 | P1 |
| 8 | `item_copper_ingot` | 梯形锭 + 铜橙亮带 | P1 |
| 9 | `item_iron_plate` | 薄板 + 2px 折角 | P1 |
| 10 | `item_copper_wire` | 三圈绕组 + 短轴 | P1 |
| 11 | `item_singularity_wafer` | 45° 黑薄片 + 冷边 | P1 |
| 12 | `item_iron_rotor` | 4 槽铁芯 + 轴孔 | P2 |
| 13 | `item_copper_coil` | 空心绕组圆柱 | P2 |
| 14 | `item_electric_motor` | 圆柱壳 + 1px 轴 + 接线柱 | P2 |
| 15 | `item_singularity_plate` | 铁板 + 2×2 黑阵列 + 角夹 | P2 |
| 16 | `item_box_core` | 方壳 + 3×3 黑阵列 + 四点角夹（招牌图） | P2 |
| 17 | `item_box_housing` | 折边方壳 + 空腔 | P2 |
| 18 | `item_copper_heat_sink` | 5 片散热鳍 | P2 |
| 19 | `item_copper_foil` | 反卷一角的薄箔 | P2 |
| 20 | `item_graphite` | 哑光圆柱 + 同心环 | P2 |
| 21 | `item_singularity_battery` | 圆柱 + 侧窗黑立方 + 铜极帽 | P2 |
| 22 | `item_gold_ingot` | 短方块金锭 | P2 |
| 23 | `item_gold_contacts` | 4 根细金针 | P3 |
| 24 | `item_silicon_stock` | 不规则多面硅团 | P2 |
| 25 | `item_silicon_wafer` | 圆片 + 边缘缺口 | P2 |
| 26 | `item_etched_singularity_circuit` | 硅片 + 青蚀刻线 + 黑点 | P3 |
| 27 | `item_gravity_wave_transceiver` | 基座 + 黑立方 + 振子 + 弧波（招牌图） | P3 |
| 28 | `item_basic_control_board` | 板 + 金触点 + 细走线 | P3 |
| 29 | `item_refined_singularity_crystal` | 精炼后的纯黑立方 + 冷色棱线 | P1 |
| 30 | `item_industrial_diamond` | 多棱工业晶体与冷色切面 | P2 |
| 31 | `item_folding_engine` | 冷铁机壳、黑色腔室与双侧铜绕组 | P2 |
| 32 | `item_folding_engine_mk2` | 冷铁方壳、双层腔室与中央铜脊 | P2 |
| 33 | `item_engine_housing` | 铜鳍轮缘、中央轴孔与两侧黑色奇点薄片 | P2 |
| 34 | `item_opposed_crystal_core` | 铜质托座承接反向双晶 | P2 |
| 35 | `item_small_folding_engine` | 双侧绕组与中心奇点菱核 | P2 |
| 36 | `item_array_tuner` | 硅晶体与铜触点构成的铁壳调谐板 | P2 |

> 16px 是硬约束：三张招牌图（奇点原矿、盒芯、收发器）只能在 16×16 内做取舍，不允许出 32px 单独规格——否则 UI 2× 放大后与其余物品像素密度不一致。

---

## E. UI 资产

### E.1 需要位图

| ID | 资产 | 尺寸 | 用途 / 现状 | 优先级 |
| :--- | :--- | :--- | :--- | :--- |
| `ui_credit` | 信用点图标 | 16×16 | 替换 `assets/funds.svg`（`ProductionStockView.cs:277`）；不再是 `¥` | P0 |
| `ui_research_data` | 研究数据图标 | 16×16 | 替换 `assets/research_data.svg` | P2 |
| `ui_technode_<id>` | 科技树节点图标 ×10 | 32×32 | F0–F3 + R1/R-B1/R-B2/R-B3/R-B4/R2；优先复用建筑缩略图，只给 F0–F3、R-B4 单独出图 | P2 |
| `ui_badge_demo_complete` | Demo 结束徽记 | 64×64 | 设计稿 §5 收尾反馈 | P3 |
| `Logo.png` | BLUE GIANT 启动标志 | 128×160 | 保留四色与透明背景；启动时居中以最近邻放大两倍，闪动两次后进入主菜单 | 已实现 |
| `ui_logo_wordmark` | 字标 | 328×72 | 主菜单 BOXTORY 像素字标（`assets/ui/ui_logo_wordmark.svg`）；下方左侧为本地化副标题，右侧版本号读取 `project.godot` 的 `application/config/version` | 已实现 |
| `ui_menu_background` | 主菜单背景 | 1080×720 基准 | 代码绘制实验舱和约束台网格；`scene/prefab/menu/menu_singularity.tscn` 叠加旋转立方体 | 已实现 |
| `ui_app_icon` | 应用图标 | 256×256（导出 128/64/32） | 替换 `icon.svg`：黑盒 + 双腔观察窗 + 一点青 | P1 |
| `ui_glyph_sheet` | 功能字形表 | 16×16 × 8 | 暂停 / 播放 / 停止 / 时钟 / 播放-入口 / 返回 / 锁定 / 研究中 | P2 |

### E.2 明确不需要位图（代码绘制）

| 元素 | 实现依据 |
| :--- | :--- |
| 切角面板、遥测舱、建造坞、检查器 | `StyleManager.DrawChamferPanel` + StyleBox 参数 |
| `BuildCard` 整卡 | `_Draw`，图标引用 16px 物品图 / 32px 建筑图（2× 放大） |
| 键帽、快捷键图例 | `_Draw` + 像素字 |
| 二态方开关 | `assets/ui/toggles.tres`（只调参） |
| 物品格、配方条、搜索下拉 | 组合场景，图标引用 §D |
| 缓存槽、分格进度条、四向端口图 | `InspectorStockView` / `ProductionStockView` / `PortDiagram` |
| 棋盘准星、悬停框、拆除斜纹、待购虚影 | `FactoryBoard` 绘制 |
| 研究队列环形进度 | `GlobalResearchQueue` 绘制 |
| 奇点扭曲带、粒子 | 代码绘制（2px 粒子） |

---

## F. 字体

| 资产 | 规格 | 用途 |
| :--- | :--- | :--- |
| `font_pixel_5x7` | 点阵位图字体：数字 0–9，符号 `¥ ¤ × % : + - . /`，字号 **5×7**（32 网格下与 16px 物品同密度） | 世界内价牌、飘字、棋盘坐标 |
| `font_mono` | 缝合像素字体 12px 简体中文等宽版 | HUD 数值、键帽 |
| `font_cjk` | 缝合像素字体 12px 简体中文比例版 | 菜单、HUD、教程正文 |
| 符号回退 | DejaVu Sans Mono | 主字体未收录的数学、键盘符号 |

**待定**：货币符号 `¥` vs `¤`（见 §J）。

---

## G. 特效与贴花

| 项 | 交付方式 | 规格 |
| :--- | :--- | :--- |
| 熔炉热光 | `bldg_smelter` 帧内 | 4 帧脉动，`#F59440 → #FF5D52`，只用 2px 阶梯 |
| 加工碎屑 | 代码绘制 | 2×2 方形粒子，同材质色，寿命 ≤ 6 帧 |
| 奇点弯折网格 | 代码绘制 | 4px 范围弯折 **1px**（32 网格下从 2px 收窄），1px `SignalCyan` |
| 放置奇点类建筑预览带 | 代码绘制 | 同上 |
| 资金/扣费飘字 | 代码绘制 + `font_pixel_5x7` | 4 帧上飘 8px（32 网格下减半） |
| 拆除斜纹、非法斜纹 | 代码绘制 | 6px 间距 / 1px 线宽 |

**不需要**：烟雾、爆炸、光晕、镜头特效、屏幕后处理素材。

---

## H. 图集与目录布局

```
assets/
  art/
    buildings/
      bldg_smelter_288x32.png
      bldg_market_64x32.png
      bldg_packer_288x64.png
      bldg_box_lv2_192x64.png
    belts/
      atlas_belt_lv1_256x96.png
    items/
      atlas_items_128x64.png        # 28 图标，8×4，16px
    ui/
      ui_credit_16x16.png
      ui_glyph_sheet_128x16.png
      ui_logo_wordmark_480x128.png
      ui_app_icon_256x256.png
  fonts/
    font_pixel_5x7.fnt / .png
```

- `junction_states.png` uses a 12×3 grid for the 33 32×32 bitmap frames: crossing states occupy row 0 columns 0–8; splitter states occupy rows 1–2 and row 0 columns 9–11. Every input and output port has a baked directional arrow; runtime only crops a bitmap frame.
- 物品传送装置使用 `assets/machines/corridor_port.png`，单帧 32×32，不留透明边。棋盘和详情页直接使用同一张贴图，不叠加程序绘制的机身、轨道或指示灯。
- `processor.png` 与 `assembler.png` 为 64×32（待机、工作两张 32×32 帧）；六种资源箱为 32×32 单帧。物品原图位于 `assets/items/`（16×16）。
- 三级传送带保留 `assets/conveyors*.png` 的帧坐标，满幅绘制。旧 `assets/production.png` 已由独立设备贴图替换；`funds.svg`、`research_data.svg` 仍用于 HUD。

---

## I. 交付批次与验收

| 批次 | 内容 | 完成标准 |
| :--- | :--- | :--- |
| **B0 母版** | 32px 底座、端口灯条、状态灯、一张资源箱骨架、`ui_credit`、`font_pixel_5x7` | 开局三件套能摆上台面；32 网格像素坐标表锁定 |
| **B1 开局线** | 冶炼炉、铁矿石箱、出售站、一级传送带 24 格、一级分流器、铁锭/铜锭/铁板/铜线 | 铁矿箱→冶炼炉→出售站完整可跑，50% 缩略可辨 |
| **B2 装配线** | 加工机、铜/奇点箱、组装机、奇点薄片→盒芯全链、Lv.1 盒、`ui_app_icon` | 盒芯产出画面成立，招牌图评审通过 |
| **B3 科研段** | 研究站、碳/金/硅箱、石墨/金锭/硅料/硅片/蚀刻电路/收发器、研究数据图标、10 个科技节点图标 | F3 科研流程全程有图 |
| **B4 物流与盒** | 仓库、采购站、打包/解包、交叉器、Lv.2 盒（64×64）、打包束带框、结束徽记、字标、主菜单背景 | Demo 通关路径无占位图 |

每批跑 `Art_Direction §12` 清单 + 四项专项：

1. **让边检查**：所有设备内容按外轮廓 2px（1×1 = 28×28、1×2 = 28×60、2×1 = 60×28、2×2 = 60×60），内部无格缝；传送带满幅不留边。
2. **50% 缩略图**：全部建筑可辨。
3. **灰度**：冶炼炉 / 加工机 / 组装机可辨；铁 / 硅可辨。
4. **1:1 与 2× 截图**：棋盘 1:1 和 UI 2× 放大下，描边与灯条均无半像素毛边。

---

## J. 待定决策

| # | 问题 | 默认建议 |
| :--- | :--- | :--- |
| 1 | 货币符号 `¥` vs `¤` | 改 `¤`，字表保留 `¥` |
| 2 | C.5 底座/灯条是否出图 | 出 1 张参考图定像素，运行时代码绘制 |
| 3 | 科技树节点图标是否复用建筑缩略图 | 能复用的复用，只给 F0–F3、R-B4 单独出图 |
| 4 | 主菜单背景是否位图 | 可后置，先用代码绘制线稿版 |
| 5 | 物品打包等级框是否代码绘制 | 代码绘制（`ItemInfo` 已有程序化装箱图） |
| 6 | 二三级传送带图集是否现在就出 | 不出；Demo 只放一级，等级色已定 |
| 7 | 游戏内默认缩放 | 需程序确认：32 单位/格下，5×5 棋盘建议默认 4× 整数缩放 |
