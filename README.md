# OC2 SyncPatch

面向私人联机场景，检视并调整本地玩家坐标同步表现的 BepInEx 研究插件；独立实现，开源发布。

> 当前状态：规划完成，源代码尚未开工。仓库先保持私有，全部完成并整理后再转公开。

## 范围

- 目标现象：客机本地坐标回弹（rubber-banding）的只读诊断与表现层平滑。
- 运行形态：BepInEx 5 x86 插件，Windows PC，Steam 版 Overcooked! 2（Unity 2017.4.8f1 / Mono）。
- 使用限制：仅限本地 / 私人联机研究；不接入公开匹配、排行榜或对战；不提供作弊、账号或额度功能；不发起任何网络请求。
- 功能开关：默认关闭补丁，只在显式开启后改变本地表现；关闭时行为与原版一致。

## 目录

- `docs/`：可公开的合规、诊断口径、FAQ 与同步数据流概览。
- `local/`：仅本地的逆向笔记与环境记录，已通过 `.gitignore` 排除，**不上传 GitHub**。
- `src/`：插件源码（阶段 2 起建立）。

## 构建

源码与构建说明将在插件骨架完成后补齐。编译基线：net35 + `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3，Unity 程序集引用 `<Private>false</Private>`。

## Disclaimer

This project is an independent, non-commercial research implementation for private/local use.
It is not affiliated with, endorsed by, or connected to Team17 Limited or Ghost Town Games Ltd.
All game names, code, and assets remain the property of their respective copyright holders.
Modifying the game client may violate the game's End User License Agreement; any account or
compatibility risk is borne by the user. The plugin does not guarantee compatibility with public
multiplayer lobbies and must not be used in ranked or competitive play.
