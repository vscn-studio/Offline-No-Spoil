# Offline No Spoil

`Offline No Spoil` 是由 `VSCN-Studio` 开发的 Vintage Story 双端模组。保护计算只在服务端执行；客户端接收服务端确认的状态，并可在易腐物品提示中显示简洁状态块。

## 基本信息

- 模组 ID：`offlinenospoil`
- 当前版本：`1.6.1-pre.5`
- 游戏版本：Vintage Story `1.22.0` 及以上
- 运行端：服务端保护逻辑 + 客户端状态显示
- 客户端是否必须安装：是（与服务端相同版本）

## 功能

- 玩家重新进入服务器后，补偿离线期间快捷栏和背包内食物的腐败进度。
- 递归处理物品属性 `contents` 中的嵌套物品，例如背包内部的食物，并以独立的槽位与工作量预算限制单 tick 负载。
- 保护私人领地内所有符合配置规则的储物容器，包括模组安装前已有的容器。
- 领地主、领地组以及被授予 `Use` 权限的玩家或组中，只要有人在线，容器便正常腐败。
- 所有授权使用者都离线且无人打开容器时，降低或完全暂停其中食物的腐败。
- 领地外、公共领地、重叠领地和权限无法确认的容器可分别配置是否保护；默认均保护。
- 兜底容器可按最后打开者保护，也可设为无人打开即保护。
- 只调整 `EnumTransitionType.Perish`，不影响风干、腌制、成熟、融化、硬化或机器转换。
- 玩家随身库存和容器均可独立配置离线腐败倍率与补偿上限。
- 双端可在物品提示中显示简洁的 Offline No Spoil 状态块，分别说明腐烂速度和实际上限。
- 支持用方块代码通配符添加其他模组的储物容器。
- 服务端管理员可使用 `/offlinenospoil reload` 热重载配置，无需重启服务器。

## 工作规则

### 玩家库存

模组在玩家离线时记录游戏内日历时间。玩家下次完全进入游戏后，快捷栏和背包中的非空槽位会加入分批处理队列，并按 `PlayerInventorySpoilMultiplier` 跳过离线期间的腐败进度。`0` 表示完全跳过，`0.5` 表示只计算一半，`1` 表示按正常腐败处理。

`MaxPlayerPerishHours` 限制玩家一次离线实际承受的腐败游戏小时数。例如离线 1000 小时、倍率为 `0.2`、上限为 `168` 时，最终只承受 168 小时腐败；设为 `null` 表示不限制。旧字段 `MaxSpoilageHours` 仍可用，但限制的是跳过时长，建议迁移。

启用 `ShowOfflineNoSpoilInfo` 后，客户端会在可腐烂物品提示末尾追加一个固定的短块。玩家库存示例：

```text
Offline No Spoil
离线腐烂速度：20%
实际上限：7 天
```

容器示例（打开一次箱子后，查看箱子方块或其中的食物即可看到）：

```text
Offline No Spoil
无人使用时腐烂速度：20%
打开时腐烂速度：正常
实际上限：7 天
```

提示只显示服务端已经确认的状态，不会在客户端猜测领地权限或策略结果。

状态颜色保持固定含义：青色为模组标识，绿色为已启用的离线/无人使用保护，橙色为正常腐烂，灰色为实际上限。

状态提示只说明 Offline No Spoil 的保护规则，不替代游戏原有的腐烂百分比或剩余时间。玩家库存状态在进入服务器时同步；容器状态在打开容器时同步。容器未打开、策略未建立或权限无法确认时，提示会显示未保护，避免把未知状态误报为防腐。

配置修改后，拥有 `controlserver` 权限的管理员可执行 `/offlinenospoil reload`。命令会保留当前离线记录和访问策略，并刷新倍率、上限、队列预算及在线玩家的状态提示；新配置只影响后续处理，不会回溯已经完成的腐败计算。

队列始终使用玩家进入时捕获的物品引用，因此随后新获得或替换的物品不会误继承旧离线时长。服务器在玩家库存任务尚未完成时重启，无法安全验证该内存快照，该未完成时段会按正常腐烂回退；重启后的新离线会话仍会正常记录和保护。

模组只能补偿安装并成功记录玩家断线之后的离线时段，不能可靠推算安装前已经发生的离线时间。

### 领地容器

符合 `ContainerBlockCodePatterns` 的容器在明确的私人领地内按领地权限保护：领地主、领地所属玩家组、被明确授予 `Use` 的玩家及玩家组都属于授权使用者。任一授权使用者在线时正常腐败；全部离线且无人打开容器时按 `ContainerSpoilMultiplier` 运行。

