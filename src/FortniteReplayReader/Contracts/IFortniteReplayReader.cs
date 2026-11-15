using FortniteReplayReader.Models;
using Unreal.Core.Contracts;

namespace FortniteReplayReader.Contracts;

/// <summary>
/// Reads and parses Fortnite replay archives into <see cref="FortniteReplay"/> models.
/// </summary>
public interface IFortniteReplayReader : IReplayReader<FortniteReplay>
{
    /// <summary>
    /// Reads and parses a Fortnite replay from a file path.
    /// </summary>
    /// <param name="fileName">Path to the <c>.replay</c> file.</param>
    /// <returns>The parsed replay model.</returns>
    FortniteReplay ReadReplay(string fileName);

    /// <summary>
    /// Reads and parses a Fortnite replay from a stream.
    /// </summary>
    /// <param name="stream">Readable stream containing the replay payload.</param>
    /// <returns>The parsed replay model.</returns>
    FortniteReplay ReadReplay(Stream stream);

    /// <summary>
    /// Reads and parses a Fortnite replay from an in-memory byte buffer.
    /// </summary>
    /// <param name="replayBytes">The complete replay bytes.</param>
    /// <returns>The parsed replay model.</returns>
    FortniteReplay ReadReplay(ReadOnlyMemory<byte> replayBytes);

    /// <summary>
    /// Asynchronously reads and parses a Fortnite replay from a file path.
    /// </summary>
    /// <param name="fileName">Path to the <c>.replay</c> file.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous read operation.</param>
    /// <returns>The parsed replay model.</returns>
    Task<FortniteReplay> ReadReplayAsync(string fileName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously reads and parses a Fortnite replay from a stream.
    /// </summary>
    /// <param name="stream">Readable stream containing the replay payload.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous read operation.</param>
    /// <returns>The parsed replay model.</returns>
    Task<FortniteReplay> ReadReplayAsync(Stream stream, CancellationToken cancellationToken = default);
}
