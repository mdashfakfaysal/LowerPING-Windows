using System.Net;
using System.Windows;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private FrameworkElement LabServers()
    {
        var fields=Targets.Take(3).Select((value,n)=>LabField($"Server {n+1}",value,190)).ToArray();
        var result=Stack();
        var compare=Btn("Compare servers",()=>LabRun(result,"Compare servers",Run),true);
        async Task<string> Run(CancellationToken ct)
        {
            var addresses=fields.Where(t=>!string.IsNullOrWhiteSpace(t.Text)).Select(t=>LabAddress(t.Text)).Distinct().ToArray();
            if(addresses.Length<2) throw new ArgumentException("Enter two or three distinct IP addresses.");
            var samples=addresses.Select(_=>new List<ProbeSample>()).ToArray();
            if(LabDemo) await Task.Delay(650,ct);
            else
            {
                var rounds=new Progress<int>(n=> { if(!ct.IsCancellationRequested && LabRunning)
                    LabProgress($"Comparing direct paths   ·   {n} of 24 rounds"); });
                samples=await ServerComparison.Run(addresses,rounds,ct);
            }
            var rows=addresses.Select((ip,i)=>(ip,stats:LabDemo ? LabSample(38+i*15) : ProbeStatistics.From(samples[i]))).ToArray();
            double largest=Math.Max(1,rows.Max(t=>t.stats.P95)??1);
            bool valid=rows.All(t=>t.stats.Received>=20 && t.stats.LossPercent<=5);
            var best=rows.OrderBy(t=>t.stats.P95).First();
            foreach(var (ip,stats) in rows)
            {
                var bar=new ProgressBar{Height=6,Minimum=0,Maximum=largest,Value=stats.P95??0}.Named("Slow ping "+LabMs(stats.P95));
                bar.SetResourceReference(ForegroundProperty,"Accent");
                bar.SetResourceReference(BackgroundProperty,"Rule");
                result.Children.Add(Box(Stack(H2(ip.ToString()),LabNote(LabStats(stats)),bar)).Space(bottom:10));
            }
            LabShowSummary(result,valid ? $"Lowest observed p95   ·   {best.ip}   ·   {LabMs(best.stats.P95)}" : "Too few replies to compare paths reliably.",
                "Short sample. Compare repeatedly, then choose the matching region inside the game if available. No firewall rules were changed.");
            return valid ? $"Compared {rows.Length} servers. Lowest p95 was {LabMs(best.stats.P95)}." : "Inconclusive. Check replies.";
        }
        return LabCard(Stack(H2("Closer server"),
            LabNote("Replace these public references with known server IPs to compare game regions. Use only targets you may ping. Each receives 24 probes in parallel with the other paths."),
            LabFlow(fields.Select((t,n)=>LabLabel($"Server {n+1}",t)).ToArray()),
            LabFlow(compare,Btn("Reset targets",()=>{ for(int n=0;n<fields.Length;n++) fields[n].Text=Targets[n]; result.Children.Clear(); }))),
            result);
    }

    private static void LabShowSummary(StackPanel output,string title,string note)=>
        output.Children.Insert(0,Box(Stack(H2(title),LabNote(note)),"Flag").Space(bottom:10));

    private FrameworkElement LabPath(bool mtu)
    {
        var address=LabField("Target IP",Targets[target],224);
        var result=Stack();
        string label=mtu?"Check path MTU":"Trace route";
        async Task<string> Run(CancellationToken ct)
        {
            var ip=LabAddress(address.Text);
            if(mtu)
            {
                string response;
                if(LabDemo) { await Task.Delay(500,ct); response="Example only · 1500-byte IPv4 echo succeeded."; }
                else response=await Task.Run(()=>PathChecks.MtuAsync(ip,LabResolve(ip).Adapter.Mtu,ct),ct);
                LabShow(result,"Path MTU  ·  "+ip,response);
                return response;
            }
            var hops=Stack(H2("Path to "+ip));
            result.Children.Add(Box(hops));
            int count=0;
            void AddHop(string text)
            {
                if(ct.IsCancellationRequested) return;
                hops.Children.Add(LabNote(text));
                LabProgress($"Tracing route   ·   {++count} observations");
            }
            if(LabDemo)
            {
                foreach(var step in new[]{"1   Router   ·   4 ms","2   Provider   ·   12 ms","3   No reply",$"4   {ip}   ·   43 ms"})
                {
                    await Task.Delay(240,ct);
                    AddHop(step);
                }
            }
            else
            {
                var progress=new Progress<string>(AddHop);
                await PathChecks.TraceAsync(ip,progress,ct);
            }
            return "Trace completed. Addresses appear only on the Routes page.";
        }
        return LabCard(Stack(H2(mtu?"Find the largest successful IPv4 echo":"See which hops reply"),
            LabNote(mtu ? "Check the path with bounded don't-fragment probes. A silent hop can make the result inconclusive. Your adapter stays unchanged." :
                "Send up to 24 ICMP probes. Routers can skip or delay replies while still forwarding traffic. A slow intermediate hop alone does not locate a problem."),
            LabFlow(LabLabel("Target IP",address),Btn("Use current target",()=>address.Text=Targets[target])),
            LabFlow(Btn(label,()=>LabRun(result,label,Run),true))),result);
    }

    private FrameworkElement LabRelay() => Stack(Box(Stack(H2("Direct path only"),
        LabNote("Faster route requires an operating relay network. This build has no relay provider or tunnel. It cannot measure or offer a shortcut."),
        LabFlow(Btn("Compare servers",()=>OpenLab("targets"),true),Btn("Trace direct path",()=>OpenLab("route")))),"Hero"),
        Box(Stack(H2("A lower-ping region"),LabNote("Compare official game server addresses, choose a region through the game’s own menu, then check a match. Public DNS addresses are useful references but cannot predict a match’s ping."))).Space(top:14));

    private FrameworkElement LabDns()
    {
        var name=LabField("Host name","example.com",210);
        var resolver=LabField("Optional resolver","",190);
        var result=Stack();
        async Task<string> Run(CancellationToken ct)
        {
            string domain=name.Text.Trim();
            IPAddress? ip=string.IsNullOrWhiteSpace(resolver.Text)?null:LabAddress(resolver.Text);
            if(domain.Length>253 || Uri.CheckHostName(domain)!=UriHostNameType.Dns || !domain.Contains('.') ||
               !domain.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-'))
                throw new ArgumentException("Use an ASCII or Punycode host name without a URL scheme.");
            string detail;
            if(LabDemo)
            {
                await Task.Delay(430,ct);
                detail="Example only · Cache 0.7 ms   ·   Windows DNS 12 ms"+(ip==null?"":"   ·   Explicit resolver 15 ms");
            }
            else detail=await Task.Run(()=>WindowsSettings.CompareDnsAsync(domain,ip,ct),ct);
            LabShow(result,"Name lookup   ·   "+domain,detail);
            return "Lookup timing completed. No DNS configuration changed.";
        }
        return LabCard(Stack(H2("Compare lookup times"),LabNote("Query your local cache, Windows DNS and an optional resolver. They will receive the hostname. DNS timing can affect startup but does not measure in-game latency."),
            LabFlow(LabLabel("Host name",name),LabLabel("Optional resolver IP",resolver)),
            LabFlow(Btn("Compare DNS",()=>LabRun(result,"DNS comparison",Run),true))),result);
    }
}
