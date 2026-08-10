# Offline No Spoil

`Offline No Spoil` 是由 `VSCN-Studio` 开发的 Vintage Story 纯服务端模组。它在玩家离线期间保护快捷栏、背包和玩家放置的储物容器中的易腐物品，同时通过有界队列和处理上限控制服务器负载。

## 基本信息

- 模组 ID：`offlinenospoil`
- 当前版本：`1.0.0`
- 游戏版本：Vintage Story `1.22.0` 及以上
- 运行端：仅服务端
- 客户端是否必须安装：否

## 功能

- 玩家重新进入服务器后，补偿离线期间快捷栏和背包内食物的腐败进度。
- 递归处理物品属性 `contents` 中的嵌套物品，例如背包内部的食物。
- 为符合配置规则、且在模组启用后由玩家放置的储物方块记录所有者。
- 所有者离线且没有其他在线玩家使用容器时，降低或完全暂停其中食物的腐败。
- 非所有者打开容器期间恢复正常腐败；正常关闭或断线后重新启用保护。
- 只调整 `EnumTransitionType.Perish`，不影响风干、腌制、成熟、融化、硬化或机器转换。
- 玩家库存和容器可以使用不同的腐败倍率及最大补偿时长。
- 支持用方块代码通配符添加其他模组的储物容器。

## 工作规则

### 玩家库存

模组在玩家离线时记录游戏内日历时间。玩家下次完全进入游戏后，快捷栏和背包中的非空槽位会加入分批处理队列。默认倍率为 `0`，即跳过离线期间产生的腐败进度。

模组只能补偿安装并成功记录玩家断线之后的离线时段，不能可靠推算安装前已经发生的离线时间。

### 玩家容器

符合 `ContainerBlockCodePatterns` 的容器在玩家放置时绑定该玩家。所有者在线时，容器内食物正常腐败；所有者离线且无人使用时，按 `ContainerSpoilMultiplier` 运行；其他在线玩家打开容器时恢复正常腐败。

模组不会猜测现有容器的所有者。安装前已经放置、没有本模组所有者数据的容器不会自动获得保护，需要由玩家拆除后重新放置。

### 倍率

- `0`：完全跳过受保护时段的腐败。
- `0.5`：受保护时段只计算 50% 的腐败进度。
- `1`：不跳过腐败，相当于关闭该部分保护。

倍率只作用于离线保护时段，不覆盖物品、地窖或其他模组原有的环境倍率。

## 安装

1. 停止服务器并备份世界。
2. 将 `artifacts/offlinenospoil-1.0.0.zip` 放入服务器的 `VintagestoryData/Mods` 目录，不需要解压。
3. 启动服务器，确认日志出现 `[OfflineNoSpoil] Loaded.`。
4. 首次启动会生成 `VintagestoryData/ModConfig/offlinenospoil.json`。
5. 修改配置后重启服务器使其生效。

客户端不需要安装此模组。压缩包根目录应直接包含 `modinfo.json` 和模组 DLL，不要同时安装 ZIP 与其解压副本。

## 配置

| 字段 | 默认值 | 说明 |
| --- | ---: | --- |
| `Enabled` | `true` | 总开关。 |
| `ProtectPlayerInventory` | `true` | 保护离线玩家库存。 |
| `ProtectPlacedContainers` | `true` | 保护玩家放置的匹配容器。 |
| `PlayerInventorySpoilMultiplier` | `0` | 玩家离线库存的腐败倍率，范围 `0` 到 `1`。 |
| `ContainerSpoilMultiplier` | `0` | 所有者离线且无人使用容器时的腐败倍率，范围 `0` 到 `1`。 |
| `MaxPlayerSkippedHours` | `null` | 单次玩家库存最多跳过的游戏小时数；`null` 不限制。 |
| `MaxContainerSkippedHours` | `null` | 单次容器最多跳过的游戏小时数；`null` 不限制。 |
| `MaxPlayerSlotsPerTick` | `64` | 每个 50 ms 调度周期最多处理的玩家槽位数。 |
| `MaxPlayerSlotsPerSession` | `512` | 单个玩家每次上线最多加入队列的槽位数。 |
| `MaxContainerSlotsPerTick` | `256` | 每个调度周期最多处理的容器槽位成本。 |
| `MaxSlotsPerContainer` | `256` | 单个容器允许处理的最大槽位数。 |
| `MaxNestedDepth` | `8` | 单个槽位内 `contents` 的最大递归深度。 |
| `MaxNestedStacksPerSlot` | `256` | 单个槽位最多检查的嵌套物品数。 |
| `MaxPendingContainerJobs` | `20000` | 容器待处理队列的最大长度。 |
| `MaxOwnerContainersScheduledPerEvent` | `2048` | 一次玩家上线或断线事件最多调度的所属容器数。 |
| `PlayerInventoryClasses` | `hotbar`, `backpack` | 需要保护的玩家库存类型。 |
| `ContainerBlockCodePatterns` | 见配置文件 | 允许保护的容器方块代码通配符。 |

数值会在加载时被校验并限制到安全范围。`MaxSlotsPerContainer` 还会被限制为不高于 `MaxContainerSlotsPerTick`。建议先保留默认预算，只根据实际容器类型调整 `ContainerBlockCodePatterns`。

通配符支持 `*` 和 `?`，匹配不区分大小写。例如：

```json
"ContainerBlockCodePatterns": [
  "game:chest-*",
  "examplemod:foodstorage-*"
]
```

只应加入普通储物容器，不要用过宽的 `*` 匹配所有方块实体或机器。

## 稳定性设计

- 不周期扫描全服已加载容器；容器按所有者和访问者建立索引。
- 登录、断线和容器状态变化只调度有界任务，实际工作由 50 ms tick 队列分批完成。
- 不记录逐容器、逐槽位或逐物品的成功日志。
- 对每 tick、单次登录、单容器、嵌套深度、嵌套数量和队列长度设置硬上限。
- 单个槽位或容器异常会被隔离，避免异常进入服务器主循环。
- 超过槽位上限、队列溢出或处理失败的受影响容器会停止腐败转换，而不会同步执行无上限补偿。
- 玩家离线状态只在世界保存事件中集中序列化，并限制持久化数据大小。

## 验证建议

在正式世界安装前，建议使用测试副本完成以下检查：

1. 玩家携带易腐食物退出服务器，推进游戏时间后重新进入，确认快捷栏和背包获得离线保护。
2. 在模组启用后重新放置测试容器，放入易腐食物并让所有者离线，确认腐败暂停或按倍率减速。
3. 所有者离线期间由另一名玩家打开容器，确认打开期间恢复正常腐败。
4. 检查 `server-main.txt`，确认没有持续刷新的逐物品日志、模组异常或长期 tick 超时。

## 构建与测试

```powershell
dotnet build OfflineNoSpoil.slnx -c Release
dotnet run --project OfflineNoSpoil.Tests/OfflineNoSpoil.Tests.csproj -c Release
./package.ps1
```

生成的发布包位于 `artifacts/offlinenospoil-1.0.0.zip`。

## 许可证

本项目使用 MIT License，详见 `LICENSE`。
