# 实测测试卡（G0）

> 目的：两台机器完成一次有据可查的实测，判定"替代品是否成立"，并为 G1 收集基线。
> 用法：照 §1 顺序执行、对照 §2 查 CSV、按 §3 判定、用 §4 回填结果。
> 原始文件（CSV / 日志 / 记录）**只存 `local/measurements/`，不上传仓库**（已被 `.gitignore` 排除）。

## 0. 准备

| 项 | 要求 |
|---|---|
| 机器 | 两台 Windows PC（主机=Host，客机=Client），Steam 正版 Overcooked! 2，**版本一致** |
| 依赖 | 两台均装 BepInEx 5 x86；插件产物置于 `Overcooked! 2\BepInEx\plugins\SyncPatchOC2\SyncPatchOC2.dll`（BepInEx 会递归加载 plugins 子目录） |
| 配置 | `Overcooked! 2\BepInEx\config\com.senn.oc2.syncpatch.cfg`（首次启动后自动生成） |
| 对时 | 两机系统时间同步（NTP 或手动），误差 < 1 秒；否则跨机时间线对不上 |
| 网络 | 默认真实网络；T4 延迟注入需要限速/丢包工具（可选，本机不强制） |

**启动自检**（每台机各做一次）
1. 清掉旧 `BepInEx\diagnostics.csv`（重命名归档）。
2. 启动游戏到主菜单，徽标左下角出现黄色 `SyncPatch 未启用`（默认配置）。
3. 看 `BepInEx\LogOutput.log` 含 `[SyncPatchOC2] v0.1.2 已加载`（两台必须同版本；协议 v3 与旧版不互通）。
4. 确认 `com.senn.oc2.syncpatch.cfg` 已生成且含 General / Diagnostics / Probe / FallbackSmooth / Handshake / Coord / Handover / Safety / StatusHud 各段（`[Coord] SendHz` 默认 10）。

**A/B 对照与测试配置**
- 原版基线组（T0）：`PatchEnabled=false`（默认），跑一局记录体感。
- 补丁组（T1 起）：两机都改 `[General] PatchEnabled=true` 即可（单一开关；旧 cfg 里若残留
  `[Handshake] Enabled=false` 已废弃、不影响）。其余保持默认（SoftEnabled=true、阈值 0.2m、
  超时 2s、心跳 3s、熔断 8 次/60s）。
  **切换方式**：用配置管理器（F1 面板）改 `PatchEnabled`，运行中即时生效、无需重启（打开即重置握手并接入，关闭即放行原版）；
  若直接编辑磁盘 cfg 文件，仍需重启两台游戏才能读到（BepInEx 5 不监听磁盘 cfg 变化）。
- 原版组也可以直接"不装插件"或只用默认关补丁；注意：**补丁关时不会接入通道、不产生同步类 CSV 事件**，
  原版基线只能靠人工观察与游戏日志，这是当前已知缺口。

## 1. 场景步骤

