namespace LowerPING;

public record Notice(string Text, ExperimentReport? Experiment = null, TrafficWindow? Traffic = null, bool Done = false, bool Error = false, bool RecoveryVerified = false);
public record NicRequest(Guid AdapterId, string Keyword, string Original, string Candidate, string Target, Profile Profile, LoadPlan? Load, FramePlan? Frames, string? Game, bool Batch);
public record QosRequest(int Pid, long StartedUtcTicks, ulong BitsPerSecond, string Target, string? Game, bool Intense);

public record TrafficProcess(int Pid, string Name, string? Path, long? StartedUtcTicks, double DownloadMbps, double UploadMbps,
    long TotalReceived, long TotalSent, int TcpEndpoints, int UdpEndpoints, string[] Endpoints);
public record TrafficWindow(int EventsLost, double Seconds, TrafficProcess[] Processes);
