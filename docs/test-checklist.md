# v0.2.1 测试清单（勾选式）

> 对应 `docs/changelog-v0.2.1.md` 与 `docs/test-card.md` 详细期望。
> 前置：两台 Windows PC 均装 BepInEx 5 x86，产物放到 `Overcooked! 2\BepInEx\plugins\SyncPatchOC2\SyncPatchOC2.dll`，
> **两台均使用 v0.2.1（协议 v5）**；开始前把旧 `BepInEx\diagnostics.csv` 归档（或保留一次验证 T11 就地升级）。
> 原始 CSV / 日志存 `local/measurements/<日期>/`，不上传仓库。

## 一、逐项清单

- [ ] **1. 启动冒烟（单人）**
  - 操作：两台 `基础 → 启用补丁=true`；单人启动到主菜单，查看左下角与 `BepInEx\LogOutput.log`。
  - 通过：徽标为**红字 `监测中`**（通道未就绪 = 降级）；日志含 `[SyncPatchOC2] v0.2.1 已加载` 与「补丁开关已开启」；无异常日志；
    cfg 含 `按需介入`：`常开模式`=true、`主机跟随半衰期（毫秒）`=40、`主机跟随最高速度（米/秒）`=15、`主机跟随转向限速（度/秒）`=1440、`效果阈值（米）`=0.05、`效果保持（秒）`=2；`连接`：`坐标上报频率（Hz）`=30；旧默认值已迁移；无 `主机副本追走` 绑定项。
  - 记录：`____________`

- [ ] **2. 双人进关握手与效果切换**
  - 操作：主机建私人房，客机加入，两人进 1-1（默认常驻配置）；客机站定片刻再开始走动。
  - 通过：客机握手前红字 `监测中`，收到 `ack` 后站定为**青蓝 `监测中`**（估算未达 0.05m），开始走动转**绿 `干预中`**；主机通道就绪后为青蓝，收到带效果位的 coord 后转绿；
    两台 CSV 出现 `session_start`（`proto=5`、`mode=always`、`send_hz=30`、`ver=0.2.1`）；客机 `intervene_start reason=always_on`、主机 `intervene_start`（value=残差，detail=`user=...`）；
    走动出现 `effect_start`（客机 value=估算米；主机 value=-1、`src=peer`）；**不应出现** `payload_registered`/`hello`/`rehandshake`/`ack` 行。
  - 记录：`____________`

- [ ] **3. 默认常驻对局（15 分钟）**
  - 操作：默认配置（常开模式=true）同房连打 15 分钟（可跨 2–3 关，含死亡重生、站定/走动交替）；客机留意回弹与徽标，主机留意客机位置与转向。
  - 通过：客机全程 0 回弹；主机看客机位置对得上、移动平滑、转向不甩头；行走绿、站定约 2 秒后回青蓝、再动立即转绿；
    主机随客机效果位同步变绿/回青蓝；`residual` 仅在主机效果保持期按 2Hz 出现，监测期无 `residual` 行；正常网络 `drift_revoke reason=hard`=0；无 `walk_start`/`walk_end`/`converged*`。
  - 记录：`____________`

- [ ] **4. 按需模式回归（可选，10 分钟）**
  - 操作：两台改 `按需介入 → 常开模式=false`（F1 运行中切换）；跑 10 分钟；验完改回 true。
  - 通过：平时按原版运行（青蓝 `监测中`，不发 coord，`vanilla_corr` 达 0.05m 才写行）；触发后转绿（`intervene_start reason=trigger`），效果达标才有 `effect_start`；稳定后交还 `intervene_end reason=handover`，主机 `intervene_end reason=idle`。
  - 记录：`____________`

- [ ] **5. 投掷 / 放置 / 松手起点与落点**
  - 操作：常驻干预期客机持物朝目标放置 5 次、投掷 5 次、走路中松手 5 次（含走动中、转身瞬间）；主机观察物品出手位置、落点与方向。
  - 通过：`Place` 由原版吸附到台面（只借角色姿态）；`Throw` 从客机按下瞬间的位置/朝向出手、落点/方向一致；`Take` 松手物品落在松手瞬间位置自然下落（不再要求被甩出）；
    主机 CSV 出现 `event_pose`（`action=Place|Throw|Take`、`matched=event`、`applied=1` 为主；`Place` 为 `item=na`，`Throw`/`Take` 为 `item=exact`）与 `event_result`（`held=0` 为主）；无 `align_failed` 暴增。
  - 记录：`____________`

- [ ] **6. 连续投掷 / 连丢 / 走路松手压力**
  - 操作：常驻干预期客机：① 连续快速投掷 8–10 次；② 连丢（拿手里一个、桌上放一个、快速丢/拿/丢）5 轮；③ 走动中松手 8–10 次；④ 走动中朝台面放置 5 次。
  - 通过：①/② 每次都能正常出手或放置，第二件及以后不再出现"被放回桌上/留在桌上/丢不出去"；③ 松手落在松手瞬间位置正常落地；④ 台面正常吸附；对应 `event_pose` / `event_result` 行齐全。
  - 记录：`____________`

