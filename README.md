# OC2 SyncPatch

面向私人联机场景的坐标同步机制研究插件：默认完全按原版运行并只读监测，检测到客机反复回弹才临时介入（客机跳过原版纠正、主机以有界平滑跟随客机位置），稳定后交还；独立实现，开源发布。

> **安装要求：主机必须安装（权威切换与平滑跟随发生在主机侧）；客机自愿安装，谁装谁受益。** 未安装的客机保持原版同步行为，但看到的他人位置与已安装者一致。主机未安装时插件不会启用，房间退回原版行为。
>
> **版本要求：主机必须使用当前 v0.1.5（协议 v4），客机建议一并更新到 v0.1.5。** v0.1.5 仍用协议 v4，可与 v0.1.3 / v0.1.4 报文互通，但平滑跟随与携带物品同步均在主机侧，主机不更新则不会生效；与 v0.1.2 及更早版本不互通（异版本包直接丢弃，握手失败显示红色「监测中」，日志限流提示「丢弃异版本包 vX」）。

## 范围

- 目标现象：主机权威架构下，客机移动已被网络延迟/丢包打断，主机仍以旧位置纠正客机，表现为“往前走一步又被拉回”。
- v0.1.3 起采用**按需介入**，v0.1.5 补齐位置与投掷/放置起点：默认完全按原版运行并只读监测，检测到客机反复回弹才临时介入；介入期客机跳过原版纠正，主机在物理帧按有界平滑跟随客机上报位置与朝向（不直接改速度、不硬贴，曲线连续），使主机看客机位置对得上；投掷/放置判定时主机临时借用客机按下瞬间位姿，并同步移动携带物品本体与物理容器，原版事件返回后角色还原、仍携带的物品一并还原、已投出/放下的物品留在事件位姿；稳定后自动交还；仅当跟随后的残差 >1.5m 持续 ≥3 秒这类无法自行收敛的偏差才由主机看门狗兜底撤销干预。**仅改玩家位姿同步，不改分数、配方、工序、操作速度与物品判定逻辑。**
- 运行形态：BepInEx 5 x86 插件，Windows PC，Steam 版 Overcooked! 2（Unity 2017.4.8f1 / Mono）。
- 功能开关：默认关闭补丁；只在显式开启后工作；关闭时行为与原版一致。开启后配置页为中文 7 组（含「按需介入」阈值与「常开模式」），状态徽标三态：黄未开启 / 青蓝监测中 / 绿干预中（降级时显示监测中但变红）。

## 配置项一览

配置文件：`Overcooked! 2\BepInEx\config\com.senn.oc2.syncpatch.cfg`（首次运行后生成）。补丁默认关闭。
用配置管理器（F1 面板）修改**即时生效**；直接编辑磁盘 `.cfg` 后需**重启游戏**才读到新值（BepInEx 5 不监听文件变化）。
「取值」列括号内为代码实际夹取/生效范围，填入越界值时按范围处理、不会报错，但建议保持在给定区间。
旧英文段（`General` / `Diagnostics` / `Handshake` / `Coord` / `Handover` / `Safety` / `Probe` / `FallbackSmooth` / `StatusHud`）首次加载自动迁移到对应中文键并移除，旧中文遗留键也会清理。

### 基础

| 配置项 | 默认 | 取值 | 作用 |
|---|---|---|---|
| 启用补丁 | `false` | `true` / `false` | 总开关。关闭时完全按原版运行，徽标黄色「未开启」；开启后接入通道并按所选模式工作。 |

### 诊断

| 配置项 | 默认 | 取值 | 作用 |
|---|---|---|---|
| 启用诊断 | `true` | `true` / `false` | 本地日志记录连接、角色与异常信息的总开关，不改游戏行为。 |
| 详细日志 | `false` | `true` / `false` | 输出高频调试日志（收发、握手细节），排查问题时临时打开。 |
| 输出诊断表 | `true` | `true` / `false` | 写 `BepInEx/diagnostics.csv`（事件与偏差采样，不记坐标绝对值）。 |
| 诊断表最大行数 | `5000` | 整数（≥100，<100 按 100） | CSV 保留的最近行数，超出后整文件重写为最近 N 行。 |
| 交互延迟探针 | `true` | `true` / `false` | 只读统计「按键 → 客机状态机生效」耗时，写 `probe_client` / `probe_host`；受「启用诊断」「输出诊断表」约束。 |

### 连接

| 配置项 | 默认 | 取值 | 作用 |
|---|---|---|---|
| 心跳间隔（秒） | `1` | 秒（≥0.1） | 未握手时发送 `hello`、已握手后发送心跳的频率。 |
| 心跳超时（秒） | `3` | 秒（≥1） | 超过该时间未收到应答即判链路失效：客机回退原版纠正并转红，主机清除该用户就绪/干预状态。 |
| 实体重识别间隔（秒） | `1` | 秒（≥0.2） | 重新识别本地厨师实体的间隔；换关/换房后自动重置握手并重新识别。 |
| 坐标上报频率（Hz） | `10` | 2–30（越界夹取） | **干预期内**位置+朝向上报频率；非干预期不发坐标包。投掷/放置瞬间的事件姿态包不受此限（最小间隔 50ms）。 |

### 同步与保护

