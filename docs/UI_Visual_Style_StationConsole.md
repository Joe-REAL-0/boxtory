# Boxtory UI 视觉风格：Station Console（空间站工业控制台）

> 状态：视觉风格提案（v2）。取代旧版 Tactile Blueprint 的几何与材质部分；色板、字号、布局位置与全部玩法细则继续以 `docs/UI_Visual_Style.md` 与 `docs/Art_Direction.md` 为准。
> 本文只定义“界面长什么样、状态怎么画”。不描述布局流向与交互逻辑。

---

## 1. 定位

玩家操作的是一套**正在轨运行的空间站工业管理系统**的终端：调度页面、设备遥测、物料台账、维修开关。界面是系统的一部分，不是覆盖在游戏上的游戏皮肤。

三条硬规则：

1. **扁平**：没有凸起、没有厚度、没有渐变、没有投影、没有模糊。所有控件是一层平涂色面 + 1px 描边。
2. **描边表达结构**：控件方向、边界、状态都靠**线**区分，不靠阴影和倒角。按钮以描边制为主，实心填充是例外，只给主操作和“按下/选中”态。
3. **矩形就是矩形**：HUD 面板与控件一律 `0` 圆角、`0` 切角。切角不属于界面语言，只允许作为世界层的方向标记（四角准星、端口箭头、放置虚影），见 §8。

视觉印象对照：航空航天地面站的操作台、工业 HMI 触摸屏、值班控制室的台账窗口。克制、无装饰、读得快。

---

## 2. 与旧版规范的差异（迁移清单）

| 旧版（Tactile Blueprint） | 新版（Station Console） |
| :--- | :--- |
| 面板对角 `8px` 切角 / 键帽 `4px` 切角 | 全部取消，HUD 直角矩形 |
| 凸起键帽：`2px` 顶高光 + `2px` 底厚度，按下下沉 `2px` | 取消立体。按下改为**整块换色**（实心强调色 + 深色文字），不做位移 |
| 凹陷槽：`2px` 顶内影 + 1px 底边 | 取消内影。凹陷 = 更暗的纯色底 + 1px 结构描边 |
| Hover 时卡片上浮 `2px` | 不位移。仅描边点亮 + 底色提亮 |
| `DrawChamferPanel` 六/八边形绘制 | 面板与控件不再调用；世界层准星、端口箭头继续使用 |
| `BevelLight` / `BevelDark` 参与所有控件绘制 | 保留为色板常量，仅在**世界贴图**绘制中使用，HUD 不再引用 |

不迁移的内容：色板 Hex、信号色语义、字体与字号层级、HUD 模块位置、交互与动画时长。

---

## 3. 色彩规范

沿用 `StyleManager` 现有 Hex，不新增色相。新规则是**减少层级**：面板只有两层底（面板底、凹陷底），控件只有两种常态底。

### 3.1 底色（Surface）

| Token | Hex | 用途 |
| :--- | :--- | :--- |
| `BgCanvas` | `#0B1016` | 视口背景，深空底 |
| `SurfacePanel` | `#111821` | 面板底色，不透明；浮层允许 `96%` 不透明，其余一律实色 |
| `SurfaceRecessed` | `#0A0F15` | 凹陷区：图标槽、物品格、数值窗、进度条槽、输入框内底 |
| `SurfaceControl` | `#1A2430` | 控件常态底（旧名 `SurfaceKeycap`，含义不变，不再有“键帽”立体） |
| `SurfaceHover` | `#233142` | 指针悬停底 |
| `SurfaceActive` | `#162B30` | 已选中 + 中性强调态底（配 `SignalCyan` 描边） |

不新增第三层灰。需要再分层时用描边和 1px 分割线，不加底色。

### 3.2 线（Line）

