# 实测测试卡（v0.1.8 · 协议 v4）

> 目的：两台机器完成一次有据可查的实测，验证「按需介入 + 干预期主机平滑跟随 + 强制位移回退 + 事件物品精确位姿/松手速度继承」是否成立
> （默认原版曲线，检测到反复回弹才临时介入、稳定即交还；干预期主机位置能跟上客机，投掷/放置/松手从客机按下位置与速度出手；重生/大炮/传送门不被拉回；连续操作不丢第二个投掷），
> 并为后续对照收集基线。
> 用法：照 §1 顺序执行、对照 §2 查 CSV、按 §3 判定、用 §4 回填结果。
> 原始文件（CSV / 日志 / 记录）**只存 `local/measurements/`，不上传仓库**（已被 `.gitignore` 排除）。

## 0. 准备

| 项 | 要求 |
|---|---|
| 机器 | 两台 Windows PC（主机=Host，客机=Client），Steam 正版 Overcooked! 2，**版本一致** |
| 依赖 | 两台均装 BepInEx 5 x86；**两台均使用 v0.1.8（协议 v4）**（v0.1.8 与 v0.1.3–v0.1.7 报文兼容，但强制位移回退/插值/精确物品位姿/松手速度继承/修正后的按需触发需两端 v0.1.8；与 v0.1.2 及更早不互通）；产物置于 `Overcooked! 2\BepInEx\plugins\SyncPatchOC2\SyncPatchOC2.dll`（BepInEx 会递归加载 plugins 子目录） |
| 配置 | `Overcooked! 2\BepInEx\config\com.senn.oc2.syncpatch.cfg`（首次启动后自动生成） |
| 对时 | 两机系统时间同步（NTP 或手动），误差 < 1 秒；否则跨机时间线对不上 |
| 网络 | 默认真实网络；T4 延迟注入需要限速工具（可选，本机不强制） |

**启动自检**（每台机各做一次）
1. 清掉旧 `BepInEx\diagnostics.csv`（重命名归档）。
2. 启动游戏到主菜单，徽标左下角出现黄色 `SyncPatch 未开启`（默认配置）。
3. 看 `BepInEx\LogOutput.log` 含 `[SyncPatchOC2] v0.1.8 已加载`（两台均须 v0.1.8；与 v0.1.2 及更早不互通，旧包会直接丢弃并记 `version_dropped`）。
4. 确认 `com.senn.oc2.syncpatch.cfg` 已生成且含 基础 / 诊断 / 连接 / 同步与保护 / 按需介入 / 兜底平滑 / 状态徽标 七段中文配置（`连接 → 坐标上报频率（Hz）` 默认 10，`同步与保护 → 事件姿态最大借用距离（米）` 默认 6，`按需介入` 中 `常开模式` 默认 false、`主机跟随半衰期（毫秒）` 80、`主机跟随最高速度（米/秒）` 6、`主机跟随转向限速（度/秒）` 720、`强制位移判定距离（米）` 3、`强制位移回退保持（秒）` 2，**不再有** `主机副本追走（实验）` / `追走最大距离（米）` / `追走停止距离（米）`）；旧英文段与旧中文遗留键会按文件原文迁移取值（旧键行作为无害 orphan 保留）。

**A/B 对照与测试配置**
- 原版基线组（T0）：`基础 → 启用补丁=false`（默认），跑一局记录体感。
- 按需补丁组（T1–T6 默认）：两台都改 `基础 → 启用补丁=true`，其余保持默认
  （常开模式=false、主机跟随半衰期 80ms、主机跟随最高速度 6m/s、主机跟随转向限速 720°/s、强制位移判定距离 3m、强制位移回退保持 2s、
  触发窗口 2s、触发次数 3、单次纠偏阈值 0.25m、
  单次冷却 5s、最短介入 3s、交还稳定时长 2s、交还纠偏阈值 0.15m、漂移硬上限 1.5m、漂移超限时长 3s）。
