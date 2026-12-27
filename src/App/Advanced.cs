using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private void LaunchAdvanced(string tab)
    {
        if (options.Automated) return;
        bool recovery=tab is "recovery" or "verify";
        if (busy || LabRunning || ProtectedGame || Active().Length!=0 && (tab!="verify" || tweaks.Any(t=>t.State.Phase==TweakPhase.On)))
        {
            MessageBox.Show(this,"End the protected session, stop active tests and turn off Boost before opening the lab."); return;
        }
        var title=tab switch { "traffic"=>"Per-app upload limit", "frames"=>"Frame capture", "recovery"=>"Restore a saved change", "verify"=>"Check pending recovery", _=>"Adapter trials" };
        var body=Stack(H1(title));
        var window=PanelWindow(title,body,720,695);
        var log=Txt("",14,"Soft");
        var controls=Stack();
        var stop=Btn("Stop and check recovery",CancelLab);
        var recent=new List<string>();
        stop.Visible(false);
        bool working=false;
        bool installed=options.Installed || options.Fixture;
        string? game=string.IsNullOrWhiteSpace(boostExe.Text)?null:boostExe.Text.Trim();
        string address=Targets[target];
        void Write(string line)
        {
            recent.Add(line);
            if(recent.Count>12)recent.RemoveAt(0);
            log.Text=string.Join("\n",recent);
        }
        bool Confirm(string text)=>options.Fixture || MessageBox.Show(window,text+"\n\nWindows will ask for administrator approval. Continue?",
            title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
        async void Work(Func<CancellationToken,Task> job)
        {
            using var stopSource=new CancellationTokenSource();
            if(working || !BeginLab(stopSource.Cancel,recovery)) return;
            working=true;controls.IsEnabled=false;stop.Visible(true);recent.Clear();
            try { await job(stopSource.Token); }
            catch(OperationCanceledException){Write("Stopped. Check the latest worker messages for recovery status.");}
            catch(Exception ex){Write("Stopped • "+ex.Message);}
            finally
            {
                working=false;controls.IsEnabled=true;stop.Visible(false);
                if(recent.Count>0)Record(title,log.Text);
                EndLab();
            }
        }
        window.Closing+=(_,e)=>{if(working){e.Cancel=true;CancelLab();}};
        body.Children.Add(Txt(options.Fixture?"Demo data   ·   No network activity or system changes.":installed?
            "Installed   ·   Review each change before granting administrator access.":"Portable   ·   Install the matching MSI for recoverable settings changes.",14,"Yellow").Space(top:8));
        body.Children.Add(Box(controls).Space(top:16));
        body.Children.Add(stop.Space(top:10));
        body.Children.Add(log.Space(top:12));
        if(recovery)
        {
            bool verify=tab=="verify";
            controls.Children.Add(Txt(verify ? "Finish interrupted operations and check the protected journal. This leaves retained settings in place." :
                "Restore the latest saved driver change. If recovery is pending it will be handled first. The link can briefly disconnect. Close live games first."));
            var restore=Btn("Review recovery",()=>
            {
                if(!Confirm(verify ? "Check and repair pending changes only? Your connection may briefly drop." : "Restore the last saved setting? This can restart the network adapter."))return;
                Work(async ct=>{
                    if(options.Fixture) {Write("Demo • No saved change to restore.");return;}
                    bool receipt=false;
                    await worker(verify?"verify-recovery":"restore",null,n=>{ Write(n.Text); receipt|=n.RecoveryVerified; },ct);
                    if(verify && receipt && !ct.IsCancellationRequested && engine is IAsyncDisposable stale)
                    {
                        boostWatch.Stop();
                        await stale.DisposeAsync();
                        engine=makeEngine(CurrentBoostRequest,ApprovedUploadPlan,LiveFramePlan);
                        unverified.Clear();
                        ClearResults();
                        await RefreshStatus();
                    }
                });
            },true);
            restore.IsEnabled=installed;
            controls.Children.Add(FlowActions(restore));
        }
        else if(tab=="traffic")
        {
            var list=new ComboBox{MinHeight=34,MaxDropDownHeight=245,HorizontalContentAlignment=HorizontalAlignment.Stretch}.Named("Background uploader");
            var cap=Entry("Upload limit in Mbps",suggestedMbps??"4",115);
            var slider=new Slider{Minimum=.256,Maximum=1000,Value=double.TryParse(cap.Text,out var start)?start:4,TickFrequency=.5,IsSnapToTickEnabled=false}.Named("Upload cap in Mbps");
            slider.ValueChanged+=(_,_)=>{if(!cap.IsKeyboardFocused) cap.Text=slider.Value.ToString("0.###");};
            cap.TextChanged+=(_,_)=>{if(cap.IsKeyboardFocused && double.TryParse(cap.Text,out var entered) && entered is >=.256 and <=1000) slider.Value=entered;};
            var details=Txt("Select a background uploader. Game and Windows executables are excluded from trials.",14,"Soft");
            var run=Btn("Test temporary cap",()=>
            {
                if(list.SelectedItem is not ComboBoxItem {Tag:TrafficProcess {Path:not null,StartedUtcTicks:long started} app}) {Write("Select an eligible uploader first.");return;}
                if(!decimal.TryParse(cap.Text,NumberStyles.AllowDecimalPoint,CultureInfo.CurrentCulture,out decimal mbps) || mbps is <.256m or >1000m)
                {Write("Enter 0.256–1000 Mbps.");return;}
                if(!Confirm($"Compare original, capped and restored upload for {app.Path} at {mbps} Mbps. Keep its upload steady. Other instances of this app may be affected."))return;
                Work(async ct=>{
                    if(options.Fixture)
                    {
                        foreach(string line in new[]{"Demo • Original  12 Mbps  ·  p95 82 ms","Demo • Trial cap "+mbps+" Mbps","Demo • Original restored. Example only."})
                        {await Task.Delay(400,ct);Write(line);}return;
                    }
                    await worker("qos",new QosRequest(app.Pid,started,(ulong)(mbps*1_000_000),address,game,false),n=>Write(n.Text),ct);
                });
            },true);
            run.IsEnabled=installed;
            var scan=Btn("Sample apps for 6 seconds",()=>
            {
                if(!Confirm("Collect local TCP and UDP process names and traffic rates with Windows event tracing for six seconds?"))return;
                Work(async ct=>{
                    list.Items.Clear();
                    var observed=new Dictionary<int,TrafficProcess>();
                    Write("Collecting upload and download activity…");
                    if(options.Fixture)
                        observed[1]=new(1,"Cloud sync","Demo uploader",1,.5,12,0,0,0,0,[]);
                    else
                    {
                        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        bool collecting=false;
                        await worker("trace",null,n=>{
                            if(!collecting && !n.Done && !n.Error)
                            {
                                collecting=true;
                                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                            }
                            if(n.Error)Write(n.Text);
                            if(n.Traffic is not {} traffic)return;
                            if(traffic.EventsLost>0)Write("Windows dropped some events. Rates may be incomplete.");
                            foreach(var item in traffic.Processes)observed[item.Pid]=item;
                        },timeout.Token);
                    }
                    foreach(var app in observed.Values.OrderByDescending(x=>x.UploadMbps).Take(60))
                    {
                        bool selectable=app.StartedUtcTicks!=null && app.Path!=null && (options.Fixture ||
                            (app.Pid>4 && !Protection.DefaultGames.Contains(app.Name,StringComparer.OrdinalIgnoreCase)
                            && !string.Equals(Path.GetFileNameWithoutExtension(game),app.Name,StringComparison.OrdinalIgnoreCase)
                            && !app.Path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\",StringComparison.OrdinalIgnoreCase)));
                        list.Items.Add(new ComboBoxItem {Content=$"{app.Name}   ·   {app.Pid}   ↑ {app.UploadMbps:0.00}   ↓ {app.DownloadMbps:0.00} Mbps", Tag=app,IsEnabled=selectable});
                    }
                    list.SelectedItem=list.Items.OfType<ComboBoxItem>().FirstOrDefault(x=>x.IsEnabled);
                    Write($"{list.Items.Count} processes observed. The trial rechecks identity and traffic before applying a cap.");
                });
            });
            list.SelectionChanged+=(_,_)=>details.Text=(list.SelectedItem as ComboBoxItem)?.Tag is TrafficProcess p ? p.Path??p.Name : "No eligible selection.";
            controls.Children.Add(Stack(Txt("Limit one background app’s outbound traffic for a controlled test. The cap is removed automatically."),
                FlowActions(scan),list.Space(top:12),details.Space(top:8),Txt("Upload limit  ·  Mbps").Space(top:18),slider.Space(top:7),
                FlowActions(cap,run)));
        }
        else BuildDriver(controls,window,installed,address,game,tab=="frames",Write,Confirm,Work);
        window.ShowDialog();
    }

    private void BuildDriver(StackPanel controls,Window window,bool installed,string address,string? game,bool framesOnly,
        Action<string> write,Func<string,bool> confirm,Action<Func<CancellationToken,Task>> work)
    {
        var workload=Entry("Offline workload PID",boostPid.Text,115);
        var csv=Entry("Live capture file",boostCsv.Text,290);
        var browse=Btn("Choose CSV",()=>{
            if(options.Fixture){csv.Text="Demo.csv";return;}
            var pick=new OpenFileDialog{Filter="PresentMon CSV|*.csv"};
            if(pick.ShowDialog(window)==true)csv.Text=pick.FileName;
        });
        var command=Btn("Copy capture command",()=>{
            if(options.Fixture){write("Demo • Select an offline workload PID and your installed PresentMon console.");return;}
            if(!int.TryParse(workload.Text,out int pid)||pid<1){write("Enter the PID of your offline workload first.");return;}
            var pick=new OpenFileDialog{Title="Select your trusted PresentMon console",Filter="Console|*.exe"};
            if(pick.ShowDialog(window)!=true)return;
            try
            {
                string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),$"LowerPING-{Guid.NewGuid():N}.csv");
                string cmd=FrameInput.CaptureCommand(pick.FileName,new(path,pid));
                Clipboard.SetText(cmd);csv.Text=path;
                write("Copied. Review and run in PowerShell, then keep the workload and capture running.\n"+cmd);
            }
            catch(Exception ex){write(ex.Message);}
        });
        var framesPanel=Stack(H2("Frame timing"),Txt("Use a representative offline workload. PID 0 detects one process from an existing CSV.",14,"Soft"),
            FlowActions(workload,command),FlowActions(csv,browse,Btn("Use for Boost",()=>{boostCsv.Text=csv.Text;boostPid.Text=workload.Text;write("Copied to Games → Boost setup.");})));
        if(framesOnly){controls.Children.Add(framesPanel);return;}
        var list=new ComboBox{MinHeight=34,MaxDropDownHeight=240}.Named("Eligible driver trials");
        var hypothesis=Txt("",14,"Soft");
        var endpoint=Entry("Optional HTTPS upload endpoint",boostEndpoint.Text,285);
        var budget=Entry("Per-phase MiB",boostBudget.Text,90);
        var loaded=new CheckBox{Content="Include controlled upload"} .Named("Include controlled upload");
        loaded.SetResourceReference(ForegroundProperty,"Ink");
        Guid id=Guid.Empty;
        var goal=TuningGoal;
        loaded.Click+=(_,_)=>list.Items.Clear();
        list.SelectionChanged+=(_,_)=>hypothesis.Text=((list.SelectedItem as ComboBoxItem)?.Tag as Candidate)?.Hypothesis??"";
        var inspect=Btn("Read active adapter",()=>work(async ct=>{
            list.Items.Clear();
            Candidate[] candidates;
            if(options.Fixture) candidates=[new("*EEE","Energy Efficient Ethernet","1","0","Demo Ethernet • Compare idle wake delay with power saving disabled.")];
            else
            {
                var path=Network.Path(IPAddress.Parse(address))??throw new IOException("No active route.");
                id=path.Adapter.Id;
                var state=await WindowsSettings.InspectAsync(id,ct);
                candidates=CandidatePlanner.Plan(state,goal,loaded.IsChecked==true);
            }
            foreach(var c in candidates)list.Items.Add(new ComboBoxItem{Content=$"{c.Label}   {c.Before} → {c.After}",Tag=c});
            if(list.Items.Count>0)list.SelectedIndex=0;
            write(candidates.Length>0?$"{candidates.Length} available trials.":goal is Profile.Balanced or Profile.WiFiStability?
                "This profile excludes driver changes. Choose a competitive goal under Settings to inspect eligible trials.":"No approved candidates for this adapter and workload. Compare Wi-Fi placement or test upload delay instead.");
        }));
        void RunDriver(bool batch)
        {
            if((list.SelectedItem as ComboBoxItem)?.Tag is not Candidate choice){write("Read the adapter and select an eligible trial first.");return;}
            LoadPlan? load=null;
            if(loaded.IsChecked==true)
            {
                if(!Uri.TryCreate(endpoint.Text.Trim(),UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo!=""||uri.Query!=""||uri.Fragment!=""||
                    !int.TryParse(budget.Text,out int mib)||mib is <16 or >8192){write("Enter a plain HTTPS upload endpoint and 16–8192 MiB.");return;}
                load=new(null,uri,mib);
            }
            bool timing=!string.IsNullOrWhiteSpace(csv.Text);
            if(batch && (!timing || load==null)){write("A batch needs a live frame capture and controlled upload.");return;}
            if(!int.TryParse(workload.Text,out int pid)||pid<0){write("Supply a valid workload PID or 0.");return;}
            Candidate[] requests=batch ? list.Items.OfType<ComboBoxItem>().Select(x=>(Candidate)x.Tag).Prepend(choice).DistinctBy(c=>c.Keyword).Take(3).ToArray() : [choice];
            string change=string.Join("\n",requests.Select(x=>$"{x.Label}   {x.Before} → {x.After}"));
            string cost=load==null?"":$"\nUpload to {load.Upload} • up to {requests.Length*(batch?8:4)*load.BudgetMiB} MiB including warm-up, plus protocol overhead.";
            if(!confirm($"{change}\nThis can restart the adapter several times. Close live games first.{cost}\n"+
                (load!=null && timing?"A verified winner will be kept automatically until you restore it from History.":"Screening only. The original will be restored.")))return;
            work(async ct=>{
                if(options.Fixture){write("Demo • Baseline → candidate → baseline → candidate. No clear improvement. Original restored.");return;}
                var file=csv.Text;
                var capture=timing ? await Task.Run(()=>FrameInput.Resolve(file,pid,ct),ct):null;
                foreach(var c in requests)
                {
                    ct.ThrowIfCancellationRequested();
                    if(Network.Path(IPAddress.Parse(address))?.Adapter.Id!=id)throw new IOException("Route changed. Inspect the adapter again.");
                    bool next=false;
                    await worker("experiment",new NicRequest(id,c.Keyword,c.Before,c.After,address,goal,load,capture,game,batch),notice=>{
                        write(notice.Text);
                        if(notice.Experiment is not {} result)return;
                        string Summary(TrialRun run)=>$"{run.Idle.Name}  idle p95 {Reading.Ms(run.Idle.Remote.P95)}  loaded p95 {Reading.Ms(run.Loaded?.Remote.P95)}";
                        write(string.Join("\n",result.A.Concat(result.B).OrderBy(x=>x.Idle.Start).Select(Summary)));
                        write($"{result.Setting}  ·  {result.Decision.Outcome}  ·  {result.Recovery}");
                        next=!result.RecoveryPending && !result.Retained && result.Decision.Outcome is Outcome.Inconclusive or Outcome.Regressed;
                    },ct);
                    if(!next)break;
                }
                list.Items.Clear();
            });
        }
        var one=Btn("Test selected",()=>RunDriver(false),true);
        var many=Btn("Test up to three",()=>RunDriver(true));
        one.IsEnabled=many.IsEnabled=installed;
        controls.Children.Add(Stack(Txt($"Goal • {goal}    ·    Adjust in Settings",14,"Soft"),FlowActions(inspect,loaded),
            list.Space(top:12),hypothesis.Space(top:5),Txt("HTTPS upload endpoint   /   MiB per phase",13,"Soft").Space(top:12),
            FlowActions(endpoint,budget),Rule().Space(top:15,bottom:15),framesPanel,FlowActions(one,many)));
    }
}
