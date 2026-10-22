# PluginAbstractions —— 插件契约程序集

这是宿主（ThisDLL 主程序）与全部插件（`plugins/apps/*`、`plugins/cameras/*`）之间**唯一的耦合点**。
现场存在新旧 DLL 混用的情况，因此本程序集的变更纪律比代码风格更重要。

## 变更纪律（三条，都是事故换来的）

1. **只增不改不删。**
   - 禁止给 `IPluginContext` 加方法：接口方法表变化会让现场残留的旧插件 DLL 直接
     `TypeLoadException`（启动即崩）。新能力一律走「独立可选接口 + 插件 `ctx as IXxx` 探测」。
   - 契约接口加方法同理；新增一个**全新的**接口是允许的。

2. **可选能力接口的两份实现必须同步。**
   宿主有两份上下文实现：`AppPluginHost.ScopedContext`（插件作用域）与
   `PluginContextAdapter`（主程序适配器）。新增可选能力接口时漏实现任何一边，
   插件的 `ctx as IXxx` 会拿到 null——**静默失效，无任何报错**。
   现在能力转发统一继承 `PluginCapabilityBase`（新增能力只改基类一处），
   `tests/ThisDLL.Tests/PluginCapabilityForwardingTests.cs` 会反射校验，少实现即失败。

3. **行为类不依赖宿主类型。**
   本程序集里允许有「纯逻辑、可单测」的行为类（现状：`IdleWait`、`IdleGatedTaskService`、
   `TaskCompletionStore`、`PluginCapabilityBase`），但它们只准依赖本程序集与 BCL——
   依赖宿主类型会把契约程序集变成宿主的下水道，插件被迫拖上整个宿主。

## 新增一个插件可选能力的步骤

1. 在本程序集新增接口（如 `IXxxCapability`）；
2. 在 `PluginCapabilityBase` 上实现它（暴露 protected virtual 核心 + 公开入口）；
3. `ScopedContext` / `PluginContextAdapter` 按需覆写核心（默认行为=放行/退化）；
4. 跑 `IdleGatedTaskServiceTests` 之外的 `PluginCapabilityForwardingTests`——它会反射出
   全部能力接口并断言基类与两份上下文都实现了。

## 插件侧约定

- 插件工程只允许引用本程序集（参考 `plugins/apps/*/*.csproj`）；
- 任务服务直接继承 `IdleGatedTaskService`（检测循环 + 空闲门控 + 等待日志节流都在骨架里），
  **不要**自己再写一份循环——两个插件曾各写一份并发生漂移；
- 出站请求统一挂 `PluginTerminalAuth.CreateHandler()`（自动附加 X-Terminal-Key）。
