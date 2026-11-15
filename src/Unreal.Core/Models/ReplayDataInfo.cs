namespace Unreal.Core.Models;

/// <summary>
/// Metadata describing a streamed replay data chunk.
/// </summary>
public readonly record struct ReplayDataInfo(uint Start, uint End, int Length);
