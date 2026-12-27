using System.Net;
using System.Windows;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private FrameworkElement LabAdapter()
    {
        var output=Stack();
        async Task<string> Read(CancellationToken ct)
        {
            var ip=IPAddress.Parse(Targets[target]);
            if(LabDemo)
            {
                await Task.Delay(420,ct);
                LabShow(output,"TP-Link USB Wi-Fi  ·  Demo","802.11ac   ·   5 GHz   ·   Channel 44   ·   Signal 92%\nReceive 866 Mbps   ·   Transmit 780 Mbps   ·   Two other cached radios on this channel\n0 errors   ·   0 dropped packets");
                return "Sample Wi-Fi link.";
            }
            var a=(await Task.Run(()=>LabResolve(ip),ct)).Adapter;
            static string Count(long value)=>value<0?"unavailable":value.ToString("N0");
            var detail=$"{a.Type}   ·   Reported link {a.LinkBits/1e6:0.##} Mbps   ·   IPv4 MTU {a.Mtu}\n"+
                $"Errors {Count(a.Errors)}   ·   Discards {Count(a.Discards)}   ·   Inbound bytes {Count(a.Received)}   ·   Outbound bytes {Count(a.Sent)}";
            LabShow(output,a.Description,detail);
            if(a.Type=="Wireless80211")
            {
                var link=await Task.Run(()=>Wlan.Read(a.Id,true),ct);
                string note=link==null ? "No wireless data available. Check Windows location permission and reconnect if needed." :
                    $"{link.Phy}   ·   {link.Band}   ·   Channel {(link.Channel>0?link.Channel.ToString():"unknown")}   ·   Signal {link.Signal}%\n"+
                    $"Receive {link.RxKbps/1000.0:0.#} Mbps   ·   Transmit {link.TxKbps/1000.0:0.#} Mbps\n"+
                    (link.CoChannel==null ? "Channel sharing unavailable." : $"{link.CoChannel.Length} other radios in the channel cache. Cache age unknown. No scan requested.")+
                    "\nCompare bands or USB positions on the same target. Neighbor counts alone cannot prove interference.";
                output.Children.Add(Box(Stack(H2("Wireless link"),LabNote(note))).Space(top:12));
            }
            else output.Children.Add(Box(Stack(H2("Check the cable and port"),LabNote("Compare the link rate with the expected port rating. If errors increase, try a known-good cable or another port and repeat."))).Space(top:12));
            return $"{a.Type} · {Count(a.Errors)} errors · {Count(a.Discards)} discards";
        }
        return LabCard(Stack(H2("Link, channel and adapter counters"),
            LabNote("Read the adapter Windows routes to your selected target. Wi-Fi details depend on Windows permissions. Link rate is not internet speed. Counters are cumulative."),
            LabFlow(Btn("Read adapter",()=>LabRun(output,"Adapter counters",Read),true),Btn("Compare setups",()=>OpenLab("placement")))),output);
    }

    private sealed record LabReading(string Target,string Label,ProbeStatistics Router,ProbeStatistics Server,bool Reliable);

    private FrameworkElement LabCompare()
    {
        var output=Stack();
        LabReading? before=null;
        Button? second=null;
        async Task<string> Take(bool after,CancellationToken ct)
        {
            var ip=IPAddress.Parse(Targets[target]);
            if(!after) { before=null; second!.IsEnabled=false; }
            else if(before?.Target!=ip.ToString()) throw new ArgumentException("The target changed. Record a new A sample.");
            LabProgress($"Sampling {(after?"B":"A")}   ·   40 probes to {ip} and your router");
            LabReading sample;
            if(LabDemo)
            {
                await Task.Delay(700,ct);
                sample=new(ip.ToString(),after?"Wi-Fi · 5 GHz":"Wi-Fi · 2.4 GHz",LabSample(after?3:10),LabSample(after?43:51),true);
            }
            else
            {
                var path=await Task.Run(()=>LabResolve(ip),ct);
                var phase=await Task.Run(()=>Benchmark.MeasureAsync("Comparison",path,40,200,null,null,ct),ct);
                var wifi=path.Adapter.Type=="Wireless80211" ? await Task.Run(()=>Wlan.Read(path.Adapter.Id),ct) : null;
                string label=path.Adapter.Name+(wifi==null?"":$" · {wifi.Band} · {wifi.Signal}%");
                sample=new(ip.ToString(),label,phase.Local,phase.Remote,LoadTest.CanMeasure(phase)&&phase.Local.Received>=38);
            }
            ct.ThrowIfCancellationRequested();
            if(!after)
            {
                before=sample;
                second!.IsEnabled=true;
            }
            var original=before!;
            output.Children.Add(LabPhase("A   ·   "+original.Label,original.Server,original.Router,original.Target));
            if(!after) return "Baseline · Target p95 "+LabMs(sample.Server.P95);
            output.Children.Add(LabPhase("B   ·   "+sample.Label,sample.Server,sample.Router,sample.Target));
            var report=sample.Reliable&&original.Reliable ?
                $"B − A   ·   Router p95 {sample.Router.P95-original.Router.P95:+0.0;-0.0;0} ms    ·    Target p95 {sample.Server.P95-original.Server.P95:+0.0;-0.0;0} ms" :
                "Inconclusive. A route changed or too few probes received replies.";
            LabShowSummary(output,report,"Negative means faster. Return manually to setup A and repeat. A single comparison does not prove a lasting gain.");
            return report;
        }
        second=Btn("Measure B",()=>LabRun(output,"Compare setups",ct=>Take(true,ct)));
        second.IsEnabled=false;
        return LabCard(Stack(H2("Better Wi-Fi network or USB placement"),
            LabNote("Measure A, then change one thing manually. Move the adapter, select a saved network in Windows or swap the cable. Wait for the connection to settle, then measure B. Use the same target and similar background traffic."),
            LabNote("Note your original setup first. LowerPING does not switch networks or undo a physical change."),
            LabFlow(Btn("Measure A",()=>LabRun(output,"Baseline setup",ct=>Take(false,ct)),true),second,
                Btn("Reset comparison",()=>{before=null;second.IsEnabled=false;output.Children.Clear();}))),output);
    }
}
