using System.Net;
using System.Windows;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private static string ToolkitRate(double? v)=>v is >0 ? $"{v:0.#} Mbps" : "Unavailable";
    private static string ToolkitRadio(WlanSnapshot? wifi)=>wifi is null
        ? "Radio details unavailable. Check Windows location access and your connection."
        : $"{wifi.Band} · Channel {(wifi.Channel>0 ? wifi.Channel.ToString() : "unknown")} · {wifi.Signal}% signal · {wifi.Phy}\n" +
          $"Receive {ToolkitRate(wifi.RxKbps/1000d)} · Send {ToolkitRate(wifi.TxKbps/1000d)} · Negotiated rates";

    private static NetworkPath ToolkitRoute(IPAddress address,bool wired)
    {
        var path=Network.Path(address) ?? throw new ToolkitException("No path to this target. Check your connection.");
        if (wired ? !path.Adapter.Type.Contains("Ethernet",StringComparison.OrdinalIgnoreCase) : path.Adapter.Type!="Wireless80211")
            throw new ToolkitException($"The route uses {path.Adapter.Name}. Switch to {(wired ? "Ethernet" : "Wi-Fi")} to use this tool.");
        return path;
    }

    private sealed class ToolkitException(string message):Exception(message);

    private async Task ToolkitRun(TextBlock note, Button cancel, Func<CancellationToken,Task> run)
    {
        using var source=new CancellationTokenSource();
        if(LabRunning || busy) { note.Text="Finish the current test first."; return; }
        if(!BeginLab(source.Cancel)) { note.Text="A session or recovery is active. Finish it before testing."; return; }
        void Stop(object sender,RoutedEventArgs args)=>source.Cancel();
        cancel.Click+=Stop;
        cancel.Visible(true);
        try { await run(source.Token); }
        catch(OperationCanceledException) { note.Text="Stopped. The incomplete reading was discarded."; }
        catch(ToolkitException ex) { note.Text=ex.Message; }
        catch(Exception) { note.Text="Couldn’t read the active connection. Check Windows permissions and try again."; }
        finally { cancel.Click-=Stop; cancel.Visible(false); EndLab(); }
    }

    private FrameworkElement ToolkitChannel()
    {
        var note=Txt("Uses cached results only. No active scan. The cache age is unknown.",14,"Soft");
        var view=Stack();
        var stop=Btn("Stop",()=>{});
        stop.Visible(false);
        async Task Inspect(bool monitorChanges,CancellationToken ct)
        {
            var ip=IPAddress.Parse(Targets[target]);
            view.Children.Clear();
            note.Text="Reading the current radio…";
            bool demo=options.Fixture || options.Automated;
            var route=demo ? null : await Task.Run(()=>ToolkitRoute(ip,false),ct);
            WlanSnapshot? radio=demo ? new("demo","5 GHz",161,93,"802.11ac",866700,866700,
                [new("1","",-68),new("2","",-80)]) : await Task.Run(()=>Wlan.Read(route!.Adapter.Id,true),ct);
            ct.ThrowIfCancellationRequested();
            view.Children.Add(Txt(ToolkitRadio(radio),15,"Ink",true).Space(top:9));
            if(radio==null) { note.Text="The current Wi-Fi association is unavailable."; return; }
            var nearby=radio.CoChannel;
            view.Children.Add(Txt(nearby==null ? "No channel cache available." :
                $"{nearby.Length} other cached access points on this channel." +
                (nearby.Length==0 ? "" : $" Strongest {nearby.Max(x=>x.Rssi)} dBm.")+
                " Channel sharing alone cannot prove congestion. Cache age unknown.",14,"Soft").Space(top:6));
            note.Text="Cached Wi-Fi details · "+DateTime.Now.ToShortTimeString();
            if(!monitorChanges) return;
            using var watch=demo ? null : WlanWatch.TryStart(route!.Adapter.Id);
            if(!demo && watch==null) throw new ToolkitException("Windows did not grant access to roaming notifications.");
            int seen=0;
            for(int i=1;i<=60;i++)
            {
                await Task.Delay(demo ? 35 : 1000,ct);
                int count=watch?.Roams ?? (i>=28 ? 1 : 0);
                if(count>seen) view.Children.Add(Txt($"At {i} s · {count-seen} completed roam event(s)",14,"Accent"));
                seen=count;
                note.Text=$"{i} / 60 seconds · {seen} roaming completions on the starting adapter.";
            }
            Record("Roaming watch",note.Text);
        }
        return Stack(note,ToolkitButtons(
            Btn("Review channel",()=>_=ToolkitRun(note,stop,ct=>Inspect(false,ct)),true),
            Btn("Watch for 60 s",()=>_=ToolkitRun(note,stop,ct=>Inspect(true,ct))),
            Btn("Location permissions",()=>ToolkitOpenSettings("privacy-location")),stop),view);
    }

    private sealed record ToolkitRunData(string Target,Guid AdapterId,string Link,ProbeStatistics Router,ProbeStatistics Server,
        bool Stable)
    {
        public bool Complete=>Stable && Router.Received==20 && Server.Received==20;
        public string Summary=>$"{Link}\nRouter {Stats(Router)}\nServer {Target} · {Stats(Server)}"+
            (!Stable ? "\nPath or radio changed, or stability could not be verified. Repeat this run." : "");
        private static string Stats(ProbeStatistics data)=>$"p95 {Reading.Ms(data.P95)} · jitter {Reading.Ms(data.Jitter)} · {data.Unanswered}/{data.Sent} unanswered";
    }

    private static async Task<ToolkitRunData> ToolkitSample(IPAddress ip,bool wired,int? fixture,IProgress<int> progress,CancellationToken ct)
    {
        if(fixture is int index)
        {
            ProbeStatistics Demo(double median)=>ProbeStatistics.From(Enumerable.Range(0,20)
                .Select(i=>new ProbeSample(DateTimeOffset.UnixEpoch.AddSeconds(i),median+i%3,"Demo")));
            for(int i=1;i<=20;i++) { await Task.Delay(35,ct); progress.Report(i); }
            return new(ip.ToString(),Guid.Empty,wired ? "Demo Ethernet · 1 Gbps · full duplex" :
                $"Demo Wi-Fi · 5 GHz · Channel 161 · {73+index*8}% signal",Demo(7-index*2),Demo(49-index*2),true);
        }
        var path=ToolkitRoute(ip,wired);
        if(!IPAddress.TryParse(path.Gateway,out var gateway)) throw new ToolkitException("No local gateway is available for comparison.");
        var id=path.Adapter.Id;
        var linkCheck=new TrialLink(path);
        bool stable=linkCheck.Observe(path);
        string? duplex=null;
        if(wired)
        {
            try { duplex=(await WindowsSettings.InspectAsync(id,ct)).Adapter.Duplex; }
            catch(Exception) when (!ct.IsCancellationRequested) { }
        }
        using var watch=wired ? null : WlanWatch.TryStart(id);
        using var router=new Probe();
        using var remote=new Probe();
        List<ProbeSample> local=[], distant=[];
        bool SameRoute(NetworkPath? p)=>p!=null && path.Adapter.Id==p.Adapter.Id && path.Source==p.Source && path.Gateway==p.Gateway;
        for(int i=1;i<=20;i++)
        {
            ct.ThrowIfCancellationRequested();
            var current=Network.Path(ip);
            stable &= linkCheck.Observe(current);
            if(!SameRoute(current)) throw new ToolkitException("Route changed. Repeat the sample on a stable connection.");
            var replies=await Task.WhenAll(router.SendAsync(gateway,ct),remote.SendAsync(ip,ct));
            local.Add(replies[0]); distant.Add(replies[1]); progress.Report(i);
            if(i<20) await Task.Delay(300,ct);
        }
        var after=ToolkitRoute(ip,wired);
        if(!SameRoute(after)) throw new ToolkitException("Route changed. Repeat this sample.");
        var end=wired ? null : Wlan.Read(id);
        stable &= linkCheck.Observe(after) && (wired || watch?.Changes==0);
        string counters(long before,long now)=>before>=0 && now>=before ? (now-before).ToString() : "unknown";
        string link=wired ? $"{ToolkitRate(after.Adapter.LinkBits/1e6)} · " +
            (duplex switch { "True"=>"Full duplex", "False"=>"Half duplex", _=>"Duplex unknown" }) +
            $" · Errors {counters(path.Adapter.Errors,after.Adapter.Errors)} · Discards {counters(path.Adapter.Discards,after.Adapter.Discards)}" :
            ToolkitRadio(end);
        return new(ip.ToString(),id,link,ProbeStatistics.From(local),ProbeStatistics.From(distant),stable);
    }

    private FrameworkElement ToolkitCompare(bool wired)
    {
        var readings=new List<ToolkitRunData>();
        var resultsPanel=Stack();
        var summary=Txt("",14,"Accent",true);
        var note=Txt("",14,"Soft");
        var stop=Btn("Stop",()=>{});
        stop.Visible(false);
        Button begin=null!;
        begin=Btn("Measure A",()=>_=ToolkitRun(note,stop,Measure),true);
        var reset=Btn("Reset comparison",()=>
        {
            if(LabRunning) return;
            readings.Clear(); resultsPanel.Children.Clear(); note.Text=summary.Text="";
            begin.IsEnabled=true; begin.Content="Measure A"; begin.Named("Measure A");
        });
        async Task Measure(CancellationToken ct)
        {
            int n=readings.Count;
            if(n>=3) return;
            var ip=IPAddress.Parse(Targets[target]);
            if(n>0 && readings[0].Target!=ip.ToString()) throw new ToolkitException("Restore the original target or reset the comparison.");
            var report=new Progress<int>(i=>{ if(!ct.IsCancellationRequested && readings.Count==n) note.Text=$"Run {(char)('A'+n)} · {i} / 20 pairs"; });
            note.Text=$"Preparing run {(char)('A'+n)}…";
            int? fixture=options.Fixture || options.Automated ? n : null;
            var result=await Task.Run(()=>ToolkitSample(ip,wired,fixture,report,ct),ct);
            ct.ThrowIfCancellationRequested();
            if(readings.Count>0 && readings[0].AdapterId!=result.AdapterId)
                throw new ToolkitException("A different adapter is active. Return to the original adapter or reset the comparison.");
            readings.Add(result);
            string tag=$"Run {(char)('A'+n)}";
            resultsPanel.Children.Add(Box(Stack(Txt(tag,14,"Accent",true),Txt(result.Summary,14).Space(top:4)),"Sel",12,14,10).Space(top:8));
            Record($"{(wired ? "Cable check" : "Wi-Fi comparison")} · {tag}", result.Summary);
            note.Text=n<2 ? "Change one thing manually, let the connection settle, then measure again." : "Return to the original connection or placement manually.";
            if(n>0)
                summary.Text=readings[0].Complete && result.Complete
                    ? $"{tag} vs A · Router p95 {result.Router.P95-readings[0].Router.P95:+0.0;-0.0;0.0} ms · Server p95 {result.Server.P95-readings[0].Server.P95:+0.0;-0.0;0.0} ms. Repeat before drawing conclusions."
                    : "Skipped comparison. Check unanswered probes and connection changes.";
            begin.IsEnabled=n<2;
            begin.Content=n==2 ? "Complete" : $"Measure {(char)('B'+n)}";
            begin.Named((string)begin.Content);
        }
        var controls=ToolkitButtons(begin,stop,reset);
        if(!wired) controls.Children.Add(Btn("Wi-Fi settings",()=>ToolkitOpenSettings("network-wifi")).Space(right:8,top:8));
        return Stack(Txt(wired ? "Measure with your current cable, swap it manually, then measure again on the same port." :
            "Note the original network and position. Compare saved bands or networks in Windows, or move your USB adapter between runs. Restore the original manually when done.",14),
            Txt("Each run sends 20 pings to your router and 20 to the selected public target. A short sample is only a clue.",14,"Soft").Space(top:5),
            controls,note.Space(top:8),summary.Space(top:5),resultsPanel);
    }
}
