using ProtoBuf;

namespace VSCNStudio.OfflineNoSpoil;

internal enum TooltipStateKind : byte
{
    PlayerInventory = 0,
    Container = 1
}

[ProtoContract]
internal sealed class OfflineNoSpoilTooltipPacket
{
    [ProtoMember(1)] public TooltipStateKind Kind { get; set; }
    [ProtoMember(2)] public bool Clear { get; set; }
    [ProtoMember(3)] public bool ShowInfo { get; set; }
    [ProtoMember(4)] public float PlayerMultiplier { get; set; }
    [ProtoMember(5)] public bool PlayerProtected { get; set; }
    [ProtoMember(6)] public bool PlayerCapEnabled { get; set; }
    [ProtoMember(7)] public double PlayerCapHours { get; set; }
    [ProtoMember(8)] public float ContainerMultiplier { get; set; }
    [ProtoMember(9)] public bool ContainerCapEnabled { get; set; }
    [ProtoMember(10)] public double ContainerCapHours { get; set; }
    [ProtoMember(11)] public int X { get; set; }
    [ProtoMember(12)] public int Y { get; set; }
    [ProtoMember(13)] public int Z { get; set; }
    [ProtoMember(14)] public bool ClosedProtected { get; set; }
    [ProtoMember(15)] public string[] PlayerInventoryClasses { get; set; } = Array.Empty<string>();
    [ProtoMember(16)] public bool ProtectionAvailable { get; set; }
    [ProtoMember(17)] public bool ClearAllContainers { get; set; }
    [ProtoMember(18)] public string InventoryId { get; set; } = string.Empty;
    [ProtoMember(19)] public bool IsCrock { get; set; }
    [ProtoMember(20)] public string LastUserName { get; set; } = string.Empty;
}
