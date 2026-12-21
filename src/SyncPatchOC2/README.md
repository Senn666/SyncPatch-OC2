# SyncPatchOC2 构建说明

## 环境

- .NET SDK（本机实测 8.0.300 / 10.0.301 均可）+ `Microsoft.NETFramework.ReferenceAssemblies.net35` 1.0.3（已缓存）
- 目标框架：`net35`；BepInEx 5 x86；Windows / Steam 版 Overcooked! 2（Unity 2017.4.8f1 / Mono）

## 构建

游戏目录不写入仓库，构建时通过参数或环境变量注入：

```bash
# 方式 A：命令行参数
dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj \
  -p:GameRoot="<Steam 库>/steamapps/common/Overcooked! 2"

# 方式 B：环境变量
export OC2_SYNCPATCH_GAMEROOT="<Steam 库>/steamapps/common/Overcooked! 2"
dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj
```

产物：`src/SyncPatchOC2/bin/Debug/SyncPatchOC2.dll`（`.gitignore` 已排除 bin/obj）。
**本插件不会自动部署到游戏目录**；请手动取用产物。

## 引用程序集

全部来自游戏目录，`<Private>false</Private>`，不随产物复制：

| 引用 | 来源 |
|---|---|
| BepInEx / 0Harmony | `BepInEx/core/` |
| UnityEngine / CoreModule / PhysicsModule / IMGUIModule / Assembly-CSharp | `Overcooked2_Data/Managed/` |

BitStream（`BitStreamWriter` / `BitStreamReader`）类型在 `Assembly-CSharp.dll` 内，无需单独引用。

## 配置段一览

生成于 `BepInEx/config/`（首次运行后可见）。补丁默认关闭、徽标常驻：

| 段 | 关键项 | 默认 | 含义 |
|---|---|---|---|
| General | PatchEnabled | false | 主开关；关时行为与原版一致；运行中切换即时生效 |
| Diagnostics | Enabled / VerboseLog / CsvEnabled / CsvMaxRows | true / false / true / 5000 | 本地日志与 CSV 诊断 |
| Handshake | IntervalSeconds / TimeoutSeconds / EntityRescanSeconds | 1 / 3 / 1 | hello/heartbeat 握手、心跳超时、换关实体重探测（无独立开关，随主开关） |
| Coord | SendHz | 10 | 坐标 + 朝向持续上报频率（Hz，夹在 2–30）；事件瞬间补发不受此限 |
| Handover | SoftEnabled / ConvergeThresholdMeters / ConvergeTimeoutSeconds | true / 0.2 / 2 | 软切换收敛阈值与超时 |
| Safety | MaxCorrectionSpeed / MaxSnapDistanceMeters / CircuitMaxFailures / CircuitWindowSeconds | 6 / 2.5 / 8 / 60 | 对齐限速限距、熔断阈值 |
| Probe | Enabled | true | 只读交互逻辑延迟探针（写 CSV，不改行为） |
| FallbackSmooth | Enabled / MaxOffsetMeters / HalfLifeMs | false / 0.38 / 36 | 降级兜底表现层平滑（默认关闭） |
| StatusHud | FontSize / BackgroundAlpha / OffsetX / OffsetY / AlwaysShow / ChangeVisibleSeconds | 14 / 0 / 20 / 20 / true / 3 | 左下角状态徽标 |

## 状态徽标

左下角 IMGUI 小字，始终显示：`SyncPatch` 白色前缀 + 状态词分色——
黄=未启用（补丁关）、红=未生效、绿=生效中。
生效判定：**主机需至少一个客机完成握手并收敛**；**客机需自身握手+收敛**。主机单独开房未握手时显示红，不虚报绿。
客机重新握手（换关/重连导致本地实体变化）时，主机会清除该客机的旧收敛状态并等待重新收敛，
两侧同步回到"未生效"、重新收敛后一起转绿；不会出现客机"未生效"而主机仍"生效中"。
`AlwaysShow=false` 时改为状态变化后显示数秒再隐藏。