| Token | Hex | 用法 |
| :--- | :--- | :--- |
| `OutlineHard` | `#06090D` | 面板最外 1px 轮廓，只用于压在棋盘/画面上方的悬浮面板 |
| `BorderStruct` | `#2B3B4E` | 面板内边框、控件常态描边、分割线 |
| `BorderStrong` | `#52657A`（`InkMuted`） | 悬停描边、次级按钮的常态描边、滚动条滑轨滑块 |
| `FocusRing` | `SignalCyan` `#3CE2C0` | 键盘焦点 2px 内描边，只给当前键盘焦点控件 |

线宽只有三档：`1px` 结构线，`2px` 激活/焦点/选中指示，`3px` 面板左缘状态脊线。不做 1.5px，不做发光描边。

### 3.3 信号色与文字（不改语义，只改“用在哪”）

| Token | Hex | HUD 用法 |
| :--- | :--- | :--- |
| `SignalCyan` | `#3CE2C0` | 建造模式、选中、合法、激活 Tab 下划线、键盘焦点 |
| `SignalAmber` | `#F5B942` | 资金、价格、输入、缓存工作、科研库存满 |
| `SignalCoral` | `#FF5D52` | 拆除模式、非法、超支、错误、破坏性操作 |
| `ToggleBlue` | `#499DFF` | 二态开关的实心方块（预算外，沿用旧规范） |
| `InkPrimary` | `#ECF2F8` | 标题、设备名、主体文本 |
| `InkSecondary` | `#8FA3B8` | 字段名、未选中标签、次级说明 |
| `InkMuted` | `#52657A` | 快捷键说明、占位符、禁用文字 |

信号色只用于**状态**。装饰色块、图标底色不算状态，禁止使用信号色。整屏信号色面积仍不超过 10%。

**描边色的语义绑定**（核心规则）：

- 常态描边永远是灰（`BorderStruct` / `BorderStrong`）。彩色描边只在控件的**语义状态**下出现。
- 同一控件只出现一种彩色描边。危险按钮悬停时是珊瑚描边，不再叠青色焦点。
- 实心填充只允许：主操作按钮（`SignalCyan` 底）、按下态、选中态。普通按钮永不实心填充。

---

## 4. 形状、间距与描边体系

### 4.1 形状

- 所有 HUD 面板、按钮、输入框、进度条、标签、弹窗：**直角矩形**，`0` 圆角、`0` 切角。
- 唯一允许的例外：世界层棋盘准星是四角 L 型准星（见 §8）；世界层的圆形只出现在包装轮次与传送带方向箭头，与 HUD 无关。
- 警告斜纹、分割线、下划线都是纯 1px/2px 直线，不做曲线端帽。

### 4.2 描边位置

- 面板外轮廓 `1px OutlineHard`；内层结构边 `1px BorderStruct`，与面板内边距对齐。
- 控件描边画在控件矩形边界上（`1px` 内描边，不出界），避免与相邻控件 1px 错位重叠。
- 选中/焦点用 `2px`，内缩 2px 绘制，和 1px 常态描边共存时把常态描边盖掉，不叠加变色。
- 相邻同类控件并排（分类 Tab、快捷键图例）间距 `2px`，中间只出现一条线。

### 4.3 间距

`4px` 基准栅格：`4 / 8 / 12 / 16 / 24`。面板内边距 `12px`；区块间距 `12px`；行高：主 `28px`、紧凑 `24px`、面板页眉 `32px`。控件高度 = 行高，不以内容撑高。

---

## 5. 控件规范

所有控件按同一状态模型绘制。

### 5.1 按钮（描边为主）

| 状态 | 底 | 描边 | 文字 |
| :--- | :--- | :--- | :--- |
| 常态 | `SurfaceControl` | `1px BorderStruct` | `InkPrimary` |
| 悬停 | `SurfaceHover` | `1px BorderStrong` | `InkPrimary` |
| 按下 | `SignalCyan` | `1px SignalCyan` | `#06131A`（深墨） |
| 选中 / 开关开 | `SurfaceActive` | `1px SignalCyan` | `SignalCyan` |
| 键盘焦点 | 同常态 | 内缩 `2px FocusRing` | 同常态 |
| 禁用 | `SurfacePanel` | `1px BorderStruct`（保持可见） | `InkMuted` |