普通容器的腐烂信息会显示最后打开该容器的玩家名称；尚未打开过时显示“未记录”。

领地外、公共领地、重叠领地和权限无法确认的容器分别由四个 `Protect...Containers` 开关控制。`FallbackContainerProtectionMode: "LastOpener"` 保留最后打开者规则；设为 `"WhenUnattended"` 时不需要最后打开者，只要无人打开便按 `ContainerSpoilMultiplier` 运行。

兜底开关关闭、容器尚未有最后打开者、领地或权限读取失败时，容器正常腐败；无法可靠确认的历史时段不会补偿。

### 陶罐

放置的陶罐会记录最后使用者。未密封且从未取放食物的陶罐按原版速度腐烂；密封且从未使用的陶罐按 `ContainerSpoilMultiplier` 保护。玩家成功用碗或其他原版餐具取食，或成功向空陶罐加入食物后，该玩家会成为最后使用者。私人领地内按普通容器的完整授权策略判断，领地主或任一拥有 `Use` 权限的玩家或组成员在线时正常腐烂；领地外及其他兜底场景按最后使用者是否在线判断。

空手点击、无效餐具或未实际转移食物不会改变最后使用者。陶罐不维护持续打开状态，附近没有权限关系的玩家不会改变腐烂速度。陶罐腐烂信息会显示最后使用者名称；空手右键只刷新信息，不会被记录为使用。原版未密封、密封和配方倍率会继续生效，最终速度为原版陶罐倍率与 Offline No Spoil 倍率的乘积。

### FoodShelves 兼容

安装 FoodShelves 3.x 时，`EnableFoodShelvesCompatibility: true` 会自动保护带封闭开盖状态的 `jar`、`jarlarge`、`coolingcabinet`、`fruitcooler`、`meatfreezer`、`wallcabinet` 和 `fooddisplaycase`，无需把它们加入 `ContainerBlockCodePatterns`，也不需要额外兼容模组。开放式架子、篮子、罐架和展示台不纳入此兼容。适配通过运行时类型检测启用，FoodShelves 不是硬依赖；未安装时不会执行相关逻辑。

FoodShelves 使用直接右键取放而不是标准库存界面。模组会在交互前结算已有食物，只有库存、手持物品或内含物实际改变后才记录最后成功使用者，因此无效点击不会改变 `LastOpener` 策略。冷柜和墙柜的食品舱门打开期间按正常速度腐烂，关门后恢复相应离线策略；门状态随方块实体存档恢复。FoodShelves 自身的冷藏、地窖和全局倍率仍与 Offline No Spoil 倍率相乘。

兼容补丁也会修复 FoodShelves 3.x 在首次同步后把空动画网格写入共享缓存的问题。该问题可使水果冷藏柜等柜体不可见但仍可选中、交互，并在客户端日志出现 `meshdata cannot be null`。补丁会跳过无效缓存并补建缺失网格；已有动画渲染器保留，由 FoodShelves 继续管理门动画。升级后需重启客户端，再确认柜体显示、开关门和重新进入游戏均正常。

`1.6.1-pre.5` 进一步修复已保存动画状态导致的柜体消失：柜门或抽屉打开、柜内有冰或水时，FoodShelves 可能在创建渲染器前跳过柜体网格生成，此时不会出现空网格报错。补丁会在动画决定是否接管渲染之前建立缺失网格和渲染器。测试时应同时检查空柜、装冰/水的柜子以及开门状态下重新进入游戏。

### 倍率

- `0`：完全跳过受保护时段的腐败。
- `0.5`：受保护时段只计算 50% 的腐败进度。
- `1`：不跳过腐败，相当于关闭该部分保护。

`PlayerInventorySpoilMultiplier` 只作用于玩家库存的离线补偿，`ContainerSpoilMultiplier` 只作用于满足保护条件的容器。两者都不覆盖物品、地窖或其他模组原有的环境倍率。

## 安装

1. 停止服务器并备份世界。
2. 将 `artifacts/offlinenospoil-1.6.1-pre.5.zip` 放入服务器的 `VintagestoryData/Mods` 目录，不需要解压。
3. 将同一个压缩包也放入客户端的 `VintagestoryData/Mods` 目录；客户端必须与服务端使用相同版本。
4. 启动服务器，确认日志出现 `[OfflineNoSpoil] Loaded.`。
5. 首次启动会生成 `VintagestoryData/ModConfig/offlinenospoil.json`。
6. 修改配置后执行 `/offlinenospoil reload` 使其生效；也可以按需要重启服务器。

