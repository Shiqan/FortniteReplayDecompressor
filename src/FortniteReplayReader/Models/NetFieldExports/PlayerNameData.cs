using Unreal.Core;

namespace FortniteReplayReader.Models.NetFieldExports;

public sealed class PlayerNameData
{
    public byte Handle { get; }
    public byte Unknown1 { get; }
    public bool IsPlayer { get; }
    public string EncodedName { get; }
    public string DecodedName { get; }

    public PlayerNameData(FArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);

        Handle = archive.ReadByte();
        Unknown1 = archive.ReadByte();
        IsPlayer = archive.ReadBoolean();
        EncodedName = archive.ReadFString();

        if (IsPlayer)
        {
            DecodedName = string.Create(EncodedName.Length, EncodedName, static (span, encoded) =>
            {
                for (var i = 0; i < encoded.Length; i++)
                {
                    var shift = (encoded.Length % 4 * 3 % 8 + 1 + i) * 3 % 8;
                    span[i] = (char)(encoded[i] + shift);
                }
            });
        }
        else
        {
            DecodedName = EncodedName;
        }
    }
}
