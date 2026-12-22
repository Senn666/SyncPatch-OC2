# OC2 SyncPatch

面向私人联机场景的坐标同步机制研究插件：以客机自报坐标为权威，消除主机权威架构下客机本地回弹（rubber-banding）；独立实现，开源发布。

> **安装要求：主机必须安装（权威切换发生在主机侧）；客机自愿安装，谁装谁受益。** 未安装的客机保持原版同步行为，但看到的他人位置与已安装者一致。主机未安装时插件不会启用，房间退回原版行为。
>
> **版本要求：主机与所有已安装的客机必须使用同一版本（当前 v0.1.3，协议 v4）。** 新旧版本混用会直接丢弃对方消息，握手无法建立并显示红色「监测中」降级（日志限流提示「丢弃异版本包 vX」）。

## 范围

- 目标现象：主机权威架构下，客机移动已被网络延迟/丢包打断，主机仍以旧位置纠正客机，表现为“往前走一步又被拉回”。
- v0.1.3 起采用**按需介入**：默认完全按原版运行并只读监测，检测到客机反复回弹才临时介入；介入期主机不再硬对齐坐标，继续用原版输入逐帧模拟作为显示（所有视角保持原版连续曲线），客机跳过原版纠正；投掷/放置判定时主机临时借用客机按下瞬间位姿并在调用返回后立刻还原；稳定后自动交还，漂移超限由主机看门狗撤销干预。**仅改玩家位姿同步，不改分数、配方、工序、操作速度与物品判定逻辑。**
- 运行形态：BepInEx 5 x86 插件，Windows PC，Steam 版 Overcooked! 2（Unity 2017.4.8f1 / Mono）。
- 功能开关：默认关闭补丁；只在显式开启后工作；关闭时行为与原版一致。开启后配置页为中文 7 组（含「按需介入」阈值与「常开模式」），状态徽标三态：黄未开启 / 青蓝监测中 / 绿干预中（降级时显示监测中但变红）。

## 构建

源码与构建说明见 `src/SyncPatchOC2/README.md`。编译基线：net35 + `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3，Unity 程序集引用 `<Private>false</Private>`。

## Disclaimer

This project is an independent, non-commercial research implementation for private/local use.
It changes how player positions are synchronised, using on-demand intervention: the game runs
vanilla by default and the plugin only temporarily takes over when repeated rubber-banding is
detected, handing control back once stable. The host must install the plugin; client
installation is optional — clients without it keep vanilla synchronisation for their own chef but
still see consistent positions from other players. Participants should be informed about the change.
It is not affiliated with, endorsed by, or connected to Team17 Limited or Ghost Town Games Ltd.
All game names, code, and assets remain the property of their respective copyright holders.
Modifying the game client may violate the game's End User License Agreement; any account or
compatibility risk is borne by the user. The plugin does not guarantee compatibility with public
multiplayer lobbies.