- 按钮按下只有换色，位移 `0`。
- **主操作**：每块面板最多 1 个，常态即 `SignalCyan` 实心底 + 深墨文字；悬停描边 `InkPrimary`。不是每个按钮都主操作，其余全描边。
- **危险操作**：常态 `SignalCoral` 文字 + `SignalCoral` 描边 + `SurfacePanel` 底，悬停底色 `SignalCoralBacking`；按下实心珊瑚底 + 深墨文字。破坏性确认按钮才用。
- **次级按钮**：无底（透出面板底），`1px BorderStrong`，文字 `InkSecondary`。
- 尺寸：标准高 `28px`，紧凑 `24px`，大号 `36px`；水平内边距 `10px`，图标按钮为正方形（`28×28`）。
- 图标按钮只有图标与描边，不加底色块。图标颜色跟随文字色。

### 5.2 标签页

- 无外框，靠 `2px` 底部下划线表示激活：激活 `SignalCyan` 下划线 + `InkPrimary` 文字；未激活 `InkSecondary` 文字、无下划线、悬停描边仅一条 `1px BorderStrong` 底线。
- 不加切角、不加梯形外框。

### 5.3 二态开关

- 直角 `16×16` 方框，`1px BorderStruct` 描边，`SurfaceRecessed` 底。
- 开：内嵌 `8×8` `ToggleBlue` 实心方块，描边 `ToggleBlue`。关：空。
- 只用于设置与采购多选行；方向图的纵向发货开关沿用。

### 5.4 物品格 / 数值窗（凹陷）

- `SurfaceRecessed` 底 + `1px BorderStruct` 描边；悬停描边 `BorderStrong`；已选槽描边改用其语义色 2px（如 `SignalCyan`）。
- 空槽保留固定尺寸，不塌缩。
- 数值窗（资金、容量）用 `SurfaceRecessed` 底 + `1px BorderStruct`，无内影。

### 5.5 进度条

- 槽：`SurfaceRecessed` 底 + `1px BorderStruct`，高 `6px`。
- 填充：纯色平涂，`SignalCyan`（常规）或 `SignalAmber`（科研/缓存）。满格不加重描边，只保留原色。
- 无渐变、无条纹动效。

### 5.6 列表行 / 详情条目

- 行高 `24px`，行间 `1px BorderStruct` 分割线；悬停底 `SurfaceHover`，无整行外框。
- 选中行：`SurfaceActive` 底 + 左缘 `3px SignalCyan` 脊线；不再加外框。
- 表头文字 `InkSecondary`，值 `InkPrimary`；数值右对齐，使用等宽字体。

### 5.7 面板页眉

- 高 `32px`，`1px BorderStruct` 底部分割线。
- 左侧 `3px SignalCyan` 状态脊线贯穿页眉高度；标题 `TitlePanel`；右侧状态文字 `InkSecondary`。
- 不画标题装饰块、不画角标。

### 5.8 提示框与下拉面板

- `SurfacePanel` 底 + `1px OutlineHard` + 内 `1px BorderStruct`，直角。
- 提示框标题与正文之间 `1px BorderStruct` 分割线。
- 下拉选项悬停 `SurfaceHover`；当前项 `SurfaceActive` 底 + `1px SignalCyan` 描边。

### 5.9 滚动条

- 滑轨 `SurfaceRecessed`，滑块 `BorderStrong`，均为直角实心条，无圆角端点；悬停滑块变 `InkSecondary`。

### 5.10 快捷键帽