- 常开对照组（T3c）：两台都改 `按需介入 → 常开模式=true`，握手后立刻持续干预，用于**验证各视角曲线全程平滑**。
- **切换方式**：用配置管理器（F1 面板）改开关/阈值，运行中即时生效、无需重启（打开 `启用补丁` 即重置握手并接入，关闭即放行原版）；
  若直接编辑磁盘 cfg 文件，仍需重启两台游戏才能读到（BepInEx 5 不监听磁盘 cfg 变化）。
- 原版组也可以直接"不装插件"或只用默认关补丁；注意：**补丁关时不接入通道、不产生同步类 CSV 事件**，
  原版基线只能靠人工观察与游戏日志，这是已知缺口。

## 1. 场景步骤

| # | 场景 | 操作 | 预期 | 通过标准 |
|---|---|---|---|---|
| T0 | 原版基线（A/B 用） | 关补丁，主客双人进一关跑 5–10 分钟；客机在"走一步被拉回"时记下次数/时间点 | 客机周期性被纠正回退、位置顿挫 | 记录到至少 1 次可复现的回弹（或 0 次，则记"原版未复现"，同样是有效结论）；只记人工观察 |
| T1 | 启动冒烟 | 两机改 `基础 → 启用补丁=true`；单人启动到主菜单 | 徽标**红字 `监测中`**（补丁已开但通道未就绪/未接通主机 = 降级）；日志有"补丁开关已开启" | 徽标颜色/文案正确、cfg 被读取、无异常日志 |
| T2 | 建房/加入握手 | 主机建私人房、客机加入；两人进 1-1（默认按需模式） | 主机通道就绪后 `监测中`（青蓝）；客机进房握手前红字 `监测中`，收到 `ack` 后转 `监测中`（青蓝）；两台 CSV 出现 `payload_registered`、`ack` | 握手完成 ≤2 秒；两侧均为青蓝 `监测中`（未到触发条件不转绿、无常驻 `coord`） |
| T3a | 按需模式正常对局 | 默认配置，同房连打 15 分钟（跨 2–3 关，含死亡重生）；客机遇到回弹时留意徽标，主机同时留意客机位置是否跟得上 | 平时按原版运行（`监测中` 青蓝）；连续回弹达到触发条件后转 `干预中`（绿）、期间客机不回弹，主机看客机位置能平滑跟上；趋于稳定后交还回 `监测中`（青蓝）；CSV 出现 `intervene_start reason=trigger` / `intervene_end reason=handover|idle` | 触发后干预期客机体感 0 回弹；主机视角客机位置对得上且平滑无台阶；交还后回到原版；`idle`/`handover` 成对；死亡重生后未被拽回；不出现 `drift_revoke reason=hard`（正常网络下） |
| T3b | 投掷/放置起点与落点（干预期） | 在 T3a 或 T3c 的**干预中**状态，客机持物朝目标放置 5 次、投掷 5 次，含走动中与转身瞬间各若干；主机观察物品**出手位置**、落点与方向 | 物品从客机按下瞬间的位置/朝向出手，落点/方向与客机按下瞬间一致；主机 CSV 出现 `event_pose` 与 `event_result` 行，`event_pose` detail=`action=Place|Throw|Take;matched=event|none;applied=1|0;item=exact|rigid|none;vel=0|1;lag_ms=...`，`event_result` detail=`action=...;held=1|0` | 不再出现明显的从主机旧位置飞出/闪到别桌/左右方向偏；`matched=event` 为主，`applied=1` 占绝大多数，`item=exact` 为主；`event_result` 的 `held=0`（成功脱离）为主 |
| T3c | 常开模式曲线对照 | 两台改 `按需介入 → 常开模式=true`（可运行中 F1 切换），重开一局跑 10 分钟 | 握手后客机立即 `干预中`（绿），主机收到首个 `coord` 后也 `干预中`；主机在物理帧按半衰期 80ms、最高 6m/s、转向 720°/s 平滑跟客机上报位置/朝向，跟随期间刚体插值开启 | 全程两侧绿 `干预中`；**客机自身视角、主机看客机、其他视角的移动曲线均平滑无台阶/不闪现**，主机看客机转向不甩头，且主机看客机位置与客机一致；CSV 无 `converged*` 旧事件，`residual` 2Hz 有基线；`intervene_start reason=always_on` |
| T4 | 延迟注入（可选，R1 输入） | 客机侧限速/加延迟：100ms → 150ms → 200ms，每档 5 分钟（各在常开或按需触发后记录） | 仍应无回弹/无台阶，主机看客机位置能平滑跟上；记录各档 `residual` 与 `rtt` 分布 | 每档结束时 `residual` p50/p95、`rtt` p50 有记录；`ack_timeout` 不因延迟高（<200ms）而出现 |
| T5 | 断网 5 秒（降级） | 对局中让客机断网 5 秒（拔网线/防火墙临时拦截/丢包工具 100% 丢 5 秒）后恢复；若整局被 Steam 踢出也有效，记录即可 | 主机侧出现 `heartbeat_timeout`（及该用户的 `intervene_end reason=timeout`）或客机 `ack_timeout`，徽标转红 `监测中`；恢复后重新握手回青蓝（或再次触发转绿） | 降级可观测、有记录；若游戏掉线则记为"Steam 先断，结论受限" |
| T6 | 换关/切场景 | 打完一关结算进入下一关 | 客机 CSV 出现 `entity_changed`（`old=` 旧 ID）；重新 `ack`；若在干预中另记 `intervene_end reason=entity_changed`；徽标短暂红后回青蓝/按需转绿 | 新关进关后 3 秒内链路恢复；无 `coord_rejected`/`align_failed` 暴增 |
| T7 | 漂移看门狗验证（可选） | 常开模式下临时调低 `按需介入 → 漂移硬上限（米）`=0.1、`漂移超限时长（秒）`=0.2（或注入较强延迟/丢包制造持续偏差），观察 CSV 与徽标 | 主机记 `drift_revoke`（detail 含 `reason=hard;residual=...;rtt_ms=...;hard_s=...;user=...`），下发 `Ack(Ready=false)`；客机 `intervene_end reason=revoked`，转回青蓝 `监测中` 并恢复原版纠正；冷却后常开会自动重新介入 | 撤销/恢复链路可观测；2 秒撤销窗口内主机停止跟随；结束后记得改回 1.5 / 3 |
| T8 | 强制位移回退（干预期） | 常开模式（或按需已触发）下：客机让厨师死亡重生 2 次、上大炮发射 2 次、进传送门 2 次（关卡需有相应机关；无大炮/传送门则至少做重生，并注明）；主机同时观察客机角色是否被拉回 | 重生/大炮/传送门后角色按原版落点出现，**不被跟随拽回旧位置**；主机 CSV 记 `drift_revoke`（detail=`reason=forced_move;trigger=respawn|kinematic|control_disabled|jump;...;hold_s=2.0;...`），客机 CSV 记 `forced_move`（detail 含 `reason=forced_move;trigger=...`）；撤销/抑制窗口约 2 秒后恢复按需/常开；正常散步对局不应出现 `forced_move` | 重置点/落点正确、无回弹；`drift_revoke reason=forced_move` 与 `forced_move` 成对出现、`trigger` 合理；2 秒内无干预重启 |
| T9 | 连续投掷 / 走路松手（v0.1.7 回归项） | 干预期（T3a 触发后或常开）客机：① 连续快速投掷 8–10 次（拿一个丢一个，间隔尽量短，含对台面/对远处）；② 走动中按松手（无目标自由放下）8–10 次；③ 走动中朝台面放置 5 次；主机与客机同时观察物品是否都出手、放下的物品是否被甩出而不是落原地 | ① 每次投掷都出手，第二件及以后不出现"丢不出去/留在手里"；② 走动中松手的物品沿行走方向被甩出一段后落地（不是落在原地）；③ 放置到台面的物品正常吸附；主机 CSV 有对应 `event_pose`（`matched=event`、`vel=1` 居多）与 `event_result`（投掷/松手后 `held=0`） | 连续投掷无丢失；松手物品有明显前冲；若某次失败，保留 CSV 中该时刻 `event_pose`/`event_result`（`held=1` 即主机原版未接受该事件）与 `intervene_*` 行 |
| T10 | 事件物品精确位姿（干预期） | 常开模式下客机持物走动、转身、贴近目标后放置/投掷各 5 次，主机观察物品出手位姿与落点 | 主机 `event_pose` 行 detail 的 `item=exact` 占多数（物品实体匹配事件物品包）；物品从客机按下瞬间的位置/朝向飞出 | `item=exact` 为主，落点/方向与客机一致；若多为 `rigid` 记下场景（如物品实体 ID 未取到） |
| T11 | 收尾归档 | 退出游戏，把两台 `diagnostics.csv`、`LogOutput.log` 复制到 `local/measurements/<日期>/` 重命名 | `host.csv` / `client.csv` / `host-log.txt` / `client-log.txt` 齐全 | 文件齐全、可打开 |

