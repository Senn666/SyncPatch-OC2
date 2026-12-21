# v0.1.2 变更说明：主开关运行中即时生效

- **版本**：v0.1.2（2026-12-21）
- **协议版本**：仍为 v3，与 v0.1.1 互通
- **适用环境**：Overcooked! 2（Steam PC）/ BepInEx 5 x86

## 一、背景

v0.1.1 及之前，补丁 hook 只在插件启动且 `PatchEnabled=true` 时安装一次。运行中通过配置管理器打开开关时，hook 已经错过安装时机，只能打一条「请重启游戏」的警告，开关不生效。

v0.1.2 改为 **hook 随插件加载常驻安装，所有回调统一检查 `PatchEnabled`**，因此主开关与兜底平滑开关都可以在运行中随时切换，无需重启。

## 二、改动内容

### 1. hook 常驻安装
- 插件加载时无条件完成 Harmony 安装与运行时初始化，不再看 `PatchEnabled` 的初始值。
- 所有回调在任何时刻都先检查 `PatchEnabled`：关闭状态放行原版逻辑，行为与原版一致；状态徽标显示黄色「未启用」。

### 2. 运行中切换主开关
- **关 → 开**（`OnPatchEnabled`）：重置握手状态，并尝试补接通道。已经进入多人则当场接入；尚未进入则等进入多人时自动接入。
- **开 → 关**（`OnPatchDisabled`）：立即放行原版行为，重置握手状态，还原并清理兜底平滑产生的视觉偏移，丢弃未配对的交互探针记录。
- 通道收发回调补充 `PatchEnabled` 闸门：关闭后即使回调仍挂在 Mailbox 上，也不再处理任何同步包。

### 3. 兜底平滑开关即时生效
- `VisualFallbackSmoother` 的相机回调（`Camera.onPreCull` / `onPostRender`）改为常驻订阅，是否执行由 `ShouldRun()` 按开关判断。
- 关闭主开关时立即还原所有已应用的渲染偏移，避免残留视觉位移。

### 4. 文档与配置描述
- 更新 `src/SyncPatchOC2/README.md`、`docs/test-card.md` 的配置生效说明与版本号。
- `PatchEnabled` 配置项描述中注明「运行中切换即时生效（无需重启）」。

## 三、配置生效方式

| 操作 | 是否需要重启 |
|---|---|
| 用 ConfigurationManager（F1 面板）修改 `PatchEnabled` | **不需要**，即时生效 |
| 用 ConfigurationManager 修改 `FallbackSmooth.Enabled` | **不需要**，即时生效 |
| 用 ConfigurationManager 修改数值项（字号、透明度、SendHz、心跳、阈值等） | **不需要**，即时生效 |
| 直接编辑磁盘上的 `.cfg` 文件 | **需要**，BepInEx 5 不监听磁盘文件变化 |

- 安装后首次启用也**不再需要重启**：启动游戏后在配置管理器里打开 `PatchEnabled` 即可当场生效。
- 主机与客机各自独立配置，两边都要打开；只开一边时另一边按原版行为运行。
- 切换后握手状态会重置，需要等待 1–3 秒重新收敛，期间徽标为红色「未生效」。

## 四、涉及文件

| 文件 | 改动 |
|---|---|
| `src/SyncPatchOC2/Plugin.cs` | 无条件安装 hook；`Update` 检测开关变化并触发切换回调 |
| `src/SyncPatchOC2/Patch/PatchRuntime.cs` | 新增 `OnPatchEnabled()` / `OnPatchDisabled()` |
| `src/SyncPatchOC2/Patch/VisualFallbackSmoother.cs` | 相机回调常驻订阅；新增 `ResetOnDisable()` |
| `src/SyncPatchOC2/Diagnostics/InteractionProbe.cs` | 新增 `ClearPending()` |
| `src/SyncPatchOC2/Net/ChannelHub.cs` | `OnServerMessage` / `OnClientMessage` 增加 `PatchEnabled` 闸门 |
| `src/SyncPatchOC2/Patch/PatchManager.cs` | 安装日志改为「常驻，由开关控制生效」 |
| `src/SyncPatchOC2/Config/PluginConfig.cs` | 更新主开关描述 |
| `src/SyncPatchOC2/PluginInfo.cs` | 版本号 `0.1.2` |
| `src/SyncPatchOC2/README.md`、`docs/test-card.md` | 同步配置生效说明与版本号 |

## 五、验收建议

1. 启动游戏后徽标为黄色「未启用」，日志含 `补丁 hook 安装完成（常驻；由 PatchEnabled 控制是否生效，运行中可切换）`。
2. 进入多人房间后用配置管理器打开 `PatchEnabled`：日志出现「运行中打开 PatchEnabled：即时生效（无需重启）」，徽标由黄转红，握手收敛后转绿；两侧 CSV 出现 `payload_registered`、`hello`、`ack`、`converged`。
3. 对局中关闭 `PatchEnabled`：日志出现「运行中关闭 PatchEnabled：立即放行原版行为」，徽标转黄，客机恢复原版纠正行为；重新打开后应能重新握手收敛。
4. 在客机未生效（红色/熔断）时打开 `FallbackSmooth.Enabled`：无需重启，日志出现「降级兜底平滑启用」，关闭后视觉偏移立即还原且无残留。
5. 直接编辑磁盘 cfg 修改开关并保存：运行中不生效，重启游戏后读到新值（预期行为）。

## 六、兼容性与边界

- 协议版本仍为 v3，可与 v0.1.1 混用；建议全员更新到 v0.1.2。
- 关闭主开关时 hook 仍常驻，但所有回调均放行原版，行为与原版一致（开销极小）。
- 关闭后已注册的 Example 通道回调不会反注册，但被 `PatchEnabled` 闸门拦截，不处理任何同步包。
- `FallbackSmooth` 默认仍为关闭；仅客机在未握手/未收敛或熔断降级时启用。

## 七、构建与发布

- 提交：`b814d0a`（main）
- 标签：`v0.1.2`
- Release：https://github.com/Senn666/SyncPatch-OC2/releases/tag/v0.1.2
- `SyncPatchOC2.dll`：57,344 字节
- SHA-256：`f8293ba57ee3e2372e4ace2e6d7298e68e47a169f83b07f0d4f11d43c0877e48`
