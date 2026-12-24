# v0.2.1 变更说明：事件物品逻辑对齐参照路线（去速度继承 + 仅 Throw/Take 应用物品位姿 + 客户端挂手校验 + 事件绑定）

> 协议号仍为 **v5**（报文布局不变，与 v0.2.0 报文可互通）；但事件物品的绑定与语义依赖 v0.2.1 两端同时更新。**建议主机与所有客机统一到 v0.2.1**（混装 v0.2.0 时，新主机因绑定 Seq 对不上会拒绝旧客机的事件物品包 → Throw/Take 事件按原版处理，不借用）。

## 背景

两处实测反馈（附主机/伙伴两份 `diagnostics.csv`，v0.2.0）：

1. **连丢**（拿一个、桌上放一个、快速丢/拿/丢）时，第二件偶尔留在桌上不飞；
2. **走动中自由松手**（无目标放下，事件类型 `Take`）时物品被"甩出去"但手感发沉、飞不动。

对照参照项目（Preduction 的公开构建反编译实现）后定位到 v0.2.0 自行加出的四处偏差：

| v0.2.0 偏差 | 造成的现象 |
|---|---|
| `SendEventItemPose` 直接读 `InspectCarriedItem(Default)` 位置，不校验物品是否真的挂在厨师手下 | 连丢快速取第二件时物品尚未挂到手下，快照仍是它在桌上的旧坐标 → 主机按该位姿摆放/投掷，第二件留在桌上 |
| 主机 `_eventItems` 按厨师缓存，`Place`/`Take` 传 `expectItem=0` 不校验物品；事件姿态包与物品包是两条独立报文，没有绑定键 | 上一件物品的快照可被下一次事件消费 → "没有规律"的错位 |
| 主机对**所有动作**（含 `Place`）都覆盖物品精确位置 | 连丢中的"放桌上"动作被塞入错位快照 → 贴桌/留在桌 |
| 客户端采集厨师水平速度，主机在物品脱离后若容器速度 <0.5m/s 就继承该速度 | 走动中松手（`Take`）时物品被塞入水平初速、缺少原版投掷力 → "发沉、飞不动" |

用户拍板：**全量对齐参照路线的事件语义，但保留现有 Example 通道的 v5 双包结构**（不改游戏原生 `ChefEventMessage` 的 bit 流编解码，不合并为单包）。

## v0.2.1 行为

| 项 | v0.2.1 行为 |
|---|---|
| 客户端物品位姿 | `Throw`/`Take` 事件瞬间补发 `OpcodeEventItem=7`；**仅当物品 `transform.IsChildOf(chef.transform)` 才附带当前位姿**；否则回退到 `ClientPlayerAttachmentCarrier.TakeItem` 前缀（服务器确认收起携带物、物品即将脱离手下前）同帧抓取的位姿；都没有则不发。`Place` 不发物品包 |
| 事件绑定 | 物品包的 `Seq` = 同一次事件 coord 的 `Seq`（`_coordSeq`）；主机 `TryTakeEventItem(chef, pose.Seq, …)` 必须 `BoundSeq` 完全一致才消费（未过期 1s），防跨事件串包 |
| 主机应用范围 | **仅 `Throw`/`Take` 应用**客机物品位姿；`Place` 只借用角色姿态，物品落点交给原版吸附/放置逻辑 |
| 主机校验（Throw/Take） | 必须同时满足：物品包绑定 Seq 一致；主机侧该厨师 `InspectCarriedItem(Default)` 非空、`ServerPhysicalAttachment.IsAttached()`、物品是厨师 transform 子节点；`Throw` 还要求 `msg.EntityID` 即该携带物；快照物品实体与主机携带物实体一致。任一不满足 → **整体不借用**，事件按原版在主机侧处理（参照项目 `release` 缺快照即 `return true` 的语义） |
| 速度 | **完全移除**：客户端不再采样速度（物品包 `Velocity` 恒 0，字段保留不用）；主机删除 `EventVelocity` / `ApplyReleasedItemVelocity`，不写任何物品/容器速度。投掷初速与松手后的物理全交回原版 |
| 事件后还原 | 物品仅当 `transform.parent` 仍是借用前那个父节点（仍挂在手下）时还原 `localPosition/localRotation`（及容器位置/旋转）；已投出/放下的物品留在事件位姿，由原版物理接管 |
| HUD / 配置 / CSV 表结构 | 不变（10 列、`ver=0.2.1`）；`event_pose` detail 改为 `action=Place|Throw|Take;matched=event|none;applied=1|0;item=exact|none|na;lag_ms=...`（去掉 `vel=`；`rigid` 不再出现：Throw/Take 无有效物品快照即整体不借用，`Place` 记 `na`） |

## 协议与兼容

