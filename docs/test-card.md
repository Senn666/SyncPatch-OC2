# 实测测试卡（v0.2.1 · 协议 v5）

> 目的：两台机器完成一次有据可查的实测，验证「默认常驻客机权威 + 主机平滑跟随（速度同步） + 实际效果 HUD + 强制位移回退/自动重入 + 事件物品逻辑对齐参照路线（去速度继承、仅 Throw/Take 应用物品位姿、挂手校验、Seq 绑定） + 诊断 CSV v2」是否成立，并为后续对照收集基线。
> 用法：照 §1 顺序执行、对照 §2 查 CSV、按 §3 判定、用 §4 回填结果。
> 原始文件（CSV / 日志 / 记录）**只存 `local/measurements/`，不上传仓库**（已被 `.gitignore` 排除）。

## 0. 准备

| 项 | 要求 |
|---|---|
| 机器 | 两台 Windows PC（主机=Host，客机=Client），Steam 正版 Overcooked! 2，**版本一致** |
| 依赖 | 两台均装 BepInEx 5 x86；**两台均使用 v0.2.1（协议 v5）**（与 ≤v0.1.8 不互通，异版本包直接丢弃并记 `version_dropped`；与 v0.2.0 报文互通但事件物品语义需两端 v0.2.1，不要混装）；产物置于 `Overcooked! 2\BepInEx\plugins\SyncPatchOC2\SyncPatchOC2.dll`（BepInEx 会递归加载 plugins 子目录） |
| 配置 | `Overcooked! 2\BepInEx\config\com.senn.oc2.syncpatch.cfg`（首次启动后自动生成） |
| 对时 | 两机系统时间同步（NTP 或手动），误差 < 1 秒；否则跨机时间线对不上 |
| 网络 | 默认真实网络；T4/延迟注入需要限速工具（可选，本机不强制） |

**启动自检**（每台机各做一次）
1. 旧 `BepInEx\diagnostics.csv` 若存在：可先保留一次验证"就地升级"（见 T11），或重命名归档后重新开始。
2. 启动游戏到主菜单，徽标左下角出现黄色 `SyncPatch 未开启`（默认配置）。
3. 看 `BepInEx\LogOutput.log` 含 `[SyncPatchOC2] v0.2.1 已加载`（**两台均须 v0.2.1**）。
4. 确认 `com.senn.oc2.syncpatch.cfg` 已生成且含 基础 / 诊断 / 连接 / 同步与保护 / 按需介入 / 兜底平滑 / 状态徽标 七段中文配置：
   - `连接 → 坐标上报频率（Hz）`=30；`同步与保护 → 事件姿态最大借用距离（米）`=6；
   - `按需介入`：`常开模式`=true、`主机跟随半衰期（毫秒）`=40、`主机跟随最高速度（米/秒）`=15、`主机跟随转向限速（度/秒）`=1440、`效果阈值（米）`=0.05、`效果保持（秒）`=2、`强制位移判定距离（米）`=3、`强制位移回退保持（秒）`=2、`漂移硬上限（米）`=1.5、`漂移超限时长（秒）`=3；
   - 旧 cfg 中仍为旧默认值的项（常开 false / 上报 10 / 半衰期 80 / 速度 6 / 转向 720）会被自动改为新默认；用户改过的非默认值保持不变；旧键行作为无害 orphan 保留；`主机副本追走（实验）` 等 3 项绑定不再存在。

**A/B 对照与测试配置**
- 原版基线组（T0）：`基础 → 启用补丁=false`（默认），两台都关，跑一局记录体感。
- 默认补丁组（T1–T3、T5–T12）：两台 `基础 → 启用补丁=true`，其余保持默认
  （常开模式=true、上报 30Hz、跟随 40ms/15m/s/1440°/s、效果 0.05m/2s、强制位移 3m/2s、看门狗 1.5m/3s）。