> 配置生效方式：hook 随插件加载**常驻安装**，所有回调按开关放行原版。
> 用配置管理器（F1 面板）修改 `PatchEnabled` **运行中即时生效**，无需重启：打开时重置握手并补接通道，
> 关闭时立即放行原版并清理视觉偏移；`[FallbackSmooth] Enabled` 与其余数值项（字号、透明度、SendHz、心跳等）同样即时生效。
> 若直接编辑磁盘上的 `.cfg` 文件，BepInEx 5 不监听文件变化，仍需**重启游戏**后才会读到新值。

## 诊断 CSV

`BepInEx/diagnostics.csv`：`time,role,entity,event,residual,seq,rtt,detail`。
只记事件与偏差采样，不记坐标绝对值；超过 `CsvMaxRows` 覆盖重写。

## 交互逻辑延迟探针（只读）

- 口径：按键 → 客机状态机真正生效（逻辑延迟，不是动画/画面延迟）。
- 客机 CSV 事件 `probe_client`：detail=`action=...;total_ms=...`（未配对超时写 `result=timeout`）。
- 主机 CSV 事件 `probe_host`：detail=`action=...;proc_ms=...`（主机处理该交互事件耗时）。
- 动作：`PickUp` / `Place` / `Take` / `Interact` / `TriggerInteract` / `Throw`。
- 主机与客机时钟不同源，两侧各自记本地毫秒；用 `total_ms - proc_ms` 估算网络+排队部分。
- 纯只读观察，不修改任何参数、返回值或游戏状态；`[Probe] Enabled=false` 或关 CSV 即停止记录。

## 朝向与事件瞬间姿态对齐（v0.1.1，协议 v3）

- `coord` 携带 `Forward`（角色朝向）与 `IsEvent` 标记；默认 10Hz 持续上报（`[Coord] SendHz`）。
- 客机在 `Place` / `Throw` 消息发出瞬间补发一条 `IsEvent` 姿态包（不受 `SendHz` 限制，50ms 最小间隔）。
- 主机每收到 `coord` 即对齐位置 + 朝向，并缓存该实体最近姿态；处理原版 `OnChefEvent` 前先把主机侧角色对齐到这份姿态，再让原版放置/投掷判定照常执行。
- 只提供与原版一致的位姿输入：不改物品判定规则，不改分数与工序，也不解决交互响应延迟（按键到反馈仍走原版主机权威，见 `docs/roadmap.md` R6）。
- CSV 新增 `event_pose` 行：`detail=action=...;matched=event|last;applied=1|0;lag_ms=...`。

## 降级兜底表现层平滑（默认关闭）

- 触发：`FallbackSmooth.Enabled=true` 且本机为客机、**当前未生效**（未握手 / 未收敛）；主机永不启用。
- 做法：FixedUpdate 前后只读差分检测纠正跳跃 → 误差按半衰期衰减、限幅 0.38m；
  仅在 `Camera.onPreCull` 临时偏移子物体 `Chef` 的 localPosition，`Camera.onPostRender` 立即还原。
- 不写根位置 / 物理 / 速度 / 位置记录；`StatusHud` 仍按实际状态显示（不会因此变绿）。
- 安全阀：y 跳变 >0.26m 或水平跳变 >1.55m 清空误差；父物体切换（平台）清空；
  帧时长异常/暂停清空；异常立即全量还原、一次性停用并汇入熔断；
  已加载程序集名含 `smooth` / `rubber` / `jitter` / `snap` 的第三方插件时保守不自启。

## 当前阶段

v0.1.1（协议 `ProtocolVersion=3`）：阶段 3 + 安全/诊断/UI 增强 + 交互逻辑延迟探针 + 降级兜底平滑 +
朝向与事件瞬间姿态对齐。Example 通道双向握手、归属校验、位置+朝向对齐、软切换跳过回弹；
心跳超时降级、换关实体重探测、错误熔断；CSV 诊断与 seq/RTT/丢包、交互延迟探针；状态徽标；
降级期可选表现层兜底（默认关闭）。**协议 v3 不兼容旧版：主机与已安装客机必须同版本，否则直接丢弃旧包。**
**全部运行时行为待私人联机实测**（无第二设备）。
