using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ScopeFind.Core.Configuration;
using ScopeFind.Core.Indexing;
using Xunit;
using Xunit.Abstractions;

namespace ScopeFind.Tests;

public sealed class IndexBenchmark(ITestOutputHelper output)
{
    [Fact]
    public async Task ReportStartupAndQueryLatency()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("SCOPE_FIND_BENCHMARK_FILES"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var count) || count is < 2000 or > 250000)
        { output.WriteLine("Set SCOPE_FIND_BENCHMARK_FILES=2000..250000 to run this local measurement."); return; }
        using var box = new Sandbox();
        for (var i = 0; i < count;)
        {
            var folder = Path.Combine(box.Data, $"sample-{i / 400:0000}");
            Directory.CreateDirectory(folder);
            var stop = Math.Min(i + 400, count);
            for (; i < stop; ++i)
            {
                var extension = i % 7 == 0 ? ".pdf" : ".txt";
                var stem = i % 13 == 0 ? "合同" : "invoice";
                File.WriteAllText(Path.Combine(folder, $"{stem}-{i:000000}{extension}"), "");
            }
        }
        var settings = box.Set(new FolderSettings(box.Data, Monitor: false));
        var watch = Stopwatch.StartNew();
        await using (var engine = box.Engine())
        {
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.Changed += status =>
            {
                if (status.RowsChanged && status.Folders.Any(f => f.Stage is IndexStage.Scanning or IndexStage.NotMonitored)) first.TrySetResult();
            };
            await engine.ApplyAsync(settings);
            await first.Task.WaitAsync(TimeSpan.FromMinutes(3));
            Assert.NotEmpty((await Sandbox.Find(engine)).Entries);
            output.WriteLine($"files={count} cold_first_page_ms={watch.ElapsedMilliseconds}");
            await WaitReady(engine);
            output.WriteLine($"cold_build_ms={watch.ElapsedMilliseconds}");
        }
        watch.Restart();
        await using var restarted = box.Engine();
        await restarted.ApplyAsync(settings);
        Assert.NotEmpty((await Sandbox.Find(restarted)).Entries);
        output.WriteLine($"warm_first_page_ms={watch.ElapsedMilliseconds}");
        await WaitReady(restarted);
        output.WriteLine($"warm_validated_ms={watch.ElapsedMilliseconds}");
        var times = new List<double>();
        for (var i = 0; i < 15; ++i)
            foreach (var q in new[] { "合同", "合同 ext:pdf", "*.pdf", "invoice-001234", "very-rare-no-match" })
            {
                watch.Restart();
                _ = await Sandbox.Find(restarted, q);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
        times.Sort();
        var p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
        output.WriteLine($"query_samples={times.Count} query_p95_ms={p95:0.0} index_file_bytes={new FileInfo(box.Store.DatabaseFile).Length}");
    }

    private static async Task WaitReady(IndexEngine index)
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (index.Status.Folders.Any(f => f.Stage != IndexStage.NotMonitored))
        {
            Assert.True(index.Status.Error is null, index.Status.Error);
            Assert.True(DateTime.UtcNow < deadline, "Benchmark scan timed out.");
            await Task.Delay(50);
        }
    }
}
