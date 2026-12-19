# Offline No Spoil

**1.6.1** · Vintage Story **1.22.0+** · VSCN-Studio

[中文](README.md) · [Changelog](CHANGELOG.md) · [Configuration generator](scripts/offlinenospoil-config-generator.html)

Food in offline players’ hotbars and backpacks stops spoiling by default. Storage protection depends on claim permissions, the last user and whether the container is open. The server calculates spoilage and clients display the result. Drying, curing, ripening and other transitions continue normally.

## Installation and updates

1. Stop the server and back up the world. Place `offlinenospoil-1.6.1.zip` in `VintagestoryData/Mods` on the server and every client. Use the same version everywhere and remove older or unpacked copies.
2. Start the server and look for `[OfflineNoSpoil] Loaded.` in `server-main.txt`. The first start creates `VintagestoryData/ModConfig/offlinenospoil.json`.
3. After editing the server configuration, an administrator with `controlserver` can run `/offlinenospoil reload`. This keeps existing offline records and access policies and leaves completed calculations unchanged. Restart both sides after replacing the mod itself.

Download the [configuration generator](scripts/offlinenospoil-config-generator.html), open it in a browser and select English. You can load existing JSON, edit settings and download the result. The spoilage chart needs an internet connection to load ECharts.

## When protection applies

| Location | Conditions |
| --- | --- |
| Hotbar and backpack | From a recorded disconnect until the player rejoins. Includes items nested in `contents`. |
| Private claim | The container is closed and the owner, owning group members and everyone granted `Use` individually or through a group are offline. Existing matching storage is included. |
| Ordinary storage outside claims, on public or overlapping claims, or with unknown permissions | The category is enabled and the container is closed. By default the last opener must be recorded and offline. `WhenUnattended` removes that requirement. |
| Placed crock | Before the first food transfer, only sealed crocks qualify. Private claims use claim access rules. Other eligible locations use the last player to transfer food after first use. |
| Closed FoodShelves 3.x storage | The food compartment must be closed. Claim or fallback rules apply. Unused containers can qualify before the first interaction. Only successful transfers update the last user. |

For example, if Alex opens an unclaimed chest, closes it and logs out, protection starts. If Sam then opens and closes the chest, the default rules wait for Sam to log out. To keep food spoiling normally on public claims, disable `ProtectPublicClaimContainers`.

Checking a crock empty-handed or using an unsuitable utensil leaves its last user unchanged. Vanilla sealing and recipe multipliers still apply.

### Claim providers

Version 1.6.1 includes vanilla and Claims providers, tested with Claims 4.3.44. The server fills in the following defaults when loading an older configuration. No changes are required if Claims is absent.

```json
{
  "ClaimProviders": {
    "Order": ["claims", "vanilla"],
    "Vanilla": { "Enabled": true },
    "Claims": {
      "Enabled": true,
      "ProtectionMode": "AuthorizedUsers",
      "ProtectPublicPlots": false,
      "ProtectSubPlots": true,
      "IncludeAllies": true
    }
  }
}
```

`Order` lists providers in priority order. Disabled and unregistered providers are skipped. The first matching claim determines the rules. Set `["vanilla", "claims"]` to prefer vanilla where both cover the same position. If no provider finds a claim, `ProtectUnclaimedContainers` applies. Overlaps within vanilla still use `ProtectOverlappingClaimContainers`.

- `AuthorizedUsers` is the default for private Claims plots. Storage must be closed and everyone granted use must be offline. Checks cover the owner, mayor, residents, plot groups, friends, subplot members and authorized allies. With `IncludeAllies` off, alliance membership alone does not count. Temporary admin bypasses and wartime access are excluded from standing grants.
- `LastOpener` requires the last opener to be offline. `WhenUnattended` only requires closed storage. Crock sealing and last successful transfer rules still apply in these modes.
- `ProtectSubPlots` uses the subplot at the container position. Disabling it leaves subplots at normal spoilage. Plots open to strangers spoil normally by default. Enable both `ProtectPublicPlots` and `ProtectPublicClaimContainers` to use the public fallback rules.
- Failed lookups, empty private access lists and candidate counts above `MaxClaimPolicyPrincipals` result in normal spoilage. Run `/offlinenospoil reload` after editing. Permission changes do not reconstruct unverified past intervals.

