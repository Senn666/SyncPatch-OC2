# OC2 SyncPatch

面向私人联机场景的坐标同步机制研究插件：以客机自报坐标为权威，消除主机权威架构下客机本地回弹（rubber-banding）；独立实现，开源发布。

> **安装要求：主机必须安装（权威切换发生在主机侧）；客机自愿安装，谁装谁受益。** 未安装的客机保持原版同步行为，但看到的他人位置与已安装者一致。主机未安装时插件不会启用，房间退回原版行为。
>
> **版本要求：主机与所有已安装的客机必须使用同一版本（当前 v0.1.1，协议 v3）。** 新旧版本混用会直接丢弃对方消息，握手失败并显示红色「未生效」。

## 范围

- 目标现象：主机权威架构下，客机移动已被网络延迟/丢包打断，主机仍以旧位置纠正客机，表现为“往前走一步又被拉回”。
- 改造方向：玩家坐标与朝向的权威判定改由客机本地自报，经主机转发给其他玩家；投掷/放置瞬间补发事件姿态，让主机判定按客机按下瞬间的朝向与位置计算；**仅改玩家位姿同步，不改分数、配方、工序、操作速度与物品判定**。
- 运行形态：BepInEx 5 x86 插件，Windows PC，Steam 版 Overcooked! 2（Unity 2017.4.8f1 / Mono）。
- 功能开关：默认关闭补丁；只在显式开启后改变坐标同步行为；关闭时行为与原版一致。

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
multiplayer lobbies.
