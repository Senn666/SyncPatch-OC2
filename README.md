# OC2 SyncPatch

面向私人联机场景的坐标同步机制研究插件：以客机自报坐标为权威，消除主机权威架构下客机本地回弹（rubber-banding）；独立实现，开源发布。

> 当前状态：阶段 0 逆向摸底完成，阶段 1 架构定案，源码骨架搭建中。仓库先保持私有，全部完成并整理后再转公开。
> **安装要求：主机必须安装（权威切换发生在主机侧）；客机自愿安装，谁装谁受益。** 未安装的客机保持原版同步行为，但看到的他人位置与已安装者一致。主机未安装时插件不会启用，房间退回原版行为。

## 范围

- 目标现象：主机权威架构下，客机移动已被网络延迟/丢包打断，主机仍以旧位置纠正客机，表现为“往前走一步又被拉回”。
- 改造方向：玩家坐标的权威判定改由客机本地自报，经主机转发给其他玩家；**仅改坐标同步，不改分数、配方、工序、操作速度与物品判定**。
- 运行形态：BepInEx 5 x86 插件，Windows PC，Steam 版 Overcooked! 2（Unity 2017.4.8f1 / Mono）。
- 使用限制：仅限本地 / 私人联机研究；不接入公开匹配、排行榜或对战；不做作弊得分、账号、额度、时长；不内嵌游戏素材；不发起外部网络请求、远程配置或授权校验。
- 功能开关：默认关闭补丁；只在显式开启后改变坐标同步行为；关闭时行为与原版一致。

## 目录

- `docs/`：可公开的合规边界、诊断口径、FAQ、同步数据流概览、路线图备选（`roadmap.md`）与两机实测测试卡（`test-card.md`）。
- `local/`：仅本地的逆向笔记与环境记录，已通过 `.gitignore` 排除，**不上传 GitHub**。
- `src/`：插件源码。

## 构建

源码与构建说明见 `src/SyncPatchOC2/README.md`。编译基线：net35 + `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3，Unity 程序集引用 `<Private>false</Private>`。

## Disclaimer

This project is an independent, non-commercial research implementation for private/local use.
It changes how player coordinates are synchronised. The host must install the plugin; client
installation is optional — clients without it keep vanilla synchronisation for their own chef but
still see consistent positions from other players. Participants should be informed about the change.
It is not affiliated with, endorsed by, or connected to Team17 Limited or Ghost Town Games Ltd.
All game names, code, and assets remain the property of their respective copyright holders.
Modifying the game client may violate the game's End User License Agreement; any account or
compatibility risk is borne by the user. The plugin does not guarantee compatibility with public
multiplayer lobbies and must not be used in ranked or competitive play.