- 按需回归组（T4，可选）：两台改 `按需介入 → 常开模式=false`，验证回退到 v0.1.8 按需行为（触发 / 交还 / 冷却）。
- **切换方式**：用配置管理器（F1 面板）改开关/阈值，运行中即时生效、无需重启（打开 `启用补丁` 即重置握手并接入，关闭即放行原版）；
  若直接编辑磁盘 cfg 文件，仍需重启两台游戏才能读到（BepInEx 5 不监听磁盘 cfg 变化）。
- 原版组也可以直接"不装插件"或关补丁；注意：**补丁关时不接入通道、不产生同步类 CSV 行**，原版基线只能靠人工观察。

## 1. 场景步骤

| # | 场景 | 操作 | 预期 | 通过标准 |
|---|---|---|---|---|
| T0 | 原版基线（A/B 用） | 两台 `启用补丁=false`，主客双人进一关跑 5–10 分钟；客机在"走一步被拉回"时记下次数/时间点 | 客机周期性被纠正回退、位置顿挫 | 记录到至少 1 次可复现的回弹（或 0 次，则记"原版未复现"，同样是有效结论）；只记人工观察 |
| T1 | 启动冒烟 | 两台改 `启用补丁=true`；单人启动到主菜单 | 徽标**红字 `监测中`**（已启用但通道未就绪/未握手 = 降级）；日志含 `[SyncPatchOC2] v0.2.1 已加载` 与「补丁开关已开启」；CSV 出现 `session_start`（`role=unknown` 或宿主角色，`ver=0.2.1`，detail 含 `proto=5`…） | 徽标颜色/文案正确、cfg 默认值正确、无异常日志 |
| T2 | 建房/加入握手 | 主机建私人房、客机加入；两人进 1-1（默认常驻） | 客机握手前红字 `监测中`，收到 `ack` 后转**青蓝 `监测中`**（站定：`gap×num6` 未达 0.05m）；开始走动即转**绿 `干预中`**；主机通道就绪后 `监测中`，收到客机 coord 且带效果位后转绿；CSV：客机 `intervene_start reason=always_on`，主机 `intervene_start`（value=残差，detail=`user=...`），走动出现 `effect_start`（客机 value=估算米；主机 value=-1、`src=peer`）；**不再出现** `payload_registered` / `hello` / `rehandshake` / `ack` 行 | 握手完成 ≤2 秒；两侧 HUD 按实际效果切换（走动绿、站定保持 2 秒后回青蓝）；`effect_start/end` 成对且与 HUD 时间对得上 |
| T3 | 默认常驻对局（15 分钟） | 默认配置（常开模式=true）同房连打 15 分钟（跨 2–3 关，含死亡重生、站定/走动交替）；客机留意回弹与徽标，主机同时留意客机位置与转向 | 客机**全程 0 回弹**；主机看客机位置对得上、移动平滑、转向不甩头；客户机行走时绿「干预中」、站定约 2 秒后回青蓝「监测中」、再动立即转绿；主机随客机效果位同步变绿/回青蓝；CSV：`residual` 仅在主机效果保持期按 2Hz 出现（监测期无 `residual` 行）；正常网络无 `drift_revoke reason=hard`；无 `walk_start`/`walk_end`/`converged*` | 干预期客机体感 0 回弹；主机位置对得上且平滑；HUD 与实际效果一致；`residual` 门控正确；死亡重生后不被拽回 |
| T4 | 按需模式回归（可选，10 分钟） | 两台改 `按需介入 → 常开模式=false`（F1 运行中即时切换）；跑 10 分钟；验完改回 true | 平时按原版运行（青蓝 `监测中`，不发 coord）；反复回弹达到触发条件（2s 内 ≥3 次、单次实际纠正 ≥0.25m）才转绿 `干预中`（`intervene_start reason=trigger`）；效果达标才有 `effect_start`；稳定后交还回青蓝（`intervene_end reason=handover`）；主机 `intervene_end reason=idle`；`vanilla_corr` 达 `效果阈值`（0.05m）才写行 | 能切换且行为回退到 v0.1.8；触发/交还/冷却成对；效果判定只在"确实跳过纠正"时计入 |
| T5 | 投掷/放置/松手起点与落点 | 常驻干预期（T3 中）客机持物朝目标放置 5 次、投掷 5 次、走路中松手（自由放下）5 次，含走动中与转身瞬间；主机观察物品**出手位置**、落点与方向 | `Place`：物品由主机原版吸附/放置逻辑落到台面（只借角色姿态）；`Throw`：物品从客机按下瞬间的位置/朝向出手，落点/方向与客机按下瞬间一致；`Take`（松手）：物品落在客机松手瞬间的位置，由原版物理自然下落（**不再额外赋予行走速度**）；主机 CSV 出现 `event_pose`（detail=`action=Place|Throw|Take;matched=event|none;applied=1|0;item=exact|none|na;lag_ms=...`）与 `event_result`（`action=...;held=1|0`） | `matched=event`、`applied=1` 为主；`Place` 为 `item=na`，`Throw`/`Take` 为 `item=exact`（偶发 `item=none` 时该次按原版处理）；`event_result` 的 `held=0` 为主；无「从主机旧位置飞出 / 闪到别桌 / 方向偏 / 丢不出去 / 放置落点错位」 |
| T6 | 连续投掷 / 连丢 / 走路松手压力 | 常驻干预期客机：① 连续快速投掷 8–10 次（拿一个丢一个，间隔尽量短）；② 连丢（拿手里一个、桌上放一个、快速丢/拿/丢）5 轮；③ 走动中松手 8–10 次；④ 走动中朝台面放置 5 次 | ①/② 每次都能正常出手或放置，第二件及以后不再出现"被放回桌上/留在桌上/丢不出去"；③ 松手物品落在松手瞬间位置并正常落地；④ 台面正常吸附；主机 CSV 有对应 `event_pose`（`Place`：`item=na`；`Throw`/`Take`：`item=exact` 为主）与 `event_result`（`held=0`） | 连续投掷/连丢无丢失、无回桌；失败时保留该时刻 `event_pose`/`event_result`（`held=1` 即原版未接受；`item=none` 表示该次未借用按原版）与 `intervene_*` 行 |
| T7 | 强制位移回退与自动重入 | 常驻干预期下客机：死亡重生 2 次、上大炮 2 次、进传送门 2 次（无相应机关则至少做重生并注明）；主机同时观察客机角色是否被拉回 | 重生/大炮/传送门后角色按原版落点出现、**不被跟随拽回旧位置**；主机 CSV 记 `drift_revoke`（detail=`reason=forced_move;trigger=respawn|kinematic|control_disabled|jump;...;hold_s=2.0;user=...`），客机 CSV 记 `forced_move`；约 2 秒抑制窗口结束后客机自动重新介入（`intervene_start reason=always_on`），无 5 秒冷却等待；正常散步不应出现 `forced_move` | 落点正确、无回弹；`drift_revoke reason=forced_move` 与 `forced_move` 成对；窗口约 2 秒后自动恢复常驻干预；正常散步 0 误触 |
| T8 | 漂移看门狗撤销与自动恢复（可选） | 常驻模式下临时调低 `按需介入 → 漂移硬上限（米）`=0.1、`漂移超限时长（秒）`=0.2（或叠加延迟/丢包制造持续偏差），观察 CSV 与徽标；验完改回 1.5 / 3 | 主机记 `drift_revoke`（detail 含 `reason=hard;...`）并下发 `Ack(Ready=false)`；客机 `intervene_end reason=revoked`，徽标回青蓝/降级态，恢复原版纠正；2 秒撤销窗口后常驻模式自动重新介入（`intervene_start reason=always_on`）；2 秒撤销窗口内主机停止跟随、忽略在途 coord | 撤销/恢复链路可观测；窗口内不拉回；结束后自动恢复；无异常日志 |
| T9 | 断网 5 秒（降级） | 对局中让客机断网 5 秒（拔网线/防火墙临时拦截/丢包工具 100% 丢 5 秒）后恢复；若整局被 Steam 踢出也有效，记录即可 | 主机侧出现 `heartbeat_timeout`（及该用户 `intervene_end reason=timeout`）或客机 `ack_timeout`，徽标转红 `监测中`；恢复后重新握手并回青蓝/走动转绿 | 降级可观测、有记录；若游戏掉线则记"Steam 先断，结论受限" |
| T10 | 换关/切场景 | 打完一关结算进入下一关 | 客机 CSV 出现 `entity_changed`（`old=` 旧 ID）；若在干预中另记 `intervene_end reason=entity_changed`；重新握手后自动进入常驻干预（`intervene_start reason=always_on`）；徽标短暂红后恢复 | 新关进关后 3 秒内链路恢复；无 `coord_rejected`/`align_failed` 暴增 |
| T11 | 诊断 CSV v2 结构与升级 | 退出游戏后检查两台 `diagnostics.csv`：① 表头与列数；② 有无 `session_start`/`session_end`；③ 数值列无值是否为 `-1`；④ `detail` 是否严格 `k=v;k=v`；⑤ 有无已移除的握手行；⑥ 若保留了旧 8 列文件，检查是否已就地升级（`sid=-1`、`ver=legacy`、旧 `residual` 按事件迁入 `value`、`entity/seq=0→-1`）；⑦ 可选：调低 `诊断表最大行数`（最小 100）跑多次会话验证整会话裁剪 | 表头 `time,sid,ver,role,entity,event,value,seq,rtt,detail`；`time` 带日期 `yyyy-MM-dd HH:mm:ss.fff`；`sid=yyyyMMdd-NN` 同日递增；`ver=0.2.1`（旧行为 legacy）；`session_start` detail 含 `proto=5;send_hz=…;mode=…;effect_thr=…;effect_hold=…;follow_half_ms=…;follow_max_mps=…;turn_dps=…;patch=…;diag=…;probe=…`；无 `payload_registered`/`hello`/`rehandshake`/`ack`；`residual` 只在主机效果保持期；裁剪按整会话删最旧、当前会话保留 `session_start` | 结构、列语义、门控与裁剪全部符合 `docs/diagnostics.md`；旧文件升级无数据丢失 |
| T12 | 收尾归档 | 退出游戏，把两台 `diagnostics.csv`、`LogOutput.log` 复制到 `local/measurements/<日期>/` 重命名 | `host.csv` / `client.csv` / `host-log.txt` / `client-log.txt` 齐全 | 文件齐全、可打开 |

