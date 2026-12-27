using System.Net;

namespace LowerPING;

public static class ServerComparison
{
    // One ping object per target. A slow or filtered address cannot stall the other paths.
    public static async Task<List<ProbeSample>[]> Run(IPAddress[] targets, IProgress<int>? progress, CancellationToken ct)
    {
        if (targets.Length is <2 or >3 || targets.Distinct().Count()!=targets.Length ||
            targets.Any(ip=>!Network.IsProbeTarget(ip)))
            throw new ArgumentException("Choose two or three different unicast addresses.");
        int completed=0;
        async Task<List<ProbeSample>> Measure(IPAddress address)
        {
            using var probe=new Probe();
            List<ProbeSample> samples=[];
            for(int n=0;n<24;n++)
            {
                ct.ThrowIfCancellationRequested();
                samples.Add(await probe.SendAsync(address,ct).ConfigureAwait(false));
                int total=Interlocked.Increment(ref completed);
                if(total % targets.Length==0) progress?.Report(total / targets.Length);
                if(n!=23) await Task.Delay(250,ct).ConfigureAwait(false);
            }
            return samples;
        }
        return await Task.WhenAll(targets.Select(Measure));
    }
}