| # | 场景 | 操作 | 预期 | 通过标准 |
|---|---|---|---|---|
| T0 | 原版基线（A/B 用） | 关补丁，主客双人进一关跑 5–10 分钟；客机在"走一步被拉回"时记下次数/时间点 | 客机周期性被纠正回退、位置顿挫 | 记录到至少 1 次可复现的回弹（或 0 次，则记"原版未复现"，同样是有效结论）；只记人工观察 |
| T1 | 启动冒烟 | 补丁组配好、开 `PatchEnabled=true`；单人启动到主菜单 | 徽标红 `SyncPatch 未生效`（未进多人/无客机，不算生效）；日志有"补丁开关已开启" | 徽标颜色正确、cfg 被读取、无异常日志 |
| T2 | 建房进关 | 主机建私人房、客机加入；两人进 1-1 | 主机进关后仍红，**客机握手+收敛后主机才转绿**；客机先红后绿；两台 CSV 出现 `payload_registered`、`ack`、`converged` | 进关后 3 秒内**两侧**都转绿；`hello`→`ack` ≤ 2 秒 |
| T3 | 正常对局 | 同房连打 15 分钟（可跨 2–3 关） | 客机无可见回弹；双方看到对方位置与朝向一致；徽标稳定绿 | 客机体感 0 次回弹；CSV 正常事件完整、零超时/零拒绝/零熔断；残差与 RTT 有基线值 |
| T3b | 投掷 / 放置落点（v0.1.1） | 客机持物朝目标放置 5 次、投掷 5 次，含走动中与转身瞬间各若干；主机观察落点与方向 | 落点 / 方向与客机按下瞬间一致；主机 CSV 出现 `event_pose` 行 | 不再出现明显错位（从别处飞出 / 闪到别桌 / 左右方向偏）；`matched=event` 为主，`matched=last` 占比低 |
| T4 | 延迟注入（可选，R1 输入） | 客机侧限速/加延迟：100ms → 150ms → 200ms，每档 5 分钟 | 仍应无回弹；记录各档 `residual` 与 `rtt` 分布 | 每档结束时 `residual` p50/p95、`rtt` p50 有记录；`ack_timeout` 不因延迟高（<200ms）而出现 |
| T5 | 断网 5 秒（降级） | 对局中让客机断网 5 秒（拔网线/防火墙临时拦截/丢包工具 100% 丢 5 秒）后恢复；若整局被 Steam 踢出也有效，记录即可 | 主机侧出现 `heartbeat_timeout`（或客机 `ack_timeout`），徽标转红；恢复后重新握手回绿 | 降级可观测、有记录；若游戏掉线则记为"Steam 先断，结论受限" |
| T6 | 换关/切场景 | 打完一关结算进入下一关 | 客机 CSV 出现 `entity_changed`（`old=` 旧 ID）；重新 `ack` / `converged`；徽标短暂红后回绿 | 新关进关后 3 秒内客机回绿；无 `coord_rejected`/`align_failed` 暴增 |
| T7 | 收尾归档 | 退出游戏，把两台 `diagnostics.csv`、`LogOutput.log` 复制到 `local/measurements/<日期>/` 重命名 | `host.csv` / `client.csv` / `host-log.txt` / `client-log.txt` 齐全 | 文件齐全、可打开 |

> 若任一步出现过不了的现象，停下、不要继续后面的场景，先按 §3 记录异常再决定继续还是上报。

## 2. CSV 观察清单

文件：`BepInEx\diagnostics.csv`，列：`time,role,entity,event,residual,seq,rtt,detail`
（`time` 为本地时间 `HH:mm:ss.fff`；`residual` 为对齐前偏差、单位米；`rtt` 为秒）。

**事件字典**（`event` 列）

| event | 哪侧记 | 含义 | 正常表现 | 异常意味着 |
|---|---|---|---|---|
| `payload_registered` | 两侧 | Example 通道注册成功（detail=`v3`） | 启动/进多人后各 1 次 | 未出现 = 通道未接入 |
| `hello` | 主机 | 收到客机 hello（detail=玩家名） | 每次进关/重连后出现 | 缺失 = 客机没发/没送达 |
| `ack` | 客机 | 收到主机 ack，握手完成 | 进关后 ≤2 秒，每次握手一次 | 缺失或频繁重复 = 链路不稳 |
| `residual` | 主机 | 坐标对齐前的偏差采样（2Hz；事件包带 `event=1`） | 持续采样，稳态应小于收敛阈值 0.2m 附近 | 持续 >0.2m 或趋势上升 = 对齐跟不上 |
| `event_pose` | 主机 | 处理 ChefEvent 前用上报姿态对齐主机侧角色（detail=`action=...;matched=event|last;applied=1|0;lag_ms=...`） | 每次 Place/Throw 等客机动作出现 1 行，`matched=event` 为主 | `matched=last` 居多 = 事件姿态包晚到/丢失；`applied=0` 居多 = 超距或对齐失败 |
| `converged` | 主机/客机 | 软切换完成（主机对齐收敛 / 客机停止接受原版纠正） | 各 1 次/关 | 缺失 = 永远停在未生效，会一直回弹 |
| `converge_timeout` | 主机 | 超时未收敛，本轮维持原版 | 正常对局应为 0 | >0 = 收敛失败，需要看对应时刻 residual |
| `align_failed` | 主机 | 对齐时实体不存在（detail=entity missing） | 0（偶发 1 次可记） | 频繁 = 实体 ID 对不上 |
| `coord_rejected` | 主机 | 归属校验失败（detail=玩家名） | 0 | >0 = 消息来源/实体不匹配，**重点排查** |
| `packet_loss` | 主机 | 按 seq 间隙统计丢包（detail=丢失数） | 偶发、零星 | 频繁 = 网络差或通道异常 |
| `heartbeat_timeout` | 主机 | 客机心跳超时（detail=玩家名） | 正常对局 0 | >0 且无断网操作 = 误判掉线 |
| `ack_timeout` | 客机 | 主机 ack 超时，恢复原版（detail=restore vanilla） | 正常对局 0 | 非断网时 >0 = 主机侧回包断了 |
| `entity_changed` | 客机 | 本地实体 ID 变化（detail=old=旧ID） | 换关/换房时出现 | 对局中频繁出现 = 重探测误判 |
| `probe_client` | 客机 | 交互逻辑延迟：按键到状态机生效（detail=`action=...;total_ms=...`） | 每次成功交互 1 条；`result=timeout` 应为 0 | 大量 timeout = 交互未被确认或映射缺失 |
| `probe_host` | 主机 | 主机处理交互事件耗时（detail=`action=...;proc_ms=...`） | 与客机同动作成对出现 | 主机侧缺行 = 事件未送达或未处理 |