> 若任一步出现过不了的现象，停下、不要继续后面的场景，先按 §3 记录异常再决定继续还是上报。

## 2. CSV 观察清单

文件：`BepInEx\diagnostics.csv`，单文件持续追加，列：`time,sid,ver,role,entity,event,value,seq,rtt,detail`
（`time`=`yyyy-MM-dd HH:mm:ss.fff`；`sid`=`yyyyMMdd-NN`；`ver`=插件版本；`entity`/`value`/`seq`/`rtt` 无值一律 `-1`；`value` 为主数值，单位米，语义按事件；`detail` 严格 `k=v;k=v`）。

**正常一局的期望事件顺序（默认常驻模式）**
- 主机：`session_start` →（握手、首个 coord）`intervene_start`（detail=`user=...`）→ 走动的效果窗口内 `effect_start`（`src=peer`）→ `residual`*（2Hz，仅效果保持期）→ 站定 2 秒后 `effect_end`（`reason=hold_elapsed`）→ 再走动重复 →（退出）`session_end reason=quit`
- 客机：`session_start` → `intervene_start reason=always_on` → 走动 `effect_start`（value=估算米，`est_m=...`）→ `effect_end`（`reason=hold_elapsed`）→ …… → `session_end reason=quit`
- 无行走效果（一直站定）时：客机有 `intervene_start`、无 `effect_start`；主机有 `intervene_start`、无 `effect_start`、无 `residual`。
- 正常局 **不应出现**：`payload_registered` / `hello` / `rehandshake` / `ack` / `walk_start` / `walk_end` / `converged*`；`version_dropped=0`、`coord_rejected=0`、`align_failed=0`、`ack_timeout=0`、`heartbeat_timeout=0`；正常网络下 `drift_revoke reason=hard=0`；正常散步 `forced_move=0`。