| 配置项 | 默认 | 取值 | 作用 |
|---|---|---|---|
| 事件姿态最大借用距离（米） | `6` | 米（≥0.1） | 主机处理原版 `OnChefEvent` 前临时借用客机事件瞬间姿态（含携带物品容器）的最大距离；超过则该次不借用、保留原版输入。旧配置中仍为 `2.5` 的值会自动迁移为 `6`。 |
| 熔断次数 | `8` | 整数（≥1） | 熔断窗口内异常次数达到该值，自动暂停介入、退回原版并转红。 |
| 熔断窗口（秒） | `60` | 秒（≥1） | 异常计数的时间窗口；滑过后自动恢复。 |

### 按需介入

| 配置项 | 默认 | 取值 | 作用 |
|---|---|---|---|
| 常开模式 | `false` | `true` / `false` | `false`=按需模式（默认，平时原版运行，检测到反复回弹才临时介入并交还）；`true`=握手后一直保持干预期，被撤销后冷却结束自动重新介入（用于对照与验证曲线）。 |
| 主机跟随半衰期（毫秒） | `80` | 10–500（越界夹取） | 干预期主机按指数趋近跟随客机上报坐标的平滑半衰期；越小跟得越紧，越大曲线越缓。主机只在物理帧用 `MovePosition/MoveRotation` 写入，不直接改速度。 |
| 主机跟随最高速度（米/秒） | `6` | 0.5–20（越界夹取） | 干预期主机跟随客机位置的最高移动速度，避免位置突变被瞬间拉过去。 |
| 触发窗口（秒） | `2` | 秒（≥0.2） | 按需模式统计纠偏次数的滑动时间窗口。 |
| 触发次数 | `3` | 整数（≥1） | 窗口内达到阈值的纠偏达到该次数后开始干预。 |
| 单次纠偏阈值（米） | `0.25` | 米（≥0.01） | 只有单次纠偏距离 ≥ 该值才计入触发次数。 |
| 触发冷却（秒） | `5` | 秒（≥0） | 交还或撤销后，该时长内不重新触发干预。 |
| 最短介入（秒） | `3` | 秒（≥0） | 按需模式一次干预至少持续该时长，避免刚进入就交还。 |
| 交还稳定时长（秒） | `2` | 秒（≥0.2） | 原版若未跳过会产生的纠偏量连续 ≤「交还纠偏阈值」达到该时长，才交还原版。 |
| 交还纠偏阈值（米） | `0.15` | 米（≥0.01） | 交还判定使用的纠偏量上限（越小越晚交还）。 |
| 漂移硬上限（米） | `1.5` | 米（≥0.1） | 看门狗兜底：主机**跟随后**位置与客机上报位置偏差超过该值并持续「漂移超限时长」→ 撤销干预（`reason=hard`）。阈值沿用 v0.1.4，先实测再调。 |
| 漂移超限时长（秒） | `3` | 秒（≥0.1） | 超过漂移硬上限需持续的时长，之后撤销干预并通知客机恢复原版纠正。 |

### 兜底平滑

| 配置项 | 默认 | 取值 | 作用 |
|---|---|---|---|
| 启用兜底平滑 | `false` | `true` / `false` | 客机在**未处于干预期**（监测期 / 降级期）时的表现层兜底平滑；仅临时偏移模型画面，不写物理与位置，主机不启用。 |
| 最大视觉偏移（米） | `0.38` | 0.05–0.65（越界夹取） | 兜底平滑允许的最大画面偏移量。 |
| 偏移半衰期（毫秒） | `36` | 毫秒（≥5） | 兜底偏移回正的快慢，数值越小恢复越快。 |

### 状态徽标

| 配置项 | 默认 | 取值 | 作用 |
|---|---|---|---|
| 字体大小 | `14` | 整数 8–36（越界夹取） | 左下角状态文字字号。 |
| 背景透明度 | `0` | 0–1（越界夹取） | 文字底色透明度；`0` 为纯文字无底色。 |
| 水平偏移（像素） | `20` | 像素（≥0） | 文字距屏幕左边的偏移。 |
| 垂直偏移（像素） | `20` | 像素（≥0） | 文字距屏幕底边的偏移。 |
| 始终显示 | `true` | `true` / `false` | `true` 常驻显示；`false` 仅在状态变化后显示数秒。 |
| 状态变化显示秒数 | `3` | 秒（≥0.5） | 「始终显示」关闭时，状态变化后保持可见的秒数。 |

## 构建

源码与构建说明见 `src/SyncPatchOC2/README.md`。编译基线：net35 + `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3，Unity 程序集引用 `<Private>false</Private>`。

## 测试

实测步骤与预期见 `docs/test-card.md`；勾选式验收清单见 `docs/test-checklist.md`；v0.1.5 改动说明见 `docs/changelog-v0.1.5.md`（v0.1.4 见 `docs/changelog-v0.1.4.md`，v0.1.3 见 `docs/changelog-v0.1.3.md`）。

## Disclaimer

This project is an independent, non-commercial research implementation for private/local use.
It changes how player positions and carried-item event poses are synchronised, using on-demand
intervention: the game runs vanilla by default and the plugin only temporarily takes over when
repeated rubber-banding is detected, smoothly following the reporting client's position while
intervening and handing control back once stable. The host must install the plugin; client
installation is optional — clients without it keep vanilla synchronisation for their own chef but
still see consistent positions from other players. Participants should be informed about the change.
It is not affiliated with, endorsed by, or connected to Team17 Limited or Ghost Town Games Ltd.
All game names, code, and assets remain the property of their respective copyright holders.
Modifying the game client may violate the game's End User License Agreement; any account or
compatibility risk is borne by the user. The plugin does not guarantee compatibility with public
multiplayer lobbies.