- [ ] **7. 强制位移回退与自动重入**
  - 操作：常驻干预期下，客机死亡重生 2 次、上大炮 2 次、进传送门 2 次（无相应机关则至少做重生并注明）。
  - 通过：重生/大炮/传送门后角色按原版落点出现、**不被跟随拽回旧位置**；主机 CSV `drift_revoke`（detail 含 `reason=forced_move;trigger=...;hold_s=2.0`），客机 CSV `forced_move`；
    约 2 秒抑制窗口后客机自动重入（`intervene_start reason=always_on`），无需等 5 秒；正常散步 `forced_move`=0。
  - 记录：`____________`

- [ ] **8. 漂移看门狗撤销与自动恢复（可选）**
  - 操作：常驻模式下临时把 `漂移硬上限（米）` 调到 0.1、`漂移超限时长（秒）` 调到 0.2（或叠加延迟/丢包制造持续偏差），验完改回 1.5 / 3。
  - 通过：主机记 `drift_revoke`（`reason=hard`）并下发 `Ack(Ready=false)`；客机 `intervene_end reason=revoked`，徽标回青蓝/降级态，恢复原版纠正；
    2 秒撤销窗口内主机停止跟随、忽略在途 coord；窗口结束后自动重新介入（`intervene_start reason=always_on`）。
  - 记录：`____________`

- [ ] **9. 断网 5 秒降级与恢复**
  - 操作：对局中让客机断网 5 秒（拔网线 / 防火墙临时拦截 / 丢包工具 100% 丢 5 秒）后恢复。
  - 通过：主机出现 `heartbeat_timeout`（及该用户 `intervene_end reason=timeout`）或客机出现 `ack_timeout`；徽标转**红字 `监测中`**；恢复后重新握手并回青蓝/走动转绿；若整局被 Steam 踢出则记「Steam 先断，结论受限」。
  - 记录：`____________`

- [ ] **10. 换关/切场景**
  - 操作：打完一关进入下一关。
  - 通过：客机 CSV 出现 `entity_changed`（`old=`）；若在干预中另记 `intervene_end reason=entity_changed`；新关重新握手后自动进入常驻干预（`intervene_start reason=always_on`）；3 秒内链路恢复。
  - 记录：`____________`

- [ ] **11. 诊断 CSV v2 结构、门控与升级**
  - 操作：退出游戏后检查两台 `diagnostics.csv`（含若保留了旧 8 列文件时的升级结果）；可选把 `诊断表最大行数` 调到 100 跑多次会话验证整会话裁剪。
  - 通过：表头 `time,sid,ver,role,entity,event,value,seq,rtt,detail`；`time` 带日期；`sid=yyyyMMdd-NN` 同日递增；`ver=0.2.1`（旧行 `legacy`）；
    `session_start` detail 含 `proto=5;send_hz=...;mode=...;effect_thr=...;effect_hold=...;follow_half_ms=...;follow_max_mps=...;turn_dps=...;patch=...;diag=...;probe=...`；`session_end reason=quit`；
    无值数值列全为 `-1`；`detail` 严格 `k=v;k=v`；无 `payload_registered`/`hello`/`rehandshake`/`ack`；`residual` 仅在主机效果保持期；
    旧文件升级后旧行 `sid=-1`、`ver=legacy`、旧 `residual` 按事件迁入 `value`、`entity/seq=0→-1`；裁剪整会话删最旧并保留当前会话 `session_start`。
  - 记录：`____________`

## 二、整体判定

- [ ] 七项硬验收全部满足：
  1. 默认常驻模式干预期客机 0 回弹；主机位置对得上、平滑无台阶/甩头（第 3 项）；
  2. 实际效果 HUD 语义正确：青蓝 `监测中`（无效果）/ 绿 `干预中`（估算 ≥0.05m 并保持 2s）/ 降级红 `监测中`，CSV `effect_start/end` 一致（第 2、3 项）；
  3. `residual` 仅在主机效果保持期 2Hz 写，监测期无行；正常网络无 `drift_revoke reason=hard`（第 3 项）；
  4. 投掷/放置/松手位姿与落点正确、连丢不回桌、连续投掷不丢，`event_pose` 以 `matched=event;applied=1` 为主（`Place` `item=na`，`Throw`/`Take` `item=exact`）、`event_result` 的 `held=0` 为主（第 5、6 项）；
  5. 强制位移不被拉回、`drift_revoke reason=forced_move` 与 `forced_move` 成对、约 2 秒后自动重入常驻，正常散步 0 误触（第 7 项）；
  6. 诊断 CSV v2 结构/会话行/`-1` 哨兵/`detail` 规范/移除的握手事件/旧文件升级全部符合 `docs/diagnostics.md`（第 11 项）；
  7. 两台日志含 `v0.2.1 已加载`、`version_dropped=0`（第 1、2 项）。
- [ ] 正常局 `ack_timeout` / `heartbeat_timeout` / `coord_rejected` / `align_failed` 全 0（或仅第 9 项时出现），无熔断。
- [ ] 徽标文案/颜色与 CSV 事件时间一致。
- [ ] 两台 `diagnostics.csv`、`LogOutput.log` 与结果记录已归档到 `local/measurements/<日期>/`。

## 三、异常记录

出现不通过项时：记下精确到秒的时间、哪台机、现象（回弹/位置对不上/台阶/甩头/闪一下/出手位置错/落点错位/丢不出去/松手落原地/重生被拉回/徽标不切换或乱切/CSV 结构异常）、当时徽标文字与颜色、
`role`+`entity`+`sid`，并保留该时刻前后各 30 行 CSV；能复现的写最短步骤，不能复现的标「仅一次，时间点如下」。