**事件字典**（`event` 列）

| event | 哪侧记 | 含义 / detail | 正常表现 | 异常意味着 |
|---|---|---|---|---|
| `session_start` | 两侧 | 启动会话头；`entity`=本地实体或 -1；detail=`proto=...;send_hz=...;mode=always|ondemand;effect_thr=...;effect_hold=...;follow_half_ms=...;follow_max_mps=...;turn_dps=...;patch=...;diag=...;probe=...` | 每次启动 1 行 | 缺失 = 旧 DLL 或未写 CSV |
| `session_end` | 两侧 | 正常退出；detail=`reason=quit` | 每次正常退出 1 行 | 缺失多为异常退出 |
| `effect_start` / `effect_end` | 客机 | 实际效果开始/结束；`value`=估算值/峰值（米）；detail=`est_m=...;thr_m=...;hold_s=...`（end 另含 `dur_s=...;reason=hold_elapsed|forced_move|...`） | 行走转绿即 `effect_start`，站定 2 秒后 `effect_end reason=hold_elapsed`，与 HUD 一致 | 与 HUD 不同步 = 效果判定/阈值/保持时间需调 |
| `effect_start` / `effect_end` | 主机 | 镜像客机效果位；`value=-1`；detail=`src=peer;est_m=-1;thr_m=...;hold_s=...;user=...`（end 另含 `dur_s=...;reason=hold_elapsed`） | 与客机效果窗口对应（晚一个往返） | 主机不绿/不写 = 协议 v5 位未送达或该客机不在就绪列表 |
| `intervene_start` | 客机 | 进入干预期：常驻 `reason=always_on`；按需 `reason=trigger;hits=...;window_s=...;dist=...` | 握手后 1 次；强制位移/撤销窗口结束后再次出现 `always_on` | 常驻模式不出现 = 未接通 |
| `intervene_end` | 客机 | 退出干预期：`reason=forced_move;...` / `revoked` / `handover;...`（仅按需）/ `entity_changed` / `timeout` | 常驻正常局仅 T7/T8/T9/T10 出现 | 正常对局频繁 `revoked` = 看门狗持续超限或网络事件 |
| `intervene_start` | 主机 | 首次收到该客机干预期 coord；`value`=跟随前残差（米）；detail=`user=...` | 每次客机重入干预后出现 | 不出现 = coord 未通过归属或握手未完成 |
| `intervene_end` | 主机 | 1 秒无 coord（`idle`）或心跳超时（`timeout`）；detail 含 `user=...` | 换关/断线/退出时出现 | 正常对局频繁 = 丢包或上报频率异常 |
| `residual` | 主机 | 跟随后的残差（米）；**仅主机效果保持期**按 2Hz 写；事件包 detail=`event=1` | 走动效果窗口内 2Hz 出现；站定回落后停止 | 监测期仍出现 = 门控未生效或旧 DLL；持续上升逼近 1.5m = 跟随没跟上 |
| `vanilla_corr` | 客机 | 非干预期原版 `RunCorrection` 实际纠正量的每秒窗口最大值（≤1Hz）；达 `效果阈值`（0.05m）才写；detail=`jump=...;dv=...;window_s=...` | 按需模式基线用；常驻模式平时不产生（干预中不跑原版） | 常驻模式频繁出现 = 未进入干预或刚重入 |
| `drift_revoke` | 主机 | 撤销干预并 `Ack(Ready=false)`：看门狗 `reason=hard;...`；强制位移 `reason=forced_move;trigger=...;hold_s=...;user=...` | 正常网络 `hard=0`；`forced_move` 仅 T7 对应出现 | `hard` 频繁 = 真正无法收敛；正常散步出现 `forced_move` = 阈值误触 |
| `forced_move` | 客机 | 客机检测到强制位移并退出干预、进入抑制窗口；detail=`reason=forced_move;trigger=...;hold_s=...` | 与主机 `drift_revoke reason=forced_move` 对应（或客机先检测到） | 正常散步频繁 = 误触；始终不出现但主机有 = 客机检测漏 |
| `event_pose` | 主机 | 事件前临时借用姿态（`Place` 只借角色；`Throw`/`Take` 校验通过时含物品精确位姿）；detail=`action=Place|Throw|Take;matched=event|none;applied=1|0;item=exact|none|na;lag_ms=...` | 每次客机 Place/Throw/Take 出现 1 行；`matched=event`、`applied=1` 为主；`Place` 为 `item=na`，`Throw`/`Take` 为 `item=exact` | `matched=none` 居多 = 事件姿态包晚到/未处于干预；`applied=0` = 超距（6m）/对齐失败/物品包 Seq 未绑定或缺失；`item=none`（Throw/Take）= 无有效物品快照已整体不借用；`item=exact` 缺失但 `applied=1` 仅可能是 `Place`（`na`） |
| `event_result` | 主机 | 原版 `OnChefEvent` 返回后是否仍携带物品；detail=`action=...;held=1|0` | 成功投掷/松手/放置后 `held=0` | `held=1` = 原版未接受该事件（如 `IsHeldItemInsideStaticCollision` 为真/未持有/判定失败） |
| `align_failed` | 主机 | 测量偏差/借用姿态时实体不存在（detail=`entity missing`） | 0（偶发 1 次可记） | 频繁 = 实体 ID 对不上 |
| `coord_rejected` | 主机 | 归属校验失败 | 0 | >0 = 消息来源/实体不匹配，**重点排查** |
| `packet_loss` | 主机 | 按 seq 间隙统计丢包（detail=`lost=...`） | 偶发、零星 | 频繁 = 网络差或通道异常 |
| `heartbeat_timeout` | 主机 | 客机心跳超时，移除就绪用户并清其状态 | 正常对局 0 | 无断网操作仍 >0 = 误判掉线 |
| `ack_timeout` | 客机 | 主机 ack/心跳超时，恢复原版 | 正常对局 0 | 非断网时 >0 = 主机侧回包断了 |
| `entity_changed` | 客机 | 本地实体 ID 变化（detail=`old=旧ID`） | 换关/换房时出现 | 对局中频繁 = 重探测误判 |
| `version_dropped` | 两侧 | 收到异版本包并丢弃（detail=`peer=vX`） | 0 | >0 = 有人没更新到 v0.2.1，**先统一版本** |
| `probe_client` | 客机 | 交互逻辑延迟：按键到状态机生效（detail=`action=...;total_ms=...`，超时 `result=timeout`） | 每次成功交互 1 条；`timeout` 应为 0 | 大量 timeout = 交互未被确认或映射缺失 |
| `probe_host` | 主机 | 主机处理交互事件耗时（detail=`action=...;proc_ms=...`） | 与客机同动作成对出现 | 主机侧缺行 = 事件未送达或未处理 |

