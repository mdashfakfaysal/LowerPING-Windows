using System.Net;
using System.Windows;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private static LoadPlan[] LabPlans(string down,string up,string downBudget,string upBudget,bool get,bool post)
    {
        static LoadPlan Plan(string url,string budget,bool download)
        {
            if (!int.TryParse(budget,out int limit) || limit is <16 or >256)
                throw new ArgumentException("Use a whole number from 16 to 256 MiB for each selected direction.");
            if (!Uri.TryCreate(url.Trim(),UriKind.Absolute,out var endpoint))
                throw new ArgumentException("Enter a valid HTTPS address.");
            var plan=new LoadPlan(download?endpoint:null,download?null:endpoint,limit);
            plan.Validate();
            return plan;
        }
        var plans=new List<LoadPlan>();
        if (get) plans.Add(Plan(down,downBudget,true));
        if (post) plans.Add(Plan(up,upBudget,false));
        return plans.ToArray();
    }

    private static void CheckLabs()
    {
        const string a="https://example.invalid/d", b="https://example.invalid/u";
        var both=LabPlans(a,b,"16","256",true,true);
        Require(both is [{BudgetMiB:16,Upload:null,Download:not null},{BudgetMiB:256,Download:null,Upload:not null}],"separate load budgets");
        Require(LabPlans("",b,"0","64",false,true) is [{BudgetMiB:64,Download:null}],"upload only");
        Require(LabPlans(a,"","32","",true,false) is [{BudgetMiB:32,Upload:null}],"download only");
        foreach(var (url,budget) in new[]{(a,"15"),(b,"257"),(a,"32.1"),("http://example.invalid","16"),("https://user@example.invalid/","16")})
        {
            try { LabPlans(url,b,budget,"64",true,true); }
            catch(ArgumentException) { continue; }
            throw new InvalidOperationException("Invalid load settings accepted.");
        }
        Console.WriteLine("PASS independent transfer limits, single direction, endpoint validation");
    }

    private async Task<string> LabGuardLoad(IPAddress ip,LoadPlan[] plans,StackPanel output,CancellationToken ct)
    {
        if(LabDemo) return await LabMeasureLoad(ip,plans,output,ct);
        var game=string.IsNullOrWhiteSpace(boostExe.Text) ? null : boostExe.Text.Trim();
        if(await Task.Run(()=>Protection.RunningGame(game),ct)!=null)
            throw new ArgumentException("A protected game is running. Close it before a load test.");
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watch=Task.Run(()=>Protection.CancelOnGameAsync(game,_=>{},guard));
        try
        {
            var summary=await LabMeasureLoad(ip,plans,output,guard.Token);
            guard.Token.ThrowIfCancellationRequested();
            return summary;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested && guard.IsCancellationRequested)
        {
            LabShow(output,"Test cancelled","A protected game opened. No verdict was recorded.");
            return "Stopped to protect a game.";
        }
        finally
        {
            guard.Cancel();
            await watch;
        }
    }

    private FrameworkElement LabLoad()
    {
        var result=Stack();
        var downBudget=LabField("Download data limit","128",108);
        var upBudget=LabField("Upload data limit","128",108);
        const string get="https://example.invalid/down", post="https://example.invalid/up";
        var down=LabField("Download address","",265);
        var up=LabField("Upload address","",265);
        var custom=LabFlow(LabLabel("HTTPS download",down),LabLabel("HTTPS upload",up));
        var warning=LabNote("");
        var consent=Txt("",14);
        var agree=new CheckBox { Content=consent,VerticalContentAlignment=VerticalAlignment.Center }.Named("Allow test payload");
        RadioButton[] ways=[],providers=[];
        var start=Btn("Start quick test",()=>StartLoad(),true);
        var direction=Segments("Direction",["Both","Download","Upload"],_=>Update(),out ways);
        var provider=Segments("Transfer service",["Example","Custom HTTPS"],_=>Update(),out providers);
        void Update()
        {
            agree.IsChecked=false;
            bool own=providers[1].IsChecked==true;
            down.IsEnabled=downBudget.IsEnabled=ways[2].IsChecked!=true;
            up.IsEnabled=upBudget.IsEnabled=ways[1].IsChecked!=true;
            custom.Visible(own);
            try
            {
                var plans=Plans();
                warning.Text=LabDemo ? "Demo only. No traffic leaves this PC." :
                    "Your IP is visible to "+string.Join(", ",plans.Select(p=>(p.Download??p.Upload!).IdnHost).Distinct())+
                    ". Use only authorized servers. This can temporarily saturate the connection.";
                consent.Text=$"Allow up to {plans.Sum(p=>p.BudgetMiB)} MiB of payload including warm-up, plus network overhead.";
                agree.Named(consent.Text); agree.IsEnabled=true;
            }
            catch(Exception ex) when(ex is ArgumentException or UriFormatException) { warning.Text=ex.Message; consent.Text="Check the selected limits and addresses."; agree.IsEnabled=false; }
        }
        LoadPlan[] Plans()=>LabPlans(providers[1].IsChecked==true ? down.Text : get,providers[1].IsChecked==true ? up.Text : post,
            downBudget.Text,upBudget.Text,ways[2].IsChecked!=true,ways[1].IsChecked!=true);

        void StartLoad()
        {
            if(agree.IsChecked!=true || !agree.IsEnabled) return;
            var selected=IPAddress.Parse(Targets[target]);
            LoadPlan[] plans;
            try { plans=Plans(); }
            catch(ArgumentException ex) { LabShow(result,"Check your inputs",ex.Message);return; }
            agree.IsChecked=false;
            LabRun(result,"Quick test",ct=>LabGuardLoad(selected,plans,result,ct));
        }
        agree.Checked+=(_,_)=>start.IsEnabled=true;
        agree.Unchecked+=(_,_)=>start.IsEnabled=false;
        start.IsEnabled=false;
        foreach(var edit in new[]{down,up,downBudget,upBudget}) edit.TextChanged+=(_,_)=>Update();
        ways[0].IsChecked=true;
        providers[0].IsEnabled=LabDemo;
        providers[LabDemo ? 0 : 1].IsChecked=true;
        var settings=Stack(H2("Does your ping climb when the line is busy?"),
            LabNote("First we ping your router and public target on a quiet line. Each selected direction then runs separately for 40 probes."),
            LabDemo ? LabFlow(LabLabel("Transfer service",provider),LabLabel("Direction",direction)) : LabLabel("Direction",direction),custom,
            LabFlow(LabLabel("Download limit · MiB",downBudget),LabLabel("Upload limit · MiB",upBudget)),
            warning,agree.Space(top:6,bottom:8),LabFlow(start,Btn("Router SQM guide",()=>OpenLab("sqm"))));
        return LabCard(settings,result);
    }

    private async Task<string> LabMeasureLoad(IPAddress ip,LoadPlan[] plans,StackPanel output,CancellationToken ct)
    {
        const int count=40, interval=200;
        var lines=new List<string>();
        LabProgress($"Idle   ·   40 probes to {ip} and your router");
        NetworkPath? path=null;
        Phase? idle=null;
        if(LabDemo)
        {
            await Task.Delay(750,ct);
            output.Children.Add(LabPhase("Idle",LabSample(45),LabSample(4),"Demo data"));
        }
        else
        {
            path=await Task.Run(()=>LabResolve(ip),ct);
            var measured=await Task.Run(()=>Benchmark.MeasureAsync("Idle",path,count,interval,null,null,ct),ct);
            idle=measured;
            output.Children.Add(LabPhase("Idle",measured.Remote,measured.Local,$"Target {ip}   ·   "+string.Join(" ",measured.Notes)));
            if(!LoadTest.CanMeasure(measured))
            {
                output.Children.Insert(0,Box(LabNote("Baseline inconclusive. No transfer started. Try another target or repeat on a quiet link.")).Space(bottom:12));
                return "Baseline inconclusive. No load generated.";
            }
        }
        scroll.ScrollToTop();
        foreach(var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            bool upload=plan.Upload!=null;
            string name=upload ? "Upload" : "Download";
            LabProgress(name+"   ·   Calibrating transfer rate…");
            if(LabDemo)
            {
                await Task.Delay(850,ct);
                var demo=upload ? "Possible queueing during upload. Compare over Ethernet and review router SQM." : "No clear queueing signal.";
                lines.Add($"{name} · {demo}");
                output.Children.Insert(0,LabPhase(name,LabSample(upload?95:47),LabSample(4.5),"Demo data · "+demo));
                continue;
            }
            bool running=true;
            var updates=new Progress<LoadProgress>(p=>
            {
                if (running && !ct.IsCancellationRequested)
                    LabProgress($"{name}   ·   {p.ProbesStarted}/{count} probes   ·   {p.PayloadBytes/1048576.0:0.0} of {plan.BudgetMiB} MiB");
            });
            LoadResult result;
            try
            {
                await using var test=new LoadTest(path!,idle!,plan,count,interval,updates);
                result=await Task.Run(()=>test.RunAsync(ct),ct);
            }
            finally { running=false; }
            string spent=$"{result.PayloadBytes/1048576.0:0.00} MiB including warm-up";
            if(result.Measurement is not { } phase)
            {
                lines.Add($"{name} inconclusive. {spent}.");
                output.Children.Insert(0,Box(Stack(H2(name+" stopped"),LabNote(spent+" · "+result.Message))).Space(bottom:12));
                if(result.RateLimited) break;
                continue;
            }
            string pace=result.Paced ? "Paced. This cannot rule out delay at higher speeds. " : "";
            string detail=$"{phase.DownloadMbps+phase.UploadMbps:0.0} Mbps   ·   {spent}\n{pace}{result.Message}";
            lines.Add($"{name} · {detail}");
            output.Children.Insert(0,LabPhase(name,phase.Remote,phase.Local,detail+" "+string.Join(" ",phase.Notes)));
            if(result.RateLimited) break;
        }
        output.Children.Insert(0,Box(Stack(H2("Quick test  ·  "+ip),LabNote(string.Join("\n",lines)),
            LabNote("p95 is the time within which 95% of replies arrived. A single run cannot prove the cause of a spike.")),"Flag").Space(bottom:12));
        output.BringIntoView(new Rect(0,0,1,1));
        return string.Join("\n",lines);
    }

    private static FrameworkElement LabSqm()
    {
        var down=LabField("Measured download");
        var up=LabField("Measured upload");
        var margin=LabField("Headroom","10",92);
        var value=Txt("",18,"Accent",true);
        void Calculate()
        {
            value.Text=double.TryParse(down.Text,out var d) && d is >0 and <=100000 &&
                double.TryParse(up.Text,out var u) && u is >0 and <=100000 &&
                double.TryParse(margin.Text,out var h) && h is >0 and <100 ?
                $"Download {d*(1-h/100):0.##} Mbps    ·    Upload {u*(1-h/100):0.##} Mbps" :
                "Enter positive line rates and a headroom percentage between 0 and 100.";
        }
        foreach(var edit in new[]{down,up,margin}) edit.TextChanged+=(_,_)=>Calculate();
        Calculate();
        return Stack(Box(Stack(H2("Estimate router shaping rates"),LabNote("Use sustained speeds from an unconstrained connection. A paced quick test may underestimate your line."),
            LabFlow(LabLabel("Download · Mbps",down),LabLabel("Upload · Mbps",up),LabLabel("Headroom · %",margin)),
            value.Space(top:14)),"Hero"),
            Box(Stack(H2("Manual router check"),LabNote("1. Save current router settings. Look for Smart Queue Management (SQM) or a traffic shaper. Support varies by router."),
                LabNote("2. If supported, enter the calculated rates in the matching units. This reserves some bandwidth at the cost of peak throughput."),
                LabNote("3. Repeat your test on the same connection. Restore your saved settings if delay or throughput gets worse. LowerPING never writes to your router."))).Space(top:14));
    }
}