- 键帽 = 小矩形框：`SurfaceControl` 底、`1px BorderStrong` 描边、等宽字体、`2px` 水平内边距。
- 不加厚度、不加阴影、不加底部第二条线。对应模式激活时描边与文字换成该模式信号色。

---

## 6. 禁则

- 禁圆角、禁切角（HUD 内）。面板、按钮、标签、弹窗、Tab 全部直角。
- 禁渐变、禁模糊、禁投影、禁内发光、禁半透明叠色做阴影。
- 禁凸起/凹陷立体、禁按下位移。
- 禁装饰性信号色、禁彩色图标底。
- 禁整卡变灰表示不可用；不可用只用文字/描边降级（`InkMuted` + `BorderStruct`），图标保持原色。
- 禁文字压在未加深的图片或棋盘上；悬浮面板必须有底 + `OutlineHard` 轮廓。
- 禁 2px 以下的线、禁非整数像素坐标、禁亚像素描边。

---

## 7. 字体与排版（沿用）

字体、字号层级、等宽规则与旧规范一致：

| 层级 | 字号 | 颜色 |
| :--- | :--- | :--- |
| `DataHero` | 20 Bold Mono | `SignalAmber` |
| `TitlePanel` | 15 Bold | `InkPrimary` |
| `LabelControl` | 13 Medium | `InkPrimary` |
| `BodyMeta` | 12 Regular | `InkSecondary` |
| `MicroTag` | 11 Bold Mono | `InkMuted` / 语义色 |

排版差异：不再用“并排双行小标签”堆字段时，用 §5.6 的分割线行；数值一律等宽右对齐。

---

## 8. 世界层与 HUD 的边界

- 棋盘、建筑贴图、端口灯、准星仍按 `docs/Art_Direction.md`：四角 L 型准星、端口箭头、放置虚影都属于**世界内容**，保持旧的像素与 2px 阶梯工法。
- HUD 不复制世界的立体感与切角。界面与世界只共享**色板与信号色语义**，不共享“键帽厚度”。
- `StyleManager.BevelLight` / `BevelDark` / `DrawChamferPanel` 仅保留给世界贴图与准星工具；新 HUD 代码不得调用。

---

## 9. 动效

保持旧版“短促、机械”原则，但只允许**颜色与透明度**变化，不允许位移：

- 悬停/按下：颜色切换 `80ms`，无缓动曲线或 `Quart Out` 均可。
- 面板显隐：不透明度 `110ms`；不出滑入位移。
- 焦点出现：描边立刻出现，不做脉冲。
- 经济跳字：数字颜色白→琥珀 `120ms`，槽位描边闪 `SignalCoral` 表示扣费失败；不抖动位移。

---

## 10. 落地映射

`scripts/manager/StyleManager.cs` 现有颜色常量全部保留，仅调整绘制函数：

1. 新增 `DrawFlatPanel(canvas, rect, fill, border, outerOutline?)`：直角矩形，`1px` 描边。
2. 新增 `DrawOutlinedButton(canvas, rect, state)`：按 §5.1 状态表切换底/描边/文字色，位移永远为 0。
3. `DrawChamferPanel` 与新 HUD 解耦，标注为 world-only。
4. `StyleManager` 不再为 HUD 返回 bevel 色；如果 HUD 里还有直接读取 `BevelLight`/`BevelDark` 的调用点，改为 `BorderStruct` / `SurfaceRecessed`。
5. 既有 `SurfaceKeycap` 名称保留，语义按 `SurfaceControl`（无立体键帽）解释；不重命名以免大面积改动。

实施顺序：

1. 全局面板与页眉（`GlobalSessionUI` 顶栏、菜单）。
2. 检查器与建造坞（`WorkshopHud`、`BuildCard`）。
3. 下拉、物品格、开关、滚动条（`SearchDropdown`、`ItemInfo`、`StyleManager`）。
4. 一次性清理 HUD 内的 `DrawChamferPanel` 与 bevel 调用。