> 若任一步出现过不了的现象，停下、不要继续后面的场景，先按 §3 记录异常再决定继续还是上报。
> 常开模式验完后记得把 `常开模式` 改回 false（按需为默认交付模式）。

## 2. CSV 观察清单

文件：`BepInEx\diagnostics.csv`，列：`time,role,entity,event,residual,seq,rtt,detail`
（`time` 为本地时间 `HH:mm:ss.fff`；`residual` 为主机当前位置（含平滑跟随后的位置）与客机上报位置的只读偏差，单位米；`rtt` 为秒）。

**事件字典**（`event` 列）

| event | 哪侧记 | 含义 | 正常表现 | 异常意味着 |
|---|---|---|---|---|
| `payload_registered` | 两侧 | Example 通道注册成功（detail=`v4`） | 启动/进多人后各 1 次 | 未出现 = 通道未接入 |
| `version_dropped` | 两侧 | 收到异版本包并丢弃（detail=`peer=vX`） | 0（无 v0.1.2 及更早旧包时） | >0 = 有人停留在 v0.1.2 或更早，**先统一版本** |
| `hello` | 主机 | 收到客机 hello（detail=玩家名） | 每次进关/重连后出现 | 缺失 = 客机没发/没送达 |
| `ack` | 客机 | 收到主机 ack，握手完成 | 进关后 ≤2 秒，每次握手一次 | 缺失或频繁重复 = 链路不稳 |
| `rehandshake` | 主机 | 客机重新握手，清除旧干预/撤销状态（detail 含原状态） | 换关/重连时出现 | 对局中频繁出现 = 重探测误判 |
| `intervene_start` | 客机/主机 | 客机：`reason=trigger;hits=..;window_s=..;dist=..` 或 `always_on`；主机：首次收到该客机干预期 coord（`user=...`） | 按需触发时或常开握手后；主机滞后一个往返 | 常开模式下未出现 = 未接通；按需模式下频繁出现/消失 = 阈值需调 |
| `intervene_end` | 客机/主机 | 客机：`reason=handover;stable_s=..;dist=..` / `revoked` / `timeout` / `entity_changed`；主机：`reason=idle|timeout;user=...` | 按需交还 `handover`；主机 1 秒无 coord 见 `idle` | 频繁 `revoked` = 主机侧持续处于大偏差（>1.5m 超时）或网络事件 |
| `drift_revoke` | 主机 | 撤销干预并下发 `Ack(Ready=false)`：看门狗兜底 `reason=hard;residual=...`；强制位移回退 `reason=forced_move;trigger=respawn|kinematic|control_disabled|jump;...;hold_s=...;user=...` | 正常对局 `reason=hard` 为 0；`reason=forced_move` 仅在重生/大炮/传送门/异常跳变时出现 | `reason=hard` >0 = 残差持续 >1.5m 超过 3 秒（真正无法收敛）；正常散步出现 `reason=forced_move` = 强制位移阈值/跳变判定误触 |
| `forced_move` | 客机 | 客机检测到强制位移并退出干预、进入抑制窗口（detail=`reason=forced_move;trigger=...;hold_s=...`） | 与主机 `drift_revoke reason=forced_move` 对应出现（或客机先检测到则反转） | 正常散步频繁出现 = 误触；始终不出现但主机有 `forced_move` = 客机侧检测漏 |
| `walk_start` / `walk_end` | — | **v0.1.7 已删除**（v0.1.6 合成轴追走撤回；CSV 中不应再出现这两个事件） | 不出现 | 出现 = 仍在跑 v0.1.6 或更早 DLL |
| `residual` | 主机 | 主机当前位置（含平滑跟随后的位置）与客机上报位置的偏差采样（2Hz；事件包带 `event=1`） | 仅干预期出现；稳态应较小且不持续上升 | 持续上升逼近漂移阈值 = 跟随没跟上或目标不可达（障碍/分歧） |
| `vanilla_corr` | 客机 | v0.1.8：非干预期原版 `RunCorrection` 实际施加的纠正量（米）的每秒窗口最大值，列 `residual`=该值，detail=`jump=...;dv=...;window_s=...`；<0.05m 不写行 | 关补丁/监测期收集基线；正常对局应多为 0 或偶发小值 | 频繁大值（≥0.25）说明原版确实在反复回弹，是触发与调阈值的依据 |
| `event_pose` | 主机 | 处理 ChefEvent 前临时借用客机事件瞬间姿态并同步携带物品本体/容器（detail=`action=Place|Throw|Take;matched=event|none;applied=1|0;item=exact|rigid|none;vel=0|1;lag_ms=...`） | 每次客机 Place/Throw/Take 出现 1 行，`matched=event` 为主，`applied=1`，`item=exact` 为主；松手/放下时 `vel=1` | `matched=none` 居多 = 事件姿态包晚到/丢失/未处于干预；`applied=0` 居多 = 超距（默认 6m）或对齐失败；`item=rigid/none` 居多 = 事件物品包未到/实体 ID 不匹配 |
| `event_result` | 主机 | 原版 `OnChefEvent` 返回后厨师是否仍携带物品（detail=`action=Place|Throw|Take;held=1|0`） | 成功的投掷/松手/放置后 `held=0` | `held=1` = 主机原版未接受该次事件（如 `IsHeldItemInsideStaticCollision` 为真、未持有物品或放置判定失败）；与「丢不出去」现象对应 |
| `align_failed` | 主机 | 测量偏差/借用姿态时实体不存在（detail=entity missing） | 0（偶发 1 次可记） | 频繁 = 实体 ID 对不上 |
| `coord_rejected` | 主机 | 归属校验失败（detail=玩家名）或撤销窗口内收到 coord | 0 | >0 = 消息来源/实体不匹配，**重点排查** |
| `packet_loss` | 主机 | 按 seq 间隙统计丢包（detail=丢失数） | 干预期内偶发、零星 | 频繁 = 网络差或通道异常 |
| `heartbeat_timeout` | 主机 | 客机心跳超时，移除就绪用户并清其干预状态 | 正常对局 0 | >0 且无断网操作 = 误判掉线 |
| `ack_timeout` | 客机 | 主机 ack/心跳超时，恢复原版（detail=restore vanilla） | 正常对局 0 | 非断网时 >0 = 主机侧回包断了 |
| `entity_changed` | 客机 | 本地实体 ID 变化（detail=old=旧ID） | 换关/换房时出现 | 对局中频繁出现 = 重探测误判 |
| `probe_client` | 客机 | 交互逻辑延迟：按键到状态机生效（detail=`action=...;total_ms=...`） | 每次成功交互 1 条；`result=timeout` 应为 0 | 大量 timeout = 交互未被确认或映射缺失 |
| `probe_host` | 主机 | 主机处理交互事件耗时（detail=`action=...;proc_ms=...`） | 与客机同动作成对出现 | 主机侧缺行 = 事件未送达或未处理 |

