using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;

namespace BenchmarkReader;

internal sealed class BenchmarkConfig : ManualConfig
{
    public BenchmarkConfig()
    {
        var job = Job.ShortRun;
        if (Environment.Version.Major >= 11)
        {
            job = job.WithToolchain(InProcessEmitToolchain.Instance);
        }

        AddJob(job);
    }
}
