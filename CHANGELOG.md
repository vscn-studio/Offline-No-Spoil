# 变更记录

项目遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 的格式，版本号遵循语义化版本。

## [1.6.1-pre.5] - 2026-10-17

### 中文

- 修复 FoodShelves 柜体在恢复开门、开抽屉、冰或水动画后仍可能不可见的问题：动画行为提前接管渲染时，原版流程会跳过尚未执行的网格与渲染器初始化。
- 在动画接管判断之前生成缺失网格，保留已有渲染器及动画状态，继续兼容空网格缓存恢复。
- 回归测试使用游戏实际的动画行为，覆盖四类已保存动画、同类柜体缓存复用、首次同步重置和关闭后静态渲染；同时验证测试整合包中实际 FoodShelves DLL 的两个补丁。

### English

- Fixed FoodShelves cabinets remaining invisible when saved door, drawer, ice, or water animations bypassed mesh and renderer initialization.
- Generates missing meshes before animation takeover while preserving existing renderers, animation state, and null-cache recovery.
- Added coverage using the game's animation behavior for restored animations, shared caches, sync resets, and static rendering after closing; verified both patches against the test modpack's actual FoodShelves DLL.

## [1.6.1-pre.4] - 2026-10-17

### 中文

- 修复 FoodShelves 3.x 动画容器首次同步后可能缓存空网格，导致水果冷藏柜等柜体不可见并反复出现 `meshdata cannot be null` 的问题。
- 缺失网格会重新生成，已有动画渲染器保留，避免在网格生成线程中重建已有渲染器；共享缓存中的空网格会被忽略。
- 增加动画已初始化、同类柜体缓存复用及空缓存恢复的回归测试，并支持用 `FOODSHELVES_TEST_DLL` 验证实际 FoodShelves DLL 的补丁兼容性。

### English

- Fixed FoodShelves 3.x animated containers caching null meshes after initial synchronization, making fruit coolers and similar blocks invisible with repeated `meshdata cannot be null` errors.
- Rebuilds missing meshes while retaining existing animation renderers, and ignores null entries in the shared mesh cache.
- Added regression coverage for existing renderers, shared caches, and null-cache recovery, plus optional patch verification against a FoodShelves DLL through `FOODSHELVES_TEST_DLL`.

## [1.6.1-pre.3] - 2026-09-09

### 中文

- 修复 FoodShelves 3.x 容器重新进入游戏后冰箱、冷藏柜等变体网格可能不显示材质的问题。
- 修复客户端和服务端重复安装 FoodShelves 兼容钩子导致最后使用者状态丢失的问题。
- FoodShelves 兼容范围限定为 Jar、Large Jar、冷藏柜、冰柜、冰箱、墙柜和封闭展示柜；这些容器现在可以显示 Offline No Spoil 腐烂状态。
- 移除客户端强制重建 FoodShelves 网格的逻辑，避免开盖容器重新进入游戏后材质丢失。
- 玩家进入游戏或 FoodShelves 容器区块加载时同步容器状态，无需先进行一次取放交互。
- 调整状态同步时机，使用 FoodShelves 完成初始化后的稳定库存 ID，避免临时 ID 导致提示关联错误。

### English

- Fixed FoodShelves 3.x variant meshes sometimes losing their materials after rejoining the game, especially on freezers and cooling cabinets.
- Fixed duplicate client/server FoodShelves compatibility installation that could discard the last-user state.
- Limited FoodShelves compatibility to jars, large jars, cooling cabinets, fruit coolers, meat freezers, wall cabinets, and closed display cases.
- Removed forced client-side FoodShelves mesh rebuilding so open containers retain their materials after rejoining.
- Container status is synchronized when a player joins or a FoodShelves container chunk loads, so an interaction is no longer required first.
- Delayed status synchronization until FoodShelves assigns its stable inventory ID, preventing tooltip association failures caused by temporary IDs.

## [1.6.1-pre.2] - 2026-09-08

- 增加 FoodShelves 3.x 软兼容：无需硬依赖或额外兼容模组，自动识别 `foodshelves:*` 容器的直接取放交互、最后成功使用者和食品舱门状态。
- FoodShelves 交互前会先结算已有内容，成功改变库存后才更新使用者；无效点击不建立保护，打开的食品舱门持续按正常腐烂计算并跨存档恢复。
- 增加 `EnableFoodShelvesCompatibility` 开关，默认启用；兼容类型缺失或签名变化时只警告一次并安全回退。
- 增加放置陶罐的专用保护规则：未使用的密封陶罐受保护，未使用且未密封的陶罐按原版腐烂；成功取放食物后改用最后使用者规则。
- 保留原版陶罐的密封和配方腐烂倍率，并在其后独立叠加 Offline No Spoil 倍率。
- 空手点击、无效餐具和未发生食物转移的陶罐交互不会记录使用者或建立持续查看状态。
- 所有容器的腐烂信息均显示最后使用者名称；普通容器记录最后打开者，陶罐记录最后一次有效取放食物的玩家。陶罐空手查看只刷新提示，不会改变使用者。
- 私人领地内的陶罐复用普通容器授权策略，领地主或任一拥有 `Use` 权限的玩家或组成员在线时正常腐烂。

## [1.6.0] - 2026-09-04

- 容器提示始终显示无人使用时的腐烂倍率和实际腐烂上限，并明确当前是否处于保护状态。
- 移除物品腐烂提示中的 `Offline No Spoil` 标题。

## [1.5.0] - 2026-09-01

### 新增

