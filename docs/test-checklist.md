# v0.1.4 测试清单（勾选式）

> 对应 `docs/changelog-v0.1.4.md`、`docs/changelog-v0.1.3.md` 与 `docs/test-card.md` 详细期望。
> 前置：两台 Windows PC 均装 BepInEx 5 x86，产物放到 `Overcooked! 2\BepInEx\plugins\SyncPatchOC2\SyncPatchOC2.dll`，
> **主机与所有客机都是 v0.1.4（协议 v4）**；开始前清掉旧 `BepInEx\diagnostics.csv` 并归档。
> 原始 CSV / 日志存 `local/measurements/<日期>/`，不上传仓库。

## 一、逐项清单

- [ ] **1. 单人启动冒烟**
  - 操作：改 `基础 → 启用补丁=true`；单人启动到主菜单，查看左下角与 `BepInEx\LogOutput.log`。
  - 通过：徽标为**红字 `监测中`**（通道未就绪 = 降级）；日志含 `[SyncPatchOC2] v0.1.4 已加载` 与「补丁开关已开启」；无异常日志。
  - 记录：`____________`

- [ ] **2. 双人进关握手**
  - 操作：主机建私人房，客机加入，两人进 1-1（默认按需配置）。
  - 通过：客机握手前红字 `监测中`，收到 `ack` 后转**青蓝 `监测中`**；主机通道就绪后为青蓝 `监测中`；
    两台 CSV 出现 `payload_registered`（detail=`v4`）、主机 `hello`、客机 `ack`；握手完成 ≤2 秒；无 `version_dropped`、`coord_rejected`。
  - 记录：`____________`

- [ ] **3. 默认按需对局（15 分钟）**
  - 操作：默认配置同房连打 15 分钟（可跨 2–3 关）；客机遇到回弹时留意徽标，结束后看 CSV。
  - 通过：平时按原版运行（青蓝 `监测中`）；连续回弹达到阈值（2s 内 ≥3 次单次 ≥0.25m）后转**绿 `干预中`**，
    干预期内客机体感 0 回弹；趋于稳定后交还回青蓝 `监测中`；
    CSV 有成对的 `intervene_start reason=trigger...` / `intervene_end reason=handover...`（主机侧对应 `intervene_end reason=idle`）；
    正常网络下无 `drift_revoke`。
  - 记录：`____________`

- [ ] **4. 常开模式对照（10 分钟）**
  - 操作：两台改 `按需介入 → 常开模式=true`（可用 F1 运行中切换）；重开一局，主机与客机分别观察移动曲线。
  - 通过：握手后客机立即、主机收到首个 `coord` 后均转**绿 `干预中`**并全程保持；
    客机自身视角与主机看客机视角的移动曲线均平滑、**无台阶/无闪现**；
    CSV 有 `intervene_start reason=always_on`、`residual` 2Hz 采样有基线、无 `converged*` 旧事件、正常网络无 `drift_revoke`。
    测完把 `常开模式` 改回 `false`。
  - 记录：`____________`

- [ ] **5. 干预期投掷 / 放置落点**
  - 操作：在干预期（第 4 项常开模式或第 3 项触发后）客机持物朝目标放置 5 次、投掷 5 次（含走动中、转身瞬间各若干）；主机观察落点与方向。
  - 通过：落点 / 方向与客机按下瞬间一致（无「从别处飞出 / 闪到别桌 / 左右方向偏」）；
    主机 CSV 出现 5+5 条 `event_pose`，`matched=event` 为主、`applied=1` 占绝大多数；无 `align_failed` 暴增。
  - 记录：`____________`

- [ ] **6. 漂移看门狗撤销与恢复（可选）**
  - 操作：常开模式下临时把 `按需介入 → 漂移硬上限（米）` 调到 0.2、`漂移超限时长（秒）` 调到 0.2（或叠加延迟/丢包制造偏差），观察 CSV 与徽标；验证完改回 1.5 / 3。
  - 通过：主机记 `drift_revoke`（detail 含 `reason=hard;residual=...;rtt_ms=...;hard_s=...;user=...`）并下发 `Ack(Ready=false)`；
    客机 `intervene_end reason=revoked`，徽标回青蓝 `监测中`，恢复原版纠正；冷却（5s）后常开模式自动重新转绿 `干预中`；
    2 秒撤销窗口内主机无硬对齐、无异常日志。
  - 记录：`____________`

- [ ] **7. 断网 5 秒降级与恢复**
  - 操作：对局中让客机断网 5 秒（拔网线 / 防火墙临时拦截 / 丢包工具 100% 丢 5 秒）后恢复。
  - 通过：主机出现 `heartbeat_timeout`（及该用户 `intervene_end reason=timeout`）或客机出现 `ack_timeout`；
    徽标转**红字 `监测中`**；恢复后重新握手（`ack`）回青蓝 `监测中`（按需模式）或按触发转绿；
    若整局被 Steam 踢出则记「Steam 先断，结论受限」。
  - 记录：`____________`

## 二、整体判定

- [ ] 三项硬验收全部满足：
  1. 干预期客机 0 回弹（第 3、4 项）；
  2. 各视角曲线平滑无台阶（第 4 项全程、第 3 项干预期）；
  3. 落点准、长局 `residual` 不持续上升、正常网络无 `drift_revoke`（第 5、3、4 项；第 6 项验证撤销链路可用）。
- [ ] 正常局超时类事件全 0（`ack_timeout` / `heartbeat_timeout`）、`version_dropped=0`、`coord_rejected=0`、`align_failed=0`、无熔断。
- [ ] 徽标文案/颜色与 CSV 事件时间一致。
- [ ] 两台 `diagnostics.csv`、`LogOutput.log` 与结果记录已归档到 `local/measurements/<日期>/`。

## 三、异常记录

出现不通过项时：记下精确到秒的时间、哪台机、现象（回弹/瞬移/台阶/闪一下/落点错位/徽标变色）、当时徽标文字与颜色、
`role`+`entity`，并保留该时刻前后各 30 行 CSV；能复现的写最短步骤，不能复现的标「仅一次，时间点如下」。