> `converged` / `converge_timeout` 已在 v0.1.3 停用（不再硬对齐、不再用绝对残差判收敛），CSV 里出现说明旧版 DLL 残留。

**正常一局的期望事件顺序（按需模式）**
- 主机：`payload_registered` → `hello` →（`ack` 由客机记）→ `residual`*（仅干预期）→ `intervene_start` → `residual`* → `intervene_end`
- 客机：`payload_registered` → `ack` →（触发时）`intervene_start` → `intervene_end reason=handover`
- 若网络一直很好、从未达到触发条件：只有 `payload_registered` / `hello` / `ack`，**没有任何 `coord`、`intervene_*` 也是正常结果**（按需模式即原版运行）。
- 常开模式：客机 `ack` → `intervene_start reason=always_on`；主机 `hello` → `intervene_start`（首个 coord）→ `residual`*。

**数值基线（首次实测只记录、不预设及格线；之后作对照）**
- `residual`：仅干预期采样；p50 / p95 / 最大值与趋势（是否单调上升）。
- `rtt`：p50 / p95（客机行最直观）。
- 事件计数：15 分钟正常局应满足 `ack_timeout=0`、`heartbeat_timeout=0`、`version_dropped=0`、`coord_rejected=0`、`align_failed=0`、`drift_revoke reason=hard=0`；`forced_move` 仅在对应场景出现；`walk_start` / `walk_end` 应恒为 0（v0.1.7 已删除）。
- 交互探针：按动作分组记录 `probe_client.total_ms` 的 p50 / p95，与同动作 `probe_host.proc_ms` 的 p50 / p95；`total - proc` 即网络+排队估算。
- 事件姿态：`event_pose` 行 `matched=event` / `matched=none` 占比、`applied=1` 占比、`item=exact` 占比、`vel=1` 占比、`lag_ms` p50 / p95；`event_result` 行 `held=1` 次数与对应 `action`。
- 强制位移：`drift_revoke reason=forced_move` 触发次数与 `trigger` 分布；正常散步应 0 次。
- 原版纠正量基线：`vanilla_corr` 行数、每秒窗口最大值 p50/p95/max，与 `intervene_start` 次数对照（用于校准 `单次纠偏阈值`）。
- HUD：按需期平时青蓝 `监测中`、触发转绿 `干预中`、交还回青蓝；常开期全程绿；T1/T5/T6 的预期红色与 CSV 事件时间对得上。