**正常一局的期望事件顺序**
- 主机：`payload_registered` → `hello` → `residual`* → `converged`
- 客机：`payload_registered` → `ack` → `converged`
- 关与关之间客机多一组：`entity_changed` → `ack` → `converged`

**数值基线（首次实测只记录、不预设及格线；之后作对照）**
- `residual`：p50 / p95 / 超过 0.2m 的占比；
- `rtt`：p50 / p95（客机行最直观）；
- 事件计数：15 分钟正常局应满足 `ack_timeout=0`、`heartbeat_timeout=0`、`converge_timeout=0`、`coord_rejected=0`、`align_failed=0`、`payload_registered` 每侧 ≤ 少量；
- 交互探针：按动作分组记录 `probe_client.total_ms` 的 p50 / p95，与同动作 `probe_host.proc_ms` 的 p50 / p95；`total - proc` 即网络+排队估算；开启 `[FallbackSmooth] Enabled=true` 时另记徽标状态与体感回弹次数。
- 事件姿态：`event_pose` 行中 `matched=event` / `matched=last` 的占比、`applied=1` 占比、`lag_ms` p50 / p95。
- HUD：全程绿（除 T1/T5/T6 的预期变色），变色时刻与 CSV 事件时间对得上。

## 3. 判定

**G0 通过（"替代品成立"）全部满足才成立**
1. T1、T2、T3、T6 通过；T4 有记录（若做）；T5 至少出现一次可观测降级或注明受限原因。
2. T3 的 15 分钟内，客机体感回弹 **0 次**（与原版基线对比）。
3. 正常局 CSV 超时类事件全 0、拒绝/失败全 0、无熔断。
4. HUD 状态与 CSV 事件一致。
5. 两台 CSV + 日志归档齐全。

**不通过 / 异常时的记录法**（给 G1 用）
- 记下发生时刻（精确到秒）、哪台机、什么现象（回弹/瞬移/卡住/不同步/徽标变色）；
- 立刻截图，并记下当时的 `role`+`entity`；
- 保留该时刻前后各 30 行 CSV 上下文；
- 能复现的写最短复现步骤；不能复现的标"仅一次，时间点如下"。

**已知缺口（如实写进结论）**
- 原版基线组没有结构化 CSV（补丁关不接入通道、不产生同步事件），只能人工观察；若需要严格对照，需另立"只读原版探针"任务。
- 残差、RTT 是补丁接管路径上的量，不等同原版纠正幅度，只能作近似指标。

## 4. 结果回收模板

复制下面表到 `local/measurements/<日期>/result.md`，每次运行一行：

| run | 日期 | 场景 | 机器/角色 | 配置差异 | 起止时间 | 现象（人话） | 关键指标 | 结论 |
|---|---|---|---|---|---|---|---|---|
| 01 | 2026-12-__ | T0 原版 | Host+Client | PatchEnabled=false | 14:00–14:10 | 客机 3 次回弹，约每 2 分钟 | 人工计数=3 | 基线 |
| 02 | 2026-12-__ | T2/T3 | Host+Client | 默认补丁组 | 14:15–14:35 | 无回弹 | residual p50=__m p95=__m rtt p50=__ms 事件=... | 通过 |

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
   若出现 `ack_timeout` / 频繁 `packet_loss`，先确认没误勾 Drop，再看数值是否合理。