**数值基线（首轮只记录、不预设及格线；之后作对照）**
- `residual`（仅效果保持期）：p50 / p95 / 最大值与趋势（是否单调上升）。
- `effect_start` / `effect_end`：客机估算值 p50 / p95、每 10 分钟出现次数、持续时长；主机镜像延迟。
- `intervene_start` / `intervene_end`：常驻模式正常局每关应各 1 次（+ 强制位移/撤销后的重入）。
- `event_pose` / `event_result` 占比：`matched=event`、`applied=1`、`Place` 的 `item=na`、`Throw`/`Take` 的 `item=exact`、`item=none`、`held=0`、`lag_ms` p50/p95。
- `probe_client.total_ms` 与 `probe_host.proc_ms` 按动作 p50/p95；`total - proc` 为网络+排队估算。
- 交互探针与 `rtt`：`health` 类事件计数（见上"不应出现"清单）。

## 3. 判定

**v0.2.1 硬验收（全部满足）**
1. **默认常驻模式干预期客机 0 回弹**：T3 全程客机不回弹；主机看客机位置对得上、移动平滑无台阶/闪现、转向不甩头（跟随期插值开启、速度同步、退出还原）。
2. **实际效果 HUD 语义正确**：青蓝「监测中」= 无实际效果；绿「干预中」= 客机估算原版纠正量 ≥ 0.05m 并保持 2s（主机按客机效果位镜像）；站定约 2 秒后回落青蓝、再动立即转绿；降级仍红色「监测中」；CSV `effect_start/end` 与 HUD 时间一致（含 `est_m`/`dur_s`/`reason`）。
3. **`residual` 门控正确**：只在主机效果保持期按 2Hz 写，监测期无 `residual` 行；正常网络 `drift_revoke reason=hard=0`；残差不持续上升。
4. **投掷/放置/松手与物品位姿正确（对齐参照路线）**：T5/T6 连丢第二件起不再留在桌上/被放回桌上；`Throw` 从客机按下瞬间位姿出手、落点/方向一致；`Take` 松手落在松手瞬间位置自然落地（不再要求被甩出）；`Place` 正常吸附台面；`event_pose` 以 `matched=event;applied=1` 为主（`Place` 为 `item=na`，`Throw`/`Take` 为 `item=exact`），`event_result` 以 `held=0` 为主。
5. **强制位移回退与自动恢复**：T7 重生/大炮/传送门后按原版落点出现、不被拉回；`drift_revoke reason=forced_move` 与 `forced_move` 成对；约 2 秒后自动重入常驻干预；正常散步 0 误触。T8（若做）看门狗撤销与 2 秒窗口后自动恢复可观测。
6. **诊断 CSV v2 合规**：表头/列数正确；`session_start`/`session_end` 齐全且 `session_start` detail 完整；无值列全为 `-1`；`detail` 严格 `k=v;k=v`；不出现 `payload_registered`/`hello`/`rehandshake`/`ack`/`walk_start`/`walk_end`/`converged*`；旧 8 列文件就地升级正确（T11）。
7. **版本一致**：两台日志含 `[SyncPatchOC2] v0.2.1 已加载`，`version_dropped=0`。