客户端会注册兼容的容器行为、接收状态同步并显示物品提示；腐烂倍率、离线补偿和权限判断仍只在服务端执行。压缩包根目录应直接包含 `modinfo.json` 和模组 DLL，不要同时安装 ZIP 与其解压副本。

## 详细教程

- [中文使用手册](offlinenospoil-usage-tutorial.html)：安装、领地与最后打开者规则、完整配置、限制、测试流程和常见问题。
- [English user guide](offlinenospoil-usage-tutorial.en.html)：complete English installation, configuration, rules, limits, testing, and troubleshooting guide.

## 配置

| 字段 | 默认值 | 说明 |
| --- | ---: | --- |
| `Enabled` | `true` | 总开关。 |
| `ProtectPlayerInventory` | `true` | 是否处理离线玩家库存；倍率由 `PlayerInventorySpoilMultiplier` 控制。 |
| `ProtectPlacedContainers` | `true` | 保护私人领地内的匹配容器。 |
| `ProtectUnclaimedContainers` | `true` | 保护领地外容器；具体规则由 fallback 模式决定。 |
| `ProtectPublicClaimContainers` | `true` | 保护公共领地容器；具体规则由 fallback 模式决定。 |
| `ProtectOverlappingClaimContainers` | `true` | 保护重叠领地容器；具体规则由 fallback 模式决定。 |
| `ProtectUnknownClaimContainers` | `true` | 保护权限无法确认的容器；具体规则由 fallback 模式决定。 |
| `EnableFoodShelvesCompatibility` | `true` | 自动适配 FoodShelves 3.x 七类封闭容器的直接取放、最后使用者和食品舱门状态；无需额外白名单。 |
| `ShowOfflineNoSpoilInfo` | `true` | 在客户端物品提示中显示 Offline No Spoil 腐烂状态块。 |
| `PlayerInventorySpoilMultiplier` | `0` | 玩家离线时的库存腐败倍率；`0` 完全跳过、`0.5` 只跳过一半、`1` 正常腐败。 |
| `ContainerSpoilMultiplier` | `0` | 全部授权使用者离线且无人打开时的容器腐败倍率。 |
| `MaxPlayerPerishHours` | `null` | 单次玩家离线实际最多承受的腐败游戏小时数；`null` 不限制。 |
| `MaxContainerPerishHours` | `null` | 单次容器实际最多承受的腐败游戏小时数；`null` 不限制。 |
| `MaxSpoilageHours` | `null` | 旧字段：单次玩家登录最多跳过的腐败小时数。 |
| `MaxContainerSkippedHours` | `null` | 旧字段：单次容器最多跳过的腐败小时数。 |
| `FallbackContainerProtectionMode` | `LastOpener` | `LastOpener` 要求最后打开者离线；`WhenUnattended` 只要无人打开就保护。 |
| `MaxPlayerSlotsPerTick` | `64` | 每个 50 ms 调度周期最多处理的玩家槽位数。 |
| `MaxPlayerWorkPerTick` | `1024` | 每个调度周期的玩家嵌套物品工作量预算。 |
| `MaxPlayerSlotsPerSession` | `512` | 单个玩家每个调度周期最多处理的槽位数；超过后会由同一会话游标在后续周期继续，不会截断保护。 |
| `MaxContainerSlotsPerTick` | `256` | 每个调度周期最多处理的容器槽位成本。 |
| `MaxContainerWorkPerTick` | `4096` | 每个调度周期的容器嵌套物品工作量预算。 |
| `MaxSlotsPerContainer` | `256` | 单个容器允许处理的最大槽位数。 |
| `MaxNestedDepth` | `8` | 单个槽位内 `contents` 的最大递归深度。 |
| `MaxNestedStacksPerSlot` | `256` | 单个槽位最多检查的嵌套物品数。 |
| `MaxPendingContainerJobs` | `20000` | 容器待处理队列的最大长度。 |
| `MaxDeferredContainerJobs` | `20000` | 预留给主队列已满后的有界延后重试容量。 |
| `MaxPendingPlayerJobs` | `1024` | 玩家库存待处理队列的最大长度。 |
| `MaxDeferredPlayerJobs` | `1024` | 主玩家队列满时保留登录时库存快照的延后队列上限。 |
| `MaxOwnerContainersScheduledPerEvent` | `2048` | 一次玩家上线或断线事件最多调度的相关容器数。字段名为兼容旧配置而保留。 |
| `MaxAccessPoliciesPerEvent` | `2048` | 一次上线、断线或后续分批处理最多推进的访问策略数。 |
| `MaxPendingAccessEvents` | `4096` | 待处理访问状态事件的最大数量；同一玩家会合并为最新事件。 |
| `MaxClaimPolicyPrincipals` | `4096` | 一条私人领地策略可包含的玩家和组主体总数。 |
| `MaxAccessPolicies` | `10000` | 内存中保留的容器访问策略总数；闲置且无已加载容器绑定的策略可按 TTL 回收。 |
| `MaxAccessPoliciesPerPrincipal` | `8192` | 单一玩家或组可关联的策略数。 |
| `MaxAccessPolicyPrincipalReferences` | `20000` | 所有策略中玩家/组主体引用的总预算。 |
| `AccessPolicyIdleHours` | `720` | 无已加载容器绑定的策略在此游戏小时数后可回收。 |
| `MaxTrackedPlayers` | `100000` | 持久化离线状态可跟踪的玩家数。 |
| `PlayerStateIdleHours` | `8760` | 闲置玩家状态的回收阈值（游戏小时）。 |
| `MaxStateBytes` | `16777216` | 世界存档中模组状态的目标字节上限；策略会先被确定性裁剪。 |
| `PlayerInventoryClasses` | `hotbar`, `backpack` | 需要保护的玩家库存类型。 |
| `ContainerBlockCodePatterns` | 见配置文件 | 允许保护的容器方块代码通配符；FoodShelves 七类封闭容器由专用兼容自动识别。 |

