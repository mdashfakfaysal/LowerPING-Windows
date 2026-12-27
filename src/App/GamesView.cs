using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private static readonly string[] BoostModes=["Games","Calls","Whole PC"];
    private readonly List<RadioButton[]> boostModes=[];
    private readonly TextBlock gameSetupNote=Txt("",14,"Yellow",true), gameFocus=Txt("",14,"Soft"),
        sessionNote=Txt("",14,"Soft"), sessionLive=Txt("",17,"Ink",true,true), gameBudgetNote=Txt("",14,"Soft");
    private readonly TextBox boostExe=GameField("Application path"), boostSpeed=GameField("Measured upload in Mbps"),
        boostEndpoint=GameField("Approved HTTPS upload address"), boostBudget=GameField("Per-phase budget in MiB","256"),
        boostCsv=GameField("Live PresentMon CSV"), boostPid=GameField("Workload PID","0");
    private readonly CheckBox afterSession=new CheckBox {Content="Show a spike summary afterwards",IsChecked=true}.Named("Show a spike summary afterwards");
    private Button sessionControl=null!, setupTrial=null!;
    private FrameworkElement gameFields=null!, boostFields=null!, profileCard=null!;
    private RadioButton[] gameIntervals=[], gameThresholds=[];
    private string focusMode="Games";
    private int SessionIntervalMs=1000, sessionThreshold=20;
    private bool ProtectedGame { get; set; }
    private DateTimeOffset sessionStart,lastBurst;
    private int sessionBursts,sessionMissing,sessionCount;
    private bool ownMonitor;
    private readonly Queue<double> sessionBaseline=new();
    private readonly TextBlock[] laneTitles=[Txt("Game lane",15,"Ink",true),Txt("Game lane",15,"Ink",true)];
    private readonly Dictionary<string,(string Exe,int Interval,int Threshold,bool Alerts)> sessionProfiles=[];
    private readonly WrapPanel profileButtons=new();
    private readonly Dictionary<string,(string Mode,int Interval,int Threshold,bool Alerts,int Target)> savedGames=new(StringComparer.OrdinalIgnoreCase);

    private void SaveGameProfile()
    {
        string app=boostExe.Text.Trim();
        if (app.Length==0 || (!options.Fixture && !LocalPath.IsSafeFile(app,".exe",4L*1024*1024*1024)))
        {
            gameSetupNote.Visible(true);
            gameSetupNote.Text="Choose a local application in Boost setup to save a profile for this window.";
            return;
        }
        if (!savedGames.ContainsKey(app) && savedGames.Count>=10)
        {
            gameSetupNote.Visible(true);
            gameSetupNote.Text="Ten applications saved. Clear the list to start again.";
            return;
        }
        savedGames[app]=(focusMode,SessionIntervalMs,sessionThreshold,afterSession.IsChecked==true,target);
        gameSetupNote.Text="";
        profileButtons.Children.Clear();
        foreach(var path in savedGames.Keys)
        {
            var button=Btn(Path.GetFileName(path),()=>{
                var saved=savedGames[path];
                SelectMode(saved.Mode);
                boostExe.Text=path;
                gameIntervals[Array.IndexOf(new[]{250,500,1000},saved.Interval)].IsChecked=true;
                gameThresholds[Array.IndexOf(new[]{10,20,25,40},saved.Threshold)].IsChecked=true;
                afterSession.IsChecked=saved.Alerts;
                targetChoices[saved.Target].IsChecked=true;
                sessionNote.Text="Profile loaded. New sampling intervals apply to the next monitor run.";
                RenderActions();
            });
            button.MaxWidth=178;
            button.ToolTip=path;
            profileButtons.Children.Add(button.Space(right:8,bottom:6));
        }
    }
    private static TextBox GameField(string name,string initial="")
    {
        var field=new TextBox{Text=initial,MaxLength=2048,MinWidth=40,FontSize=14,Padding=new(9,6,9,6)}.Named(name);
        field.SetResourceReference(ForegroundProperty,"Ink");
        field.SetResourceReference(BackgroundProperty,"Asphalt");
        field.SetResourceReference(BorderBrushProperty,"Edge");
        field.SetResourceReference(TextBox.CaretBrushProperty,"Ink");
        return field;
    }

    private FrameworkElement BuildHomeModes()
    {
        var segment=Segments("Protect "+boostModes.Count,BoostModes,SelectMode,out var radios);
        boostModes.Add(radios);
        radios[Array.IndexOf(BoostModes,focusMode)].IsChecked=true;
        return segment;
    }

    private void SelectMode(string mode)
    {
        if (mode==focusMode || ProtectedGame || busy || LabRunning || Active().Length!=0) return;
        sessionProfiles[focusMode]=(boostExe.Text,SessionIntervalMs,sessionThreshold,afterSession.IsChecked==true);
        focusMode=mode;
        foreach(var group in boostModes) group[Array.IndexOf(BoostModes,mode)].IsChecked=true;
        var profile=sessionProfiles.GetValueOrDefault(mode,("",1000,20,true));
        boostExe.Text=profile.Item1;
        gameIntervals[Array.IndexOf(new[]{250,500,1000},profile.Item2)].IsChecked=true;
        gameThresholds[Array.IndexOf(new[]{10,20,25,40},profile.Item3)].IsChecked=true;
        afterSession.IsChecked=profile.Item4;
        foreach(var title in laneTitles) title.Text=mode switch { "Calls"=>"Call lane","Whole PC"=>"Clear lane",_=>"Game lane" };
        ClearResults();
        RenderActions();
    }

    private FrameworkElement BuildGames()
    {
        boostWatch.Tick+=CheckBoostWorker;
        var mode=BuildHomeModes();
        var interval=Segments("Session interval",["250 ms","500 ms","1 second"],s=>SessionIntervalMs=s switch
            { "250 ms"=>250,"500 ms"=>500,_=>1000 },out gameIntervals);
        gameIntervals[2].IsChecked=true;
        var spikes=Segments("Spike threshold",["10 ms","20 ms","25 ms","40 ms"],s=>sessionThreshold=int.Parse(s.Split(' ')[0]),out gameThresholds);
        gameThresholds[1].IsChecked=true;
        afterSession.SetResourceReference(ForegroundProperty,"Ink");
        sessionControl=Btn("Start session",ToggleSession,true);
        var sessionActions=new WrapPanel();
        sessionActions.Children.Add(sessionControl.Space(right:10,bottom:6));
        sessionActions.Children.Add(Btn("Open replay",()=>Navigate(2)).Space(right:10,bottom:6));
        sessionActions.Children.Add(Btn("Ping target",()=>Navigate(3)).Space(bottom:6));
        var watch=Stack(Txt("Check ping every",14,"Soft").Space(bottom:6),interval,
            Txt("Count a spike above the recent median by",14,"Soft").Space(top:14,bottom:6),spikes,afterSession.Space(top:14));
        gameFields=watch;
        var first=Stack(H2("Session protection"),gameFocus.Space(top:8,bottom:14),watch,sessionNote.Space(top:14),
            sessionLive.Space(top:10),sessionActions.Space(top:12));
        var second=Stack(H2("Advanced tests"),Txt("Home Boost works without setup. Only advanced upload tests need a live frame capture and an approved upload endpoint.",14,"Soft").Space(top:8));
        void Field(string label,TextBox field,string? extension=null)
        {
            second.Children.Add(Txt(label,14,"Ink",true).Space(top:14,bottom:5));
            if (extension==null) second.Children.Add(field);
            else
            {
                var choose=Btn("Browse",()=>
                {
                    if (options.Fixture) { field.Text=extension=="exe" ? "Arena.exe" : "Benchmark.csv"; return; }
                    var pick=new OpenFileDialog{Filter=extension=="exe" ? "Application|*.exe" : "PresentMon capture|*.csv",
                        CheckFileExists=true,Multiselect=false};
                    if (pick.ShowDialog(this)==true) field.Text=pick.FileName;
                }).Named("Choose "+label);
                second.Children.Add(Pair(field,choose.Space(left:8)));
            }
            field.TextChanged+=(_,_)=>{
                ClearResults();
                gameSetupNote.Text="";
                if (IsLoaded) RenderActions();
            };
        }
        if (options.Fixture)
        {
            boostExe.Text="Arena.exe";
            boostSpeed.Text="25";
            boostEndpoint.Text="https://example.invalid/upload";
            boostCsv.Text="Benchmark.csv";
        }
        Field("Game or call app to exempt from the limit",boostExe,"exe");
        Field("Measured upload speed · Mbps",boostSpeed);
        Field("Approved HTTPS upload address",boostEndpoint);
        Field("Upload budget per phase · MiB",boostBudget);
        second.Children.Add(gameBudgetNote.Space(top:6));
        second.Children.Add(Rule().Space(top:18,bottom:14));
        second.Children.Add(H2("Frame timing"));
        second.Children.Add(Txt("Use a separate offline workload. Keep its PresentMon capture running with --qpc_time and --v1_metrics. Close the selected game or call before testing.",14,"Soft").Space(top:6));
        Field("Live PresentMon CSV",boostCsv,"csv");
        Field("Workload PID · 0 detects a single process",boostPid);
        second.Children.Add(Txt("Setup values stay in this window. No capture program is installed or started.",13,"Soft").Space(top:10));
        boostFields=second;
        setupTrial=Btn("Review advanced test",()=>TryTweaks(Candidates()),true);
        var actions=new WrapPanel();
        actions.Children.Add(setupTrial.Space(right:8,bottom:5));
        actions.Children.Add(Btn("Choose tweaks",()=>Navigate(1)).Space(right:8,bottom:5));
        actions.Children.Add(Btn("Capture setup",()=>LaunchAdvanced("frames")).Space(bottom:5));
        var saveActions=new WrapPanel();
        saveActions.Children.Add(Btn("Save profile",SaveGameProfile).Space(right:8,bottom:6));
        saveActions.Children.Add(Btn("Clear list",()=> {savedGames.Clear(); profileButtons.Children.Clear();}).Space(bottom:6));
        profileCard=Box(Stack(H2("App profiles"),Txt("Save this application, focus, ping target, interval and spike settings until LowerPING closes.",14,"Soft").Space(top:8),
            saveActions.Space(top:12),profileButtons.Space(top:5)));
        var col=Stack(Box(first),profileCard.Space(top:14),Box(Stack(H2("While you play"),Txt("The session measures your router and public target. Load and tuning tests wait until the session ends. Restore remains available.",14,"Soft").Space(top:8))).Space(top:14));
        var grid=Flexible(Pair(col.Space(right:14),Box(Stack(second,actions.Space(top:14))),1));
        grid.ColumnDefinitions[0].MinWidth=0;
        return Stack(H1("Games & calls"),mode.Space(top:12),gameSetupNote.Space(top:10),grid.Space(top:12)).Space(28,10,28,40);
    }

    private void RenderGames()
    {
        if (sessionControl==null) return;
        gameSetupNote.Visible(gameSetupNote.Text.Length>0);
        sessionLive.Visible(sessionLive.Text.Length>0);
        bool locked=busy || LabRunning || ProtectedGame;
        foreach(var items in boostModes) foreach(var item in items) item.IsEnabled=!locked && Active().Length==0;
        gameFields.IsEnabled=!locked;
        boostFields.IsEnabled=profileCard.IsEnabled=!locked && Active().Length==0;
        sessionControl.IsEnabled=ProtectedGame || (!locked && unverified.Count==0 && !tweaks.Any(t=>t.State.Phase==TweakPhase.NeedsRecovery));
        sessionControl.Content=ProtectedGame ? "End session" : "Start session";
        sessionControl.Named((string)sessionControl.Content);
        setupTrial.IsEnabled=boost.IsEnabled;
        gameFocus.Text=$"{focusMode}  ·  {Targets[target]}  ·  Public target\n"+(focusMode=="Whole PC" ?
            "Monitor the PC’s public route. Clear lane still requires one exempt application." :
            "Start before opening the game or call. LowerPING never starts or hooks into it.");
        if (!ProtectedGame && sessionNote.Text.Length==0)
            sessionNote.Text=Running && !options.Fixture ? "The current monitor will continue at its existing pace. Stop measuring first to change it." :
                "Start to measure latency and lock disruptive tests.";
        gameBudgetNote.Text=int.TryParse(boostBudget.Text,out int mb) && mb is >=16 and <=8192
            ? $"Four uploads per tweak. Up to {4*mb:N0} MiB for one or {8*mb:N0} MiB for both, including warm-up."
            : "Choose between 16 and 8192 MiB per upload phase.";
    }

    private void ToggleSession()
    {
        if (busy || LabRunning) return;
        if (!ProtectedGame)
        {
            ClearResults();
            sessionStart=DateTimeOffset.Now;
            lastBurst=DateTimeOffset.MinValue;
            sessionBursts=sessionMissing=sessionCount=0;
            sessionBaseline.Clear();
            sessionLive.Text="Waiting for the next sample…";
            sessionNote.Text=$"Protected since {sessionStart:t}  ·  Disruptive tests paused";
            ProtectedGame=true;
            ownMonitor=!Running;
            if (ownMonitor) ToggleMonitoring();
            Record("Session started",$"{focusMode} · {Targets[target]}");
        }
        else
        {
            ProtectedGame=false;
            if (ownMonitor) { sampling?.Cancel(); sampling=null; }
            sessionNote.Text=$"Session ended  ·  {sessionCount} samples, {sessionMissing} without a reply";
            string summaryText=sessionCount-sessionMissing<20 ? "Too few replies to identify spikes." :
                $"{sessionBursts} spike events above baseline + {sessionThreshold} ms";
            sessionLive.Text=afterSession.IsChecked==true ? summaryText : "";
            Record("Session ended",sessionNote.Text+" · "+summaryText);
        }
        Render();
    }

    private void TrackSession(Reading sample)
    {
        if (!ProtectedGame) return;
        sessionCount++;
        if (sample.Remote is double ms)
        {
            if (sessionBaseline.Count>=20 && ms>sessionBaseline.Order().ElementAt(sessionBaseline.Count/2)+sessionThreshold)
            {
                if ((sample.At-lastBurst).TotalSeconds>5) sessionBursts++;
                lastBurst=sample.At;
            }
            sessionBaseline.Enqueue(ms);
            if (sessionBaseline.Count>60) sessionBaseline.Dequeue();
        }
        else sessionMissing++;
        sessionLive.Text=sample.Description+$"\n{sessionBursts} spikes  ·  {sessionMissing} missing replies";
    }
}
