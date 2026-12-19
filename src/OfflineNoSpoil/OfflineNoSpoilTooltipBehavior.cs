using System.Text;
using Vintagestory.API.Common;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilTooltipBehavior : CollectibleBehavior
{
    public OfflineNoSpoilTooltipBehavior(CollectibleObject collObj) : base(collObj)
    {
    }

    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        if (OfflineNoSpoilTooltipRuntime.TryBuildLine(inSlot, world, out string line))
            dsc.AppendLine().Append(line).AppendLine();
    }
}
