namespace LowerPING;

public static class FrameInput
{
    public static FramePlan Resolve(string file, int pid, CancellationToken ct)
    {
        if (pid < 0 || !LocalPath.IsSafeFile(file, ".csv", 128 * 1024 * 1024))
            throw new ArgumentException("Choose an existing local PresentMon CSV up to 128 MiB.");
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(input);
        long limit = input.Length;
        var header = reader.ReadLine()?.Split(',') ?? [];
        int process = Array.IndexOf(header, "ProcessID"), swap = Array.IndexOf(header, "SwapChainAddress");
        int clock = Array.IndexOf(header, "QPCTime");
        if (clock < 0) clock = Array.IndexOf(header, "CPUStartQPC");
        if (process < 0 || swap < 0 || clock < 0 || header.Distinct().Count() != header.Length)
            throw new ArgumentException("Capture with --qpc_time and include ProcessID and SwapChainAddress.");
        int found = 0;
        for (int i = 0; input.Position <= limit + 65536 && reader.ReadLine() is { } line; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i >= 500_000 || line.Length > 4096)
                throw new ArgumentException("Capture exceeds the row or line limit. Start a fresh PresentMon CSV.");
            var fields = line.Split(',');
            if (fields.Length != header.Length || !int.TryParse(fields[process], out int value) || value < 1 ||
                !long.TryParse(fields[clock], out long tick) || tick <= 0 || string.IsNullOrWhiteSpace(fields[swap])) continue;
            if (pid > 0 && value != pid) continue;
            if (found != 0 && found != value)
                throw new ArgumentException("Multiple processes found. Enter the workload PID or capture just one process.");
            found = value;
        }
        if (found == 0) throw new ArgumentException("No raw QPC rows for this selection yet. Check the workload and wait for PresentMon to write samples.");
        return new(file, found);
    }

    public static string CaptureCommand(string console, FramePlan plan)
    {
        if (!LocalPath.IsSafeFile(console, ".exe", 512L * 1024 * 1024) || plan.Pid < 1 ||
            !Path.IsPathFullyQualified(plan.File) || plan.File.Length > 260 || !char.IsAsciiLetter(plan.File[0]) ||
            plan.File[1] != ':' || plan.File[2..].Contains(':') || !plan.File.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFullPath(plan.File) != plan.File || Path.GetDirectoryName(plan.File) is not { } directory ||
            !Directory.Exists(directory) || !LocalPath.NoReparsePoints(new DirectoryInfo(directory)) || Path.Exists(plan.File))
            throw new ArgumentException("Select a trusted local PresentMon console program and use a new local CSV path.");
        return $"& {Quote(console)} --process_id {plan.Pid} --qpc_time --v1_metrics --output_file {Quote(plan.File)}";

        static string Quote(string text)
        {
            if (text.Any(char.IsControl) || text.IndexOfAny(['\u2018', '\u2019', '\u201a', '\u201b']) >= 0)
                throw new ArgumentException("Choose a path without special quotation marks or control characters.");
            return "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
        }
    }
}