数值会在加载时被校验并限制到安全范围。槽位预算与嵌套工作量预算共同约束每个 tick；单个根槽位需要的工作量超过当前 tick 预算时，会正常腐烂并写一次警告。建议先保留默认预算，只根据实际容器类型调整 `ContainerBlockCodePatterns`。

通配符支持 `*` 和 `?`，匹配不区分大小写。例如：

```json
"ContainerBlockCodePatterns": [
  "game:chest-*",
  "examplemod:foodstorage-*"
]
```

只应加入普通储物容器，不要用过宽的 `*` 匹配所有方块实体或机器。

## 稳定性设计

- 不周期扫描全服已加载容器；容器按领地访问策略和当前访问者建立索引。
- 登录、断线和容器状态变化只调度有界任务，实际工作由 50 ms tick 队列分批完成；任务等待期间，容器仍按当前实时倍率运行。
- 不记录逐容器、逐槽位或逐物品的成功日志。
- 对每 tick、单次登录、单容器、嵌套深度、嵌套数量、队列长度、策略主体和玩家状态设置可配置上限。
- 单个槽位或容器异常会被隔离，避免异常进入服务器主循环。
- 超过槽位或工作量上限、策略无法建立、权限读取失败或处理失败的容器会恢复正常腐烂。任务队列到达上限时，不会错误冻结当前实时腐败倍率。
- 策略带有持久化代次；策略被回收或存档裁剪后重新建立时，已加载容器会建立新基线，不混用旧累计时钟。
- 策略和玩家状态只在世界保存事件中集中序列化。保存空间不足时先确定性移除闲置策略，仍无法保存时保留玩家状态并让容器在重启后建立新基线。

## 验证建议

在正式世界安装前，建议使用测试副本完成以下检查：

1. 玩家携带易腐食物退出服务器，推进游戏时间后重新进入，确认快捷栏和背包获得离线保护。
2. 在私人领地内放入易腐食物，让所有拥有 `Use` 权限的玩家离线，确认腐败暂停或按倍率减速。
3. 让领地主、授权玩家或授权组成员上线，确认容器恢复正常腐败。
4. 分别切换四个兜底开关，确认关闭时正常腐败，开启后由最后打开者离线状态控制防腐。
5. 用 A 打开兜底容器后离线，确认开始防腐；再用 B 打开，确认只有 B 离线后才重新防腐。
6. 检查 `server-main.txt`，确认没有持续刷新的逐物品日志、模组异常或长期 tick 超时。

## 构建与测试

```powershell
dotnet build OfflineNoSpoil.slnx -c Release
dotnet run --project OfflineNoSpoil.Tests/OfflineNoSpoil.Tests.csproj -c Release
./package.ps1
```

生成的发布包位于 `artifacts/offlinenospoil-1.6.1-pre.5.zip`。

## 许可证

本项目使用 MIT License，详见 `LICENSE`。
