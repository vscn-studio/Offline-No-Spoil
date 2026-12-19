# 更新日志 / Changelog

本文记录 1.0.0 至 1.6.1 的更新。日期采用版本提交日期。1.1.0 和 1.6.1-pre.4 没有独立的版本提交，沿用原更新日志日期。

Dates follow the version commits. The original dates are retained for 1.1.0 and 1.6.1-pre.4, which had no separate version commits.

## 1.6.1 — 2026-12-20

**中文**
- 新增可配置的领地适配器，内置原版和 Claims 4.3.44 支持。普通容器、陶罐和 FoodShelves 共用领地判断，未安装 Claims 时自动跳过。
- Claims 可按授权成员、最后打开者或无人使用判断，支持子地块、地块组、好友、盟友和公共地块。通过 `ClaimProviders` 调整查询优先级和保护范围，支持热重载。
- 配置生成器支持导入和导出领地设置。其他领地模组可通过 `IClaimProvider` 注册适配器。

**English**
- Added configurable claim providers for vanilla and Claims 4.3.44. Regular storage, crocks and FoodShelves share the same lookup. Claims is optional.
- Claims supports authorized users, last opener and unattended modes, including subplots, plot groups, friends, allies and public plots. Configure priority and coverage in `ClaimProviders` and reload without restarting.
- The configuration generator imports and exports provider settings. Other land mods can register an `IClaimProvider`.

## 1.6.1-pre.5 — 2026-10-17

**中文**
- 修复重新进入游戏后部分 FoodShelves 柜体消失的问题。恢复柜门、抽屉、冰或水的动画时，先补建缺失的网格和渲染器，再交给动画系统绘制。
- 保留已有渲染器和动画状态。回归测试覆盖四类已保存动画、共享缓存、首次同步和关门后的静态显示，并使用实际 FoodShelves DLL 验证两个补丁。

**English**
- Fixed FoodShelves cabinets disappearing after rejoining. Missing meshes and renderers are initialized before restored door, drawer, ice or water animations take over rendering.
- Existing renderers and animation state are preserved. Regression tests cover all four saved animations, shared caches, initial synchronization and static rendering after closing. Both patches were verified against a FoodShelves DLL.

## 1.6.1-pre.4 — 2026-10-17

**中文**
- 修复 FoodShelves 3.x 首次同步后可能缓存空网格，导致水果冷藏柜等柜体不可见并反复报告 `meshdata cannot be null` 的问题。
- 跳过共享缓存中的空网格，重新生成缺失网格并保留已有动画渲染器。新增缓存恢复测试，可通过 `FOODSHELVES_TEST_DLL` 检查实际安装的 DLL。

**English**
- Fixed FoodShelves 3.x caching null meshes after initial synchronization. Fruit coolers and similar cabinets could become invisible and repeatedly report `meshdata cannot be null`.
- Invalid shared cache entries are skipped and missing meshes are rebuilt while preserving existing animation renderers. Added cache recovery tests and optional verification against an installed DLL via `FOODSHELVES_TEST_DLL`.

## 1.6.1-pre.3 — 2026-09-09

**中文**
- 修复重复安装 FoodShelves 兼容补丁导致最后使用者丢失的问题。移除客户端强制重建网格的逻辑，避免重新进入游戏后冷柜等容器丢失材质。
- 兼容范围限定为普通罐、大罐、冷藏柜、水果冷藏柜、肉类冰柜、墙柜和封闭展示柜。
- 玩家加入或区块加载时，等 FoodShelves 分配稳定的库存 ID 后再同步状态。无需先取放食物即可查看腐烂提示。

**English**
- Fixed duplicate FoodShelves patch registration losing the last user. Removed forced client mesh rebuilds that could leave cabinets and other containers without materials after rejoining.
- Limited integration to jars, large jars, cooling cabinets, fruit coolers, meat freezers, wall cabinets and closed display cases.
- On player join or chunk load, status sync waits for a stable FoodShelves inventory ID. Tooltips work before the first item transfer.

## 1.6.1-pre.2 — 2026-09-08

