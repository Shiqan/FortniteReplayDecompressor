using System.Diagnostics;
using FortniteReplayReader.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Unreal.Core.Models.Enums;

using var provider = new ServiceCollection()
    .AddLogging(loggingBuilder => loggingBuilder
        .AddConsole()
        .SetMinimumLevel(LogLevel.Warning))
    .AddFortniteReplayReader(options =>
    {
#if DEBUG
        options.ParseMode = ParseMode.Normal;
#else
        options.ParseMode = ParseMode.Minimal;
#endif
    })
    .BuildServiceProvider();

var reader = provider.GetRequiredService<IFortniteReplayReader>();

// Define the folder containing replay files
var replayFilesFolder = @"C:\Users\ferro\Downloads\";
var replayFiles = Directory.EnumerateFiles(replayFilesFolder, "*.replay");

var sw = new Stopwatch();
long total = 0;

foreach (var replayFile in replayFiles)
{
    sw.Restart();
    try
    {
        var replay = reader.ReadReplay(replayFile);
    }
    catch (Exception ex)
    {
        Console.WriteLine(ex);
    }
    sw.Stop();
    Console.WriteLine($"---- {replayFile} : done in {sw.ElapsedMilliseconds} milliseconds ----");
    total += sw.ElapsedMilliseconds;
}

Console.WriteLine($"total: {total / 1000} seconds ----");