**同时需满足**
8. T1、T2、T10 通过；T4 按需回归按实际情况记录（建议做）；T9 至少出现一次可观测降级或注明受限原因；T11 通过。
9. 正常局 `ack_timeout` / `heartbeat_timeout` / `coord_rejected` / `align_failed` 全 0（或仅 T9 时出现），无熔断。
10. HUD 文案/颜色与 CSV 事件时间一致。
11. 两台 CSV + 日志归档齐全。

**不通过 / 异常时的记录法**
- 记下发生时刻（精确到秒）、哪台机、什么现象（回弹/瞬移/台阶/闪一下/落点错位/徽标不切换或乱切）；
- 立刻截图，并记下当时的 `role`+`entity`、`sid` 与徽标状态；
- 保留该时刻前后各 30 行 CSV 上下文；
- 能复现的写最短复现步骤；不能复现的标"仅一次，时间点如下"。

**已知缺口（如实写进结论）**
- 原版基线组没有结构化 CSV（补丁关不接入通道），只能人工观察。
- 常驻模式取消交还循环后，主机跟随残差与交还/看门狗阈值仍为默认（1.5m / 3s），首轮只收数据，是否调整以实测为准。
- 实际效果是**估算**（`gap×num6`，含单向延迟），不是原版精确值；`效果阈值`（0.05m）与 `效果保持`（2s）的体感合适度需实测。
- 主机平滑跟随 + 速度同步后，若角色被障碍/机关挡住导致目标不可达，残差会上升并最终由看门狗撤销，需在日志中确认原因。
- 按需模式（常开模式=false）仍保留旧交还判据"移动中天然 >0.15m、实际站定约 2 秒交还"，v0.2.0 未改。
- 事件姿态借用与携带物品同步的视觉衔接（尤其连丢/走动中松手）仍待实机确认；`event_result` 的 `held=1` 用于定位原版未接受，`event_pose` 的 `item=none` 表示该次未借用按原版处理。
- v0.2.1 取消了松手速度继承：`Take`（走动中自由放下）物品落在客机松手瞬间位置自然下落，主机侧不再额外给行走方向速度；若实际体感需要"甩出"，需另立方案（不再走速度注入）。