**中文**
- 新增 FoodShelves 3.x 可选兼容，默认开启 `EnableFoodShelvesCompatibility`。无需额外模组，无法匹配兼容接口时会发出警告并回退。
- 直接取放前先结算已有食物，只有成功改变库存才记录最后使用者。食品舱门打开时正常腐烂，门状态随存档恢复。

**English**
- Added optional FoodShelves 3.x support, enabled by default through `EnableFoodShelvesCompatibility`. No companion mod is required. Incompatible interfaces trigger a warning and a fallback.
- Existing food is reconciled before direct transfers. Only successful inventory changes update the last user. Food spoils normally while the compartment is open, and its open state persists across saves.

## 1.6.1-pre.1 — 2026-09-08

**中文**
- 新增放置陶罐的保护规则。首次取放食物前，密封陶罐可受保护，未密封陶罐按原版速度腐烂。原版密封和配方倍率继续生效。
- 私人领地内按领地授权判断，其他启用保护的场景按最后成功取放食物的玩家判断。空手查看和无效交互不会改变记录，也不会让陶罐保持打开。
- 容器提示新增最后使用者。普通容器显示最后打开者，陶罐显示最后一次成功取放食物的玩家。

**English**
- Added protection for placed crocks. Before the first food transfer, sealed crocks qualify for protection and unsealed crocks spoil normally. Vanilla sealing and recipe multipliers still apply.
- Private claims use their access permissions. Other eligible crocks use the last player to transfer food. Empty-handed checks and failed interactions neither change that record nor leave the crock open.
- Container tooltips now show the last opener for regular storage and the last successful food handler for crocks.

## 1.6.0 — 2026-09-08

**中文**
- 容器提示同时显示无人使用时的腐烂倍率、当前保护状态和实际腐烂上限。移除物品提示中重复的 `Offline No Spoil` 标题。

**English**
- Container tooltips now show the unattended rate, current protection status and actual spoilage cap together. Removed the repeated `Offline No Spoil` heading from item tooltips.

## 1.5.0 — 2026-09-01

**中文**
- 新增 `MaxPlayerPerishHours` 和 `MaxContainerPerishHours`，分别限制玩家与容器实际承受的腐烂时长。保留旧的跳过时长字段以兼容已有配置。
- 新增 `FallbackContainerProtectionMode`。选择 `WhenUnattended` 后，无人打开的兜底容器无需记录最后打开者即可获得保护。
- 新增中英文配置生成器，支持加载 JSON 和查看腐烂曲线。管理员可用 `/offlinenospoil reload` 热重载配置，保留离线记录和访问策略。
- 新增 `ShowOfflineNoSpoilInfo`。服务端同步中英文提示所需的状态，容器按 `InventoryID` 关联，物品和箱子方块信息用颜色区分保护、正常腐烂和上限。

**English**
- Added `MaxPlayerPerishHours` and `MaxContainerPerishHours` to cap actual spoilage separately for players and containers. Legacy skipped-time limits remain supported.
- Added `FallbackContainerProtectionMode`. With `WhenUnattended`, a closed fallback container can qualify without a recorded opener.
- Added a bilingual configuration generator with JSON import and a spoilage chart. Administrators can run `/offlinenospoil reload` without losing offline records or access policies.
- Added `ShowOfflineNoSpoilInfo` for bilingual, server-synchronized tooltips. Container status uses `InventoryID`. Item and chest tooltips distinguish protection, normal spoilage and caps by color.

## 1.4.1 — 2026-08-17

**中文**
- 客户端注册兼容行为，修复同步容器时反复提示找不到行为的问题。客户端与服务端需安装相同版本，保护计算仍由服务端执行。

**English**
- Registered a client behavior to stop repeated missing-behavior warnings during container synchronization. Clients and servers now require the same mod version. Protection calculations remain server-side.

## 1.4.0 — 2026-08-14

**中文**
- 恢复 `PlayerInventorySpoilMultiplier`，默认值 `0` 表示完全保护。新增 `MaxSpoilageHours` 限制每次登录最多跳过的腐烂时长，`null` 表示不限。容器倍率独立生效。
- 修复重复登录事件、队列拥堵或重启后可能重复使用旧库存快照的问题。新增 `MaxDeferredPlayerJobs`，限制保留登录快照的延后任务数量。