## 3. 判定

**v0.1.8 硬验收（全部满足）**
1. **客机在干预期内不回弹**：常开模式（T3c）全程 0 回弹；按需模式（T3a）从 `intervene_start` 到 `intervene_end` 之间 0 回弹。
2. **各视角曲线平滑无台阶**：T3c 常开模式全程、T3a 干预期内，客机自身视角、主机看客机及其他视角的移动曲线均与原版一致（无硬对齐造成的阶梯/闪现）；主机跟随期刚体插值开启、转向无甩头，退出后插值还原。
3. **主机看客机位置对得上**：干预期内主机视角客机位置与客机实际位置一致（不再滞后到 0.8m 级别）；`residual` p50/p95 较 v0.1.4 实测基线明显下降且不持续上升；正常网络下无 `drift_revoke reason=hard`。
4. **投掷/放置从客机位置出手且落点准**：T3b/T10 物品从客机按下瞬间位置/朝向出手，落点与方向正确；`event_pose` 以 `matched=event;applied=1;item=exact` 为主。
5. **强制位移不乱飞**：T8 重生/大炮/传送门后主机与客机均按原版落点出现、不被拉回；对应 `drift_revoke reason=forced_move` 与 `forced_move` 可观测，2 秒抑制窗口后自动恢复。
6. **连续投掷与走路松手正常**（T9）：连续投掷每次都能出手（第二件及以后不丢事件）、走动中松手的物品被甩出而非落原地；`event_result` 的 `held=0` 为主，`event_pose` 中 `matched=event` 且 `vel=1` 为主；`walk_start`/`walk_end` 为 0。