## 4. 结果回收模板

复制下面表到 `local/measurements/<日期>/result.md`，每次运行一行：

| run | 日期 | 场景 | 机器/角色 | 配置差异 | 起止时间 | 现象（人话） | 关键指标 | 结论 |
|---|---|---|---|---|---|---|---|---|
| 01 | 2026-12-__ | T0 原版 | Host+Client | 启用补丁=false | 14:00–14:10 | 客机 3 次回弹，约每 2 分钟 | 人工计数=3 | 基线 |
| 02 | 2026-12-__ | T3 常驻 | Host+Client | 默认（常开=true） | 14:15–14:35 | 客机 0 回弹；走动绿、站定 2 秒回青蓝 | 回弹=0；effect 次数=__；residual p50=__m | 通过 |
| 03 | 2026-12-__ | T4 按需 | Host+Client | 常开模式=false | 14:40–14:50 | 平时原版，触发后绿，稳定交还 | intervene 次数=__；vanilla_corr p50=__m | 回归 |

归档清单（每轮）：`host.csv`、`client.csv`、`host-log.txt`、`client-log.txt`、`result.md`。
对外分享前把 `detail` 列里的玩家名（`user=`）替换为 P1/P2（无需分享原文件，结论与指标足够）。

## 附录 A：T4 延迟注入（clumsy，免费开源）

