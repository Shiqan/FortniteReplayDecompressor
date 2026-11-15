using Unreal.Core.Contracts;

namespace Unreal.Core.Models;

public sealed record ExternalData : IExternalData
{
    public uint NetGUID { get; init; }
    public FArchive Archive { get; init; } = default!;
    public int TimeSeconds { get; init; }
}
