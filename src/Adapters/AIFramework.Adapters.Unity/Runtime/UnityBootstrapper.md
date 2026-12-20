# DemoScene 的实时绑定

适用范围为 [DemoScene](../../../../unity/Assets/AIFrameworkDemo/Scenes/DemoScene.unity) 和 [AIFrameworkBehaviour](AIFrameworkBehaviour.cs)。全局装配归属见 [Unity 工程规范](../../../../Doc/04_Unity工程规范.md)。

1. `Awake` 通过 `AIFrameworkApp.EnsureHost()` 借用宿主。开启自动启动时，`Start` 创建实时会话并按 `Scene Units` 顺序绑定对象。首个单位的护盾标签是演示配置。
2. 手动接入先调用 `BeginRealtime` 并确认成功，再调用 `BindUnit` 或 `BindProjectile`。投射物使用实际持有者句柄。逻辑坐标 `Vec2(X, Y)` 对应 Unity 世界的 XZ 平面。
3. 碰撞体与句柄必须同时有效，物理查询才能找到对象。销毁或回收碰撞体前通过 `Spatial.Unregister` 移除旧映射。
4. 演示会在战局结束后收集结果，避免重复调用 `EndAndCollect`。销毁时只清理本场景使用的对象和绑定，不能释放全局宿主。