Other land mods can implement `IClaimProvider`, call `OfflineNoSpoilModSystem.RegisterClaimProvider(id, provider)` on the server before world load and add that ID to `Order`. For `Private`, return all authorized UIDs including offline players and any vanilla group IDs. Only `Unclaimed` continues to the next provider. Use `Unprotected` to explicitly keep normal spoilage.

### FoodShelves compatibility

FoodShelves is optional. The integration recognizes `jar`, `jarlarge`, `coolingcabinet`, `fruitcooler`, `meatfreezer`, `wallcabinet` and `fooddisplaycase` automatically. No companion mod or additional patterns are required. Open shelves, baskets and jar racks are excluded.

Existing food is reconciled before direct transfers. Open food compartments use normal spoilage and their door state persists across saves. If cabinets disappeared or logged `meshdata cannot be null`, restart the client after updating. Check empty cabinets, cabinets holding ice or water and cabinets left open when rejoining.

### Rates, caps and tooltips

`PlayerInventorySpoilMultiplier` and `ContainerSpoilMultiplier` work independently. A rate of `0` pauses spoilage, `0.5` counts half and `1` counts the normal amount. Cellar, cooling and item multipliers still apply.

Merge the following fields into the existing configuration to apply 20% spoilage with a seven-day cap. A player away for 1,000 game hours would incur 200 hours at this rate, reduced to 168 by the cap.

```json
{
  "PlayerInventorySpoilMultiplier": 0.2,
  "MaxPlayerPerishHours": 168
}
```

`MaxPlayerPerishHours` and `MaxContainerPerishHours` cap the hours actually applied. Positive values take precedence over the corresponding legacy fields. With `null`, the new cap is disabled. Legacy fields limit hours skipped, so recalculate those values when migrating.

With `ShowOfflineNoSpoilInfo` enabled, item and container tooltips show server-confirmed status. Green marks the protected rate or active protection, orange indicates normal spoilage and gray shows the last user or cap. Vanilla freshness information remains visible.

## Configuration reference

| Setting | Default | Purpose |
| --- | ---: | --- |
| `Enabled` | `true` | Master switch. |
| `ProtectPlayerInventory` | `true` | Protect offline player inventories. |
| `ProtectPlacedContainers` | `true` | Master switch for placed storage. |
| `ProtectUnclaimedContainers` | `true` | Allow fallback protection outside claims. |
| `ProtectPublicClaimContainers` | `true` | Allow fallback protection on public claims. |
| `ProtectOverlappingClaimContainers` | `true` | Allow fallback protection where claims overlap. |
| `ProtectUnknownClaimContainers` | `true` | Allow fallback protection for unknown claim permissions. |
| `ClaimProviders` | See above | Provider priority and vanilla and Claims options. See Claim providers above. |
| `EnableFoodShelvesCompatibility` | `true` | Automatically handle direct transfers, users and doors for seven FoodShelves 3.x container families. |
| `ShowOfflineNoSpoilInfo` | `true` | Show server-confirmed status in client tooltips. |
| `PlayerInventorySpoilMultiplier` | `0` | Offline player inventory rate, from 0 (paused) to 1 (normal). |
| `ContainerSpoilMultiplier` | `0` | Rate for containers while protected. |
| `MaxPlayerPerishHours` | `null` | Maximum game hours of spoilage applied per offline session. |
| `MaxContainerPerishHours` | `null` | Maximum game hours of spoilage applied per container reconciliation. |
| `MaxSpoilageHours` | `null` | Legacy limit on game hours skipped per login. |
| `MaxContainerSkippedHours` | `null` | Legacy limit on game hours skipped per container reconciliation. |
| `FallbackContainerProtectionMode` | `LastOpener` | Regular fallback containers require the last opener to be offline by default. `WhenUnattended` only requires the container to be closed. |
| `MaxPlayerSlotsPerTick` | `64` | Player slots per 50 ms update. |
| `MaxPlayerWorkPerTick` | `1024` | Player item work units per update, including nested items. |
| `MaxPlayerSlotsPerSession` | `512` | Slots processed per player per update. Remaining slots continue on later updates. |
| `MaxContainerSlotsPerTick` | `256` | Container slot budget per update. |
| `MaxContainerWorkPerTick` | `4096` | Container work units per update, including nested items. |
| `MaxSlotsPerContainer` | `256` | Maximum slots in one container. |
| `MaxNestedDepth` | `8` | Maximum recursion depth for nested `contents`. |
| `MaxNestedStacksPerSlot` | `256` | Maximum nested stacks examined per root slot. |
| `MaxPendingContainerJobs` | `20000` | Maximum queued container jobs. |
| `MaxDeferredContainerJobs` | `20000` | Maximum deferred container retries. |
| `MaxPendingPlayerJobs` | `1024` | Maximum queued player inventory jobs. |
| `MaxDeferredPlayerJobs` | `1024` | Maximum deferred player jobs retaining login snapshots. |
| `MaxOwnerContainersScheduledPerEvent` | `2048` | Containers scheduled per login or disconnect. The original field name is retained for compatibility. |
| `MaxAccessPoliciesPerEvent` | `2048` | Access policies processed per event or follow-up batch. |
| `MaxPendingAccessEvents` | `4096` | Queued access changes. Repeated events for a player are merged. |
| `MaxClaimPolicyPrincipals` | `4096` | Maximum players and groups on a single private claim policy. |
| `MaxAccessPolicies` | `10000` | Maximum number of container access policies in memory. |
| `MaxAccessPoliciesPerPrincipal` | `8192` | Maximum policies per player or group. |
| `MaxAccessPolicyPrincipalReferences` | `20000` | Total player and group references across all policies. |
| `AccessPolicyIdleHours` | `720` | Game hours before an idle policy without loaded containers can be reclaimed. |
| `MaxTrackedPlayers` | `100000` | Maximum player records persisted. |
| `PlayerStateIdleHours` | `8760` | Idle game hours before inactive player records can be reclaimed. |
| `MaxStateBytes` | `16777216` | Target save size in bytes. Idle policies are trimmed first. |
| `PlayerInventoryClasses` | `hotbar`, `backpack` | Inventory classes covered by player protection. |
| `ContainerBlockCodePatterns` | See config | Storage block code patterns. The seven supported FoodShelves families are detected separately. |

