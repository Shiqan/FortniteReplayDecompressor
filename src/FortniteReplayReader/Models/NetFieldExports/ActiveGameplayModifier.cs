using Unreal.Core.Attributes;
using Unreal.Core.Contracts;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace FortniteReplayReader.Models.NetFieldExports;

[NetFieldExportGroup("/Script/FortniteGame.ActiveGameplayModifier", minimalParseMode: ParseMode.Minimal)]
public sealed class ActiveGameplayModifier : INetFieldExportGroup
{
    [NetFieldExport("ModifierDef", RepLayoutCmdType.Property)]
    public ItemDefinition? ModifierDef { get; set; }
}
