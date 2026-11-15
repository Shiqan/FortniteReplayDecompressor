using FortniteReplayReader.Models;
using FortniteReplayReader.Models.Events;
using Unreal.Core;
using Unreal.Core.Models;
using Unreal.Core.Models.Enums;

namespace FortniteReplayReader.Test.Mocks;

public sealed class MockReplayReader
{
    private ReplayReader _reader = new();
    private FortniteReplay _replay = new();

    public string? Branch
    {
        get => _reader.Branch;
        set => _reader.Branch = value;
    }

    public void SetMode(ParseMode mode)
    {
        var branch = _reader.Branch;
        _reader = new ReplayReader(logger: null, parseMode: mode)
        {
            Branch = branch
        };
        _reader.SetReplayForTest(_replay);
    }

    public void SetReplay(FortniteReplay replay)
    {
        _replay = replay;
        _reader.SetReplayForTest(replay);
    }

    public FortniteReplay GetReplay() => _replay;

    internal FArchive DecryptBuffer(FArchive archive, int size) => _reader.DecryptBufferForTest(archive, size);

    internal void ReadEvent(FArchive archive) => _reader.ReadEventForTest(archive);

    internal PlayerElimination ParseElimination(FArchive archive, EventInfo info) => _reader.ParseElimination(archive, info);
}
