using Unreal.Core.Contracts;

namespace Unreal.Core.Models;

public sealed record ExternalData : IExternalData
{
    public uint NetGUID { get; init; }
    public required FArchive Archive { get; init; }
    public int TimeSeconds { get; init; }
}
