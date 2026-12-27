using System.Diagnostics;
using LowerPING;

internal static class FrameInputTests
{
    public static async Task Run()
    {
        static void Check(bool value, string why)
        {
            if (!value) throw new InvalidOperationException(why);
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Invalid frame input accepted.");
        }

        var temp = Directory.CreateTempSubdirectory("LowerPING-frames-");
        string csv = Path.Combine(temp.FullName, "Sam's offline $capture.csv");
        try
        {
            string console = Environment.ProcessPath!;
            var plan = new FramePlan(csv, 1234);
            var command = FrameInput.CaptureCommand(console, plan);
            Check(command.StartsWith("& '", StringComparison.Ordinal) &&
                command.Contains("' --process_id 1234 --qpc_time --v1_metrics --output_file '", StringComparison.Ordinal) &&
                command.EndsWith(@"Sam''s offline $capture.csv'", StringComparison.Ordinal), "PowerShell argument escaping");
            Reject(() => FrameInput.CaptureCommand(console, plan with { Pid = 0 }));
            Reject(() => FrameInput.CaptureCommand(console, plan with { File = csv.Replace('\'', '\u2019') }));
            Reject(() => FrameInput.CaptureCommand(console, plan with { File = @"\\server\frames.csv" }));
            Reject(() => FrameInput.Resolve(csv, 0, default));

            long tick = Stopwatch.GetTimestamp();
            const string header = "Application,ProcessID,SwapChainAddress,QPCTime,MsBetweenPresents";
            File.WriteAllLines(csv, new[] { header }.Concat(Enumerable.Range(0, 401).Select(i => $"Offline.exe,1234,0x1,{tick+i*100},8.5")));
            Reject(() => FrameInput.CaptureCommand(console, plan));
            var auto = FrameInput.Resolve(csv, 0, default);
            Check(auto == plan, "Single PID inference");
            Check(await FrameCapture.ReadAsync(auto, tick, tick + 40_000, default) is { Count: 401 }, "Inferred PID timings");
            Check(await FrameCapture.ReadAsync(auto, tick, tick + 80_000, default) is null, "Coverage still required");
            Reject(() => FrameInput.Resolve(csv, 99, default));
            File.AppendAllText(csv, $"Second.exe,5678,0x2,{tick},8.5\n");
            Reject(() => FrameInput.Resolve(csv, 0, default));
            Check(FrameInput.Resolve(csv, 1234, default) == plan, "Explicit PID selection");
            File.WriteAllText(csv, "CPUStartQPC,SwapChainAddress,ProcessID\n12345,0x1,1234\n");
            Check(FrameInput.Resolve(csv, 0, default) == plan, "CPUStartQPC inference");
            File.WriteAllText(csv, "CPUStartQPCTime,SwapChainAddress,ProcessID\n12345,0x1,1234\n");
            Reject(() => FrameInput.Resolve(csv, 0, default));
            File.WriteAllText(csv, header + "\n");
            Reject(() => FrameInput.Resolve(csv, 0, default));
        }
        finally { File.Delete(csv); temp.Delete(); }
    }
}
