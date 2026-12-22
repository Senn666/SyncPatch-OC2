# v0.1.5 变更说明：干预期主机平滑跟随 + 投掷/放置携带物品同步

> 协议保持 `ProtocolVersion=4`（与 v0.1.3 / v0.1.4 报文兼容，与 v0.1.2 及更早不互通）；因平滑跟随与物品同步均在主机侧，**主机必须更新到 v0.1.5**，客机建议一并更新。

## 一、背景

v0.1.4 实测（15:06–15:22）日志与 `diagnostics.csv` 显示，删除静止漂移误撤销后仍有两类问题：

- **干预期主机位置对不上**：v0.1.3 起干预期主机完全不跟随客机上报位置、只跑原版模拟；停步滞后约 0.35–1.15m，残差 p95 约 0.79m、最大 4m 以上，主机看客机与客机实际位置明显偏离。
- **投掷/放置起点错位**：事件姿态借用只搬了角色，携带物品的物理容器与物品本体未同步；`Place`/`Throw` 仍在主机旧位置出手（`event_pose applied=1` 只说明角色借用成功）。另有 1 次 `Place` 因残差 4.935m 超过 2.5m 借用上限而 `applied=0`。

## 二、改动内容

1. **主机平滑跟随（A1 + A2a + D1）**：干预期在 `PlayerControls.FixedUpdate` 后置按指数趋近客机最近上报位置/朝向，默认半衰期 80ms、最高速度 6m/s，用 `MovePosition/MoveRotation` 写入刚体，不直接改 `velocity`；不外推，目标超过 0.5 秒未更新即停止跟随、交还原版模拟。新增配置 `按需介入 → 主机跟随半衰期（毫秒）`（10–500，默认 80）、`主机跟随最高速度（米/秒）`（0.5–20，默认 6）。
2. **残差语义与判据（D1）**：`residual` 改在跟随之后的主机位置与最近上报位置之间测量；客机交还（≤0.15m 连续 2s）与看门狗（漂移硬上限 1.5m / 漂移超限时长 3s）阈值暂不变，先实测再调。
3. **携带物品同步（B1）**：主机在 `OnChefEvent` Prefix 借用姿态时，同时按同一刚体变换把角色当前携带的物品本体与物理容器移到事件位姿（保留原值）。原版返回后角色立刻还原；物品仍挂在角色身上（未脱离）则物品与容器一并还原；已被投出或放下（脱离携带）则不还原，让它从事件位姿自然飞出/落下。
4. **事件借用距离（C1a）**：`同步与保护 → 事件姿态最大借用距离（米）` 默认 2.5 → **6**；旧配置中仍为 2.5 的值自动迁移为 6。主机仍即时处理事件，不等待姿态包（`matched=last` 时继续用最近坐标）。
5. **文档与配置**：README、src README、diagnostics、faq、sync-flow、compliance、test-card、test-checklist、roadmap 全部同步；公共协议仍为 v4，无新增网络消息或外部请求。

## 三、协议与兼容性

- 协议 `ProtocolVersion=4` 未变，报文布局未变；v0.1.5 与 v0.1.3 / v0.1.4 可互通；与 v0.1.2 及更早不互通（旧包直接丢弃并限流记 `version_dropped`）。
- 平滑跟随、携带物品同步、借用距离 6m、残差测量时点全部在主机侧；主机必须更新到 v0.1.5 才生效，客机不更新虽可握手但无法获得新行为，建议全员 v0.1.5。
- **不保证**：按键后的交互响应延迟（仍走原版主机权威链路）、物品两端瞬时同步；介入前最初几次回弹无法避免；跟随使用 `MovePosition` 且不改速度，实际曲线与阈值需两机实测确认。

## 四、涉及文件

| 文件 | 改动 |
|---|---|
| `src/SyncPatchOC2/Net/ChannelHub.cs` | 新增主机跟随目标与 `StepHostFollow`（指数趋近 + 限速、0.5s 过期、仅干预中）；清理路径移除跟随状态；坐标处理记录跟随目标、事件借用不变 |
| `src/SyncPatchOC2/Net/HostAuthority.cs` | 扩展 `PoseBorrow`/`ItemBorrow`；借用时同步携带物品本体与容器；还原时仅还原仍在携带的物品；未携带物品留在事件位姿 |
| `src/SyncPatchOC2/Patch/HostFollowPatch.cs`（新增） | `PlayerControls.FixedUpdate` Postfix → `PatchRuntime.OnHostPlayerFixedUpdate` |
| `src/SyncPatchOC2/Patch/PatchRuntime.cs` | 新增 `OnHostPlayerFixedUpdate` 入口（开关/熔断/角色/异常兜底） |
| `src/SyncPatchOC2/Config/PluginConfig.cs` | 新增两项主机跟随配置；事件借用距离默认 2.5→6 且旧默认值自动迁移 |
| `src/SyncPatchOC2/PluginInfo.cs` | 版本号 `0.1.5` |
| `README.md`、`docs/{diagnostics,faq,sync-flow,compliance,roadmap,test-card,test-checklist}.md`、`src/SyncPatchOC2/README.md` | 同步 v0.1.5 口径、配置表、测试预期与验收 |

## 五、验收建议

沿用 `docs/test-checklist.md` 与 `docs/test-card.md`，四项硬验收：

1. **干预期客机 0 回弹**：常开模式全程、按需模式 `intervene_start`→`intervene_end` 之间 0 回弹。
2. **各视角曲线平滑无台阶**：常开模式全程、按需干预期，客机自身视角、主机看客机与其他视角均与原版连续曲线一致。
3. **主机看客机位置对得上**：干预期 `residual` p50/p95 较 v0.1.4 的约 0.79m p95 明显下降且不持续上升；正常网络下无 `drift_revoke`。
4. **投掷/放置从客机位置出手且落点准**：物品从客机按下瞬间的位置/朝向飞出，落点与方向正确；`event_pose` 以 `matched=event;applied=1` 为主；正常网络无 `drift_revoke`（T7 可验证撤销链路）。

## 六、构建与发布

- 编译：`dotnet build src/SyncPatchOC2/SyncPatchOC2.csproj -p:GameRoot="<Overcooked! 2>"`，0 警告 0 错误。
- 产物：`src/SyncPatchOC2/bin/Debug/SyncPatchOC2.dll`（GitHub Release 附件 `SyncPatchOC2.dll`，SHA-256 见 Release 页与提交记录）。
- 版本标签：`v0.1.5`；仓库仍为私有，仅供私人联机研究。