**同时需满足**
7. T1、T2、T6 通过；T4 有记录（若做）；T5 至少出现一次可观测降级或注明受限原因；T7 建议做一次撤销链路验证。
8. 正常局 CSV 超时类事件全 0、拒绝/失败全 0、无熔断；不出现 `version_dropped`。
9. HUD 状态/颜色与 CSV 事件一致。
10. 两台 CSV + 日志归档齐全。

**不通过 / 异常时的记录法**
- 记下发生时刻（精确到秒）、哪台机、什么现象（回弹/瞬移/台阶/闪一下/落点错位/徽标变色）；
- 立刻截图，并记下当时的 `role`+`entity` 与徽标状态；
- 保留该时刻前后各 30 行 CSV 上下文；
- 能复现的写最短复现步骤；不能复现的标"仅一次，时间点如下"。

**已知缺口（如实写进结论）**
- 原版基线组没有结构化 CSV（补丁关不接入通道、不产生同步事件），只能人工观察；若需要严格对照，需另立"只读原版探针"任务。
- 参数（80ms / 6m/s / 720°/s / 强制位移 3m / 抑制 2s）与阈值（交还 0.15m/2s、看门狗 1.5m/3s）为默认值，首轮实测只收数据，是否调整以实测为准。
- 事件姿态借用（`event_pose`）已带精确物品位姿与速度；角色/物品位置借用与还原的视觉衔接（尤其是走动中投掷、放置、松手）仍待实机验证，T3b/T9/T10 需重点观察是否闪动。
- 主机平滑跟随使用 `MovePosition/MoveRotation` 且不直接改速度；若角色被障碍/机关挡住导致目标不可达，残差会上升并最终由看门狗撤销，需在日志中确认原因。
- v0.1.6 的合成轴追走已删除（曾污染主机输入通道）；主机副本落后只由平滑跟随与看门狗兜底，极端落后仍可能触发 `drift_revoke reason=hard`。