- 增加 `MaxPlayerPerishHours` 与 `MaxContainerPerishHours`，限制实际承受的腐败时间。
- 增加 `FallbackContainerProtectionMode`；`WhenUnattended` 模式不依赖最后打开者。
- 双端物品提示增加简洁的 Offline No Spoil 状态，显示离线/关闭后的腐烂比例与实际腐烂上限。
- 增加 `ShowOfflineNoSpoilInfo` 配置开关及中英文状态文本；状态由服务端同步，客户端不自行推断保护结果。
- 提示改为固定的多行短块布局，分别显示状态、适用时机、腐烂速度和实际上限，移除难以阅读的长句拼接。
- 修复箱子提示无法显示的问题：容器状态改用 `InventoryID` 关联，并在客户端容器方块信息中显示状态；提示使用颜色区分保护、正常腐烂和上限。
- 增加 `/offlinenospoil reload` 管理员命令，可在不重启服务器的情况下热重载配置并保留运行中的离线记录与访问策略。

### 更改

- `MaxSpoilageHours` 与 `MaxContainerSkippedHours` 保留为旧配置兼容字段；新配置建议使用两个 `Max*PerishHours` 字段。

### English summary

- Added independent player/container spoil multipliers and actual perish-hour caps, while keeping the old skipped-hour fields for compatibility.
- Added fallback container modes, bounded queues, policy limits, persistence safeguards, and expanded reconciliation tests.
- Added synchronized bilingual status tooltips with color markup; container status now matches inventories by `InventoryID` and also appears in chest block info.
- Added `/offlinenospoil reload` for administrator hot reload without restarting the server.
- Updated the bilingual documentation and configuration generator with an ECharts spoilage timeline and editable JSON loading.

## [1.4.1] - 2026-08-16

### 修复

- 客户端现在加载一个不执行服务端逻辑的兼容行为，避免服务器同步容器行为后产生大量“找不到 OfflineNoSpoil 行为”警告。
- 模组元数据改为要求客户端安装与服务端相同版本。

## [1.4.0] - 2026-08-14

### 新增

- 增加 `MaxSpoilageHours`，可限制单次玩家登录最多跳过的离线腐败时间；`null` 表示不限制。
- 恢复 `PlayerInventorySpoilMultiplier`，用于独立调节玩家库存离线时的腐败倍率；默认 `0` 保持完全保护。
- `ContainerSpoilMultiplier` 继续独立控制受保护容器的腐败倍率，不会因玩家库存上限而改变。

## [1.3.0] - 2026-08-12

### 新增

- 为玩家与容器分别增加槽位和嵌套物品工作量预算，以及玩家、容器和延后容器任务队列上限。
- 增加访问策略的总量、单主体关联量、主体引用量、单领地主体量和闲置 TTL 配置。
- 增加有界访问事件队列、在线组索引周期校准和稳定游标，避免权限变更在高负载时漏处理或无限堆积。
- 增加玩家离线状态的数量与闲置 TTL 配置，以及策略代次持久化，避免策略回收后混用旧保护时钟。
- 增加策略生命周期、容量、持久化和嵌套工作量的自动测试。

### 更改

- 容器补偿按根槽位分批继续执行；等待或延后重试期间仍按当前实时腐败倍率运行，不会被队列状态错误冻结。
- 领地策略主体超出配置上限时，明确回退为正常腐烂，不会悄然改用最后打开者语义。
- 闲置且没有已加载容器绑定的策略会在 TTL 后回收；保存空间不足时，按最近引用时间确定性裁剪闲置策略。
- 保存空间裁剪改为二分探测，容器多 tick 补偿按已提交槽位游标恢复，避免重复或丢失生命周期进度。
- 世界状态保存失败时优先保留玩家离线状态；被省略的容器策略会在下次加载时建立新保护基线。
- 玩家状态达到容量时，只回收已完成且闲置的记录；未完成的离线会话不会为了腾出容量而被删除。

## [1.1.0] - 2026-08-12

### 更改

- 玩家快捷栏和背包固定为完全离线保护。
- 容器保护改为仅适用于私人领地，并按领地主、领地组及显式 `Use` 授权者的在线状态运行。
- 领地外、公共使用、重叠或无法确认权限的容器恢复正常腐败。
- 队列溢出、槽位超限和容器处理异常不再冻结腐败。
- 移除 `PlayerInventorySpoilMultiplier` 和 `MaxPlayerSkippedHours`；保留原容器事件预算字段以兼容旧配置。

### 新增

- 持久化共享领地访问策略的累计保护时长，支持已存在的领地容器。
- 添加领地权限、共享保护时钟及其持久化测试。

## [1.2.0] - 2026-08-12

### 更改

- 领地外、公共领地、重叠领地和权限无法确认的容器改为独立可配置，默认均启用保护。
- 兜底容器改为按最后打开者建立保护主体；玩家切换时立即替换主体，只有当前主体离线且无人打开时才防腐。
- 持久化兜底容器的最后打开者和共享保护时钟，支持区块卸载与服务器重启恢复。

### 新增

- 增加四个兜底保护开关：`ProtectUnclaimedContainers`、`ProtectPublicClaimContainers`、`ProtectOverlappingClaimContainers`、`ProtectUnknownClaimContainers`。
- 增加兜底策略主体切换与持久化测试。

## [1.0.0] - 2026-08-11

### 新增

- 保护离线玩家快捷栏和背包中的易腐物品。
- 保护模组启用后由玩家放置、且符合配置通配符的储物容器。
- 支持嵌套物品、离线时长上限、腐败倍率和有界处理队列。
- 提供 PowerShell/Linux 构建脚本和独立测试项目。