`ContainerBlockCodePatterns` accepts case-insensitive `*` and `?` wildcards. Append a pattern such as `examplemod:foodstorage-*` to the existing list for another mod’s storage. Avoid a standalone `*` because it can match machines. Dropped items, trading inventories and other player inventory classes are excluded by default.

## Testing and troubleshooting

- Use a test world. Compare food before and after a disconnect, bring someone with `Use` access online to check private storage and have two players take turns opening an unclaimed chest to verify the last user changes.
- Protection requires a reliable record. Time before installation or unverified periods around permission changes cannot be recovered. Items acquired after login do not inherit earlier offline time. A restart during a pending login calculation leaves that unfinished period at normal spoilage.
- Storage is indexed by access policy. Jobs run in 50 ms batches and keep their current live rate while queued. Excessive slot counts or work, failed permission lookups and unavailable policies can lead to normal spoilage. Start with the default budgets.
- Normal saves retain the last opener and shared protection clock. If save space runs low, idle policies are trimmed first to keep player records. Containers missing a saved policy start a new clock when loaded.
- For a support report, include the surrounding log entries from `server-main.txt`, game and mod versions, configuration, block code, claim permissions, the last user’s online status and whether the container is open.

## Building and testing

Install .NET SDK 10 or later. Point `VINTAGE_STORY` at the game installation containing `VintagestoryAPI.dll`, `Mods` and `Lib`. Optionally set `FOODSHELVES_TEST_DLL` to the full path of an installed `FoodShelves.dll` to verify the rendering patches. Set `CLAIMS_TEST_DLL` to the full path of `claims.dll` extracted from the Claims 4.3.44 ZIP to run plot permission integration tests.

```powershell
$env:VINTAGE_STORY = 'D:\Games\VintageStory'
./build.ps1
dotnet run --project tests/OfflineNoSpoil.Tests -c Release --no-build
./package.ps1
```

On Linux, set the same environment variables and run `sh build.sh` followed by the same test command. Source lives in `src/` and tests in `tests/`. The packaging script checks that the versions in `Directory.Build.props` and `modinfo.json` match and writes `artifacts/offlinenospoil-1.6.1.zip`.

## License

[MIT License](LICENSE)
