# FortniteReplayDecompressor

![FortniteReplayReader Nuget](https://img.shields.io/nuget/v/FortniteReplayReader?color=brightgreen)
[![Chat](https://img.shields.io/badge/chat-on%20discord-7289da.svg)](https://discord.gg/p5CMqJC)
![Build](https://github.com/Shiqan/FortniteReplayDecompressor/workflows/Build/badge.svg)
[![Documentation Status](https://readthedocs.org/projects/fortnitereplaydecompressor/badge/?version=latest)](https://fortnitereplaydecompressor.readthedocs.io/en/latest/?badge=latest)

C# parser for your Fortnite replays.

## Getting Started

.NET 10.0 or .NET 11.0 is required.

```powershell
dotnet add package FortniteReplayReader
```

### Dependency Injection (Recommended)

Register the reader and all required services (`OozSharp`, `Unreal.Encryption`, `Unreal.Core`, and Fortnite export types) via `AddFortniteReplayReader`:

```csharp
using FortniteReplayReader.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Unreal.Core.Models.Enums;

var services = new ServiceCollection();
services.AddFortniteReplayReader(options =>
{
    options.ParseMode = ParseMode.Minimal;
});

using var provider = services.BuildServiceProvider();
var reader = provider.GetRequiredService<IFortniteReplayReader>();

var replay = await reader.ReadReplayAsync("your-amazing-fortnite.replay");
```

You can exclude noisy export groups or register your own custom `INetFieldExportGroup` / `IProperty` types explicitly:

```csharp
services
    .AddFortniteReplayReader(options => options.ParseMode = ParseMode.Full)
    .IgnoreExportGroup<HealthSet>()
    .AddType<MyCustomExportGroup>();
```

If you consume `Unreal.Core` directly without `FortniteReplayReader`, register `AddUnrealCore()` and the assemblies/types you want parsed (`AddType<T>`, `AddTypes`, `AddTypesFromAssembly`, `AddTypesFromAssemblies`, or `AddTypesFromAssemblyContaining<T>`):

```csharp
services
    .AddUnrealCore(options => options.ParseMode = ParseMode.Normal)
    .AddTypesFromAssemblyContaining<MyCustomExportGroup>();
```

### Standalone Usage

```csharp
using FortniteReplayReader;

var reader = new ReplayReader();
var replay = reader.ReadReplay("your-amazing-fortnite.replay");
```

> **Upgrading from 3.x to 4.0.0**: Version 4.0.0 introduces breaking changes for Dependency Injection, removes implicit `AppDomain` assembly scanning, seals concrete library types, and switches parsed metadata/domain models to `init`-only records and read-only collections. See [CHANGELOG.md](CHANGELOG.md) for the full list of breaking changes.

## Documentation
Available at [readthedocs.org](https://fortnitereplaydecompressor.readthedocs.io/en/latest/?badge=latest). For any other question you can join our [Discord server](https://discord.gg/p5CMqJC)!

## Alternatives
- [xNocken](https://github.com/xNocken/replay-reader) created a [node version](https://www.npmjs.com/package/fortnite-replay-parser).

## Special thanks
Special thanks to [Kuinox](https://github.com/Kuinox/ChartsNite) for the collaboration to figure out the compression and structure of the replay file.

Special thanks to [ApertureC](https://github.com/ApertureC/) for the collaboration to figure out the UE4 network packets.

Special thanks to [AlpaGit](https://github.com/AlpaGit) for seeing the bits I did not see.

Special thanks to [SL-x-TnT](https://github.com/SL-x-TnT) for his amazing work on the NetFieldParser (among other things).

Special thanks to [SL-x-TnT](https://github.com/SL-x-TnT) because he deserves to be mentioned twice.

## License
Licensed under the [MIT License](LICENSE).