## 4. 结果回收模板

复制下面表到 `local/measurements/<日期>/result.md`，每次运行一行：

| run | 日期 | 场景 | 机器/角色 | 配置差异 | 起止时间 | 现象（人话） | 关键指标 | 结论 |
|---|---|---|---|---|---|---|---|---|
| 01 | 2026-12-__ | T0 原版 | Host+Client | 启用补丁=false | 14:00–14:10 | 客机 3 次回弹，约每 2 分钟 | 人工计数=3 | 基线 |
| 02 | 2026-12-__ | T2/T3a 按需 | Host+Client | 默认补丁组 | 14:15–14:35 | 平时如原版，回弹连发后转绿不再回弹 | intervene 次数=__；residual p50=__m；rtt p50=__ms | 通过 |
| 03 | 2026-12-__ | T3c 常开 | Host+Client | 常开模式=true | 14:40–14:50 | 全程绿，曲线平滑 | 回弹=0；residual p50=__m p95=__m | 通过 |

归档清单（每轮）：`host.csv`、`client.csv`、`host-log.txt`、`client-log.txt`、`result.md`。
对外分享前把 `detail` 列里的玩家名替换为 P1/P2（无需分享原文件，结论与指标足够）。

## 附录 A：T4 延迟注入（clumsy，免费开源）

1. 下载 clumsy（GitHub 项目 `jagt/clumsy`）的 release zip，解压后**以管理员身份运行**（依赖 WinDivert 驱动，杀软拦截时放行）。
2. 只勾选 **Lag**；`Jitter`、`Drop`、`Duplicate`、`Throttle` 全部不勾、填 0。
3. **Filter** 一栏限定只影响这台机与对方之间的包：
   - 两机同一局域网、直连时：`udp and (ip.SrcAddr == <对方IP> or ip.DstAddr == <对方IP>)`
   - 不确定是否走 Steam 中继时：直接填 `udp`（只影响本机 UDP，测完立刻取消勾选，别长开）。
4. **校准**：clumsy 会让收发两个方向都变慢，CSV 的 `rtt` 大约 = 原基线 + 2 × Lag。
   先跑 1 分钟拿基线（正常 <20ms），要打到 100 / 150 / 200ms，就取 Lag ≈（目标 − 基线）÷ 2，
   例如基线 10ms → Lag 填 45 / 70 / 95。最终以 CSV 里 `rtt` 的 p50 实值为准，不必精确。
5. 每档 5 分钟，只记录 `residual` 与 `rtt`；测完取消勾选 Lag。
   若出现 `ack_timeout` / 频繁 `packet_loss` / `drift_revoke`，先确认没误勾 Drop，再看数值是否合理。