- `SyncMessage.ProtocolVersion` 仍为 `5`；报文布局、`EffectActive` 位、`OpcodeEventItem=7` 字段映射均不变；`EventItem.Seq` 语义由"物品包独立序号"改为"配对事件 coord 的 Seq"，`Velocity` 恒 0。
- **v0.2.0 与 v0.2.1 报文互通但不建议混装**：
  - 新主机（v0.2.1）+ 旧客机（v0.2.0）：旧客机物品包 `Seq` 是独立序号，对不上事件 coord 的 `Seq` → 不消费 → `Throw`/`Take` 不借用（按原版处理）；旧客机 `Place` 物品包被忽略。
  - 旧主机（v0.2.0）+ 新客机（v0.2.1）：旧主机仍按旧规则消费，速度字段为 0 时不再继承，但 `Place` 仍可能拿到错位物品包。
  - 结论：**主机与所有客机统一到 v0.2.1**。
- 与 ≤v0.1.8 仍不互通（协议 v4 → v5 的 `version_dropped` 逻辑不变）。

## 涉及文件

| 文件 | 变更 |
|---|---|
| `src/SyncPatchOC2/PluginInfo.cs` | 版本号 `0.2.1` |
| `src/SyncPatchOC2/Net/SyncMessage.cs` | 注释/语义更新（布局不变，仍 v5；`EventItem.Seq`=绑定事件 coord Seq、`Velocity` 恒 0、仅 Throw/Take） |
| `src/SyncPatchOC2/Net/ChannelHub.cs` | `SendEventPose` 返回事件 seq；`SendEventItemPose(uint boundSeq)` 重写（挂手校验 + 同帧 TakeItem 兜底 + 不发速度，无有效物品则不发）；新增 `RememberClientTakeItem` / `ClearClientTakeItemCapture`；`EventItemSnapshot` 增 `BoundSeq`、删 `Velocity`；`TryTakeEventItem(chef, boundSeq, …)` 绑定校验；`HandleServerEventItem` 只接受 `Seq/LastSeq` 非 0；删除 `_eventItemSeq`；版本提示文案 |
| `src/SyncPatchOC2/Net/HostAuthority.cs` | `ItemBorrow` 删速度字段、增 `ParentTransform/ItemLocalPosition/ItemLocalRotation`；`TryBeginEventPoseBorrow` 去掉 `eventItemVelocity`；`EndEventPoseBorrow` 改为父节点未变才还原 `local` 位姿、删除 `ApplyReleasedItemVelocity` 与 `IsStillHeldBy`；新增 `TryGetAttachedHeldItem(chefId, expectItemId, out itemId)`（attached + 子节点 + Throw 实体一致校验） |
| `src/SyncPatchOC2/Patch/PatchRuntime.cs` | `NotifyClientChefEvent` 仅 Throw/Take 发物品包并绑定事件 seq；新增 `NotifyClientTakeItem`；`OnHostChefEventPrefix` 按新语义校验并只对 Throw/Take 传精确物品位姿，CSV detail 去掉 `vel=`/`rigid` |
| `src/SyncPatchOC2/Patch/ProbePatches.cs` | 新增 `[HarmonyPatch(typeof(ClientPlayerAttachmentCarrier), "TakeItem", new[] { typeof(PlayerAttachTarget) })]` 前缀（只读抓取，转发 `PatchRuntime.NotifyClientTakeItem`） |
| 文档 | `docs/changelog-v0.2.1.md`、`README.md`、`src/SyncPatchOC2/README.md`、`docs/{diagnostics,faq,sync-flow,test-card,test-checklist,roadmap}.md` 同步 |

## 验收变化（见 `docs/test-card.md` / `docs/test-checklist.md`）

- **连丢（T6 ①）**：第二件及以后都能正常出手/放置，不再出现被放回桌上的旧位姿；`event_pose` 中 `Place` 为 `item=na`，`Throw`/`Take` 成功借用时为 `item=exact`。
- **走动中松手（T5/T6 ②）**：物品落在客机松手瞬间的位置并由原版物理自然下落（**不再被额外赋予行走方向速度**，不再要求"沿行走方向甩出"）。若 `event_pose` 出现 `action=Take;matched=event;applied=0;item=none`，说明快照无效已按原版处理，观察是否仍出现错位。
- `event_result`（`held=1|0`）与 `drift_revoke`/`forced_move`/`residual` 照旧。

## 发布与待验证

- 构建：Release，`SyncPatchOC2.dll`（net35）。tag `v0.2.1`，GitHub Release 附件同名；仓库仍私有。
- 待两机实测：连丢连续投掷/放置 8–10 次；走动中松手 8–10 次；观察客机自己视角与主机视角的物品出手/落点；核对 CSV 中 `event_pose` 的 `item=exact|none|na` 分布与 `event_result` 的 `held=0` 占比。