1. 下载 clumsy（GitHub 项目 `jagt/clumsy`）的 release zip，解压后**以管理员身份运行**（依赖 WinDivert 驱动，杀软拦截时放行）。
2. 只勾选 **Lag**；`Jitter`、`Drop`、`Duplicate`、`Throttle` 全部不勾、填 0。
3. **Filter** 一栏限定只影响这台机与对方之间的包：
   - 两机同一局域网、直连时：`udp and (ip.SrcAddr == <对方IP> or ip.DstAddr == <对方IP>)`
   - 不确定是否走 Steam 中继时：直接填 `udp`（只影响本机 UDP，测完立刻取消勾选，别长开）。
4. **校准**：clumsy 会让收发两个方向都变慢，CSV 的 `rtt` 大约 = 原基线 + 2 × Lag。
   先跑 1 分钟拿基线（正常 <20ms），要打到 100 / 150 / 200ms，就取 Lag ≈（目标 − 基线）÷ 2，
   例如基线 10ms → Lag 填 45 / 70 / 95。最终以 CSV 里 `rtt` 的 p50 实值为准，不必精确。
5. 每档 5 分钟，只记录 `residual`（效果保持期）与 `rtt`、`effect_*`；测完取消勾选 Lag。
   若出现 `ack_timeout` / 频繁 `packet_loss` / `drift_revoke`，先确认没误勾 Drop，再看数值是否合理。