**English**
- Restored `PlayerInventorySpoilMultiplier` with full protection at `0` by default. Added `MaxSpoilageHours` to limit hours skipped per login, with `null` for no limit. Container rates remain independent.
- Fixed stale inventory snapshots being reused after duplicate login events, queue pressure or restarts. Added `MaxDeferredPlayerJobs` to bound deferred login work.

## 1.3.0 — 2026-08-12

**中文**
- 分别限制玩家和容器每次处理的槽位、嵌套物品工作量和排队任务数。容器跨多个游戏刻按根槽位继续处理，排队和重试期间保持实时倍率。
- 限制访问事件、策略总数、玩家和组的关联数以及单个领地的授权数量。按游标分批处理事件，周期校准在线组索引。领地授权超限时恢复正常腐烂。
- 为离线记录和访问策略增加容量和闲置回收限制。保留未完成的离线会话，保存策略代次，防止回收后复用旧保护时钟。
- 保存空间不足时优先裁剪闲置策略并保留玩家记录。缺少策略的容器在加载时重新计时。新增生命周期、容量、持久化和嵌套物品测试。

**English**
- Added separate slot, nested-item and queue budgets for players and containers. Containers resume at the next root slot across ticks and keep their live rate while queued or retrying.
- Bounded access events, policies, player and group references, and claim membership. Events resume from a cursor and online group indexes refresh periodically. Oversized claims use normal spoilage.
- Added capacity and idle limits for offline records and policies. Pending sessions are retained. Saved policy generations prevent reuse of old protection clocks.
- When save space runs low, idle policies are trimmed first to preserve player records. Containers without a saved policy start a new clock on load. Added lifecycle, capacity, persistence and nested-item tests.

## 1.2.0 — 2026-08-12

**中文**
- 新增 `ProtectUnclaimedContainers`、`ProtectPublicClaimContainers`、`ProtectOverlappingClaimContainers` 和 `ProtectUnknownClaimContainers`，默认开启四类兜底保护。
- 兜底容器按最后打开者判断。只有该玩家离线且无人查看时才保护。最后打开者和共享保护时钟随存档恢复，新增切换使用者和持久化测试。

**English**
- Added `ProtectUnclaimedContainers`, `ProtectPublicClaimContainers`, `ProtectOverlappingClaimContainers` and `ProtectUnknownClaimContainers`. All four fallback categories default to enabled.
- Fallback containers use the most recent opener and qualify only while that player is offline and nobody is viewing the container. The opener and shared protection clock persist across saves. Added tests for changing openers and restoring state.

## 1.1.0 — 2026-08-12

**中文**
- 快捷栏和背包固定为完全离线保护，移除 `PlayerInventorySpoilMultiplier` 和 `MaxPlayerSkippedHours`。
- 容器保护改为按私人领地的所有者、所属组和 `Use` 权限判断，覆盖已有容器。其他领地情况、队列溢出、槽位超限或处理失败时正常腐烂。
- 同一访问策略共享保护时钟并随世界保存，新增领地权限和计时恢复测试。

**English**
- Hotbars and backpacks received full offline protection. Removed `PlayerInventorySpoilMultiplier` and `MaxPlayerSkippedHours`.
- Storage protection began using private claim ownership, group membership and `Use` permissions, including existing containers. Other locations, queue overflow, excessive slots and processing failures used normal spoilage.
- Containers with the same access policy shared a clock saved with the world. Added claim permission and clock restoration tests.

## 1.0.0 — 2026-08-11

**中文**
- 首次支持离线玩家快捷栏和背包，以及启用模组后由玩家放置且方块代码匹配配置的储物容器。
- 支持嵌套物品、离线时长上限、腐烂倍率和有界队列。提供 PowerShell、Shell 构建脚本和独立测试项目。

**English**
- Added offline protection for hotbars, backpacks and matching storage containers placed by players after installation.
- Supported nested items, offline time limits, spoilage multipliers and bounded queues. Included PowerShell and shell build scripts and a separate test project.
