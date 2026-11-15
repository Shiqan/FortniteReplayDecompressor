using Unreal.Core.Models;

namespace Unreal.Core.Contracts;

/// <summary>
/// Reads and parses an Unreal Engine replay archive into <typeparamref name="TReplay"/>.
/// </summary>
/// <typeparam name="TReplay">The replay model type.</typeparam>
public interface IReplayReader<out TReplay> where TReplay : Replay
{
    /// <summary>
    /// Reads a replay from the specified <paramref name="archive"/>.
    /// </summary>
    /// <param name="archive">The replay binary archive.</param>
    /// <returns>The parsed replay instance.</returns>
    TReplay ReadReplay(FArchive archive);
}
