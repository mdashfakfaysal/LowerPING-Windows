using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private sealed record EventRow(DateTimeOffset At,string Title,string Details);
    private sealed record Saved(int Theme,int Motion,int Target,Profile Goal,bool Remember,List<EventRow> Events);
    private static readonly string LocalFile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LowerPING","window-v3.json");
    private readonly List<EventRow> events=[];
    private readonly StackPanel activityList=Stack();
    private readonly TextBlock saveNote=Txt("",13,"Soft");
    private CheckBox remember=null!;
    private RadioButton[] profiles=[];
    private Profile TuningGoal=> (Profile)Math.Max(Array.FindIndex(profiles,b=>b.IsChecked==true),0);
    private bool ready;
    private void LoadLocalState()
    {
        Saved? state=null;
        if(!options.Fixture && !options.Automated)
        {
            try
            {
                if(new FileInfo(LocalFile) is { Exists:true, Length: < 2_000_000 })
                    state=JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(LocalFile));
            }
            catch(Exception ex) when(ex is IOException or JsonException or UnauthorizedAccessException)
            { saveNote.Text="Couldn’t load saved preferences. Using defaults."; }
        }
        if(options.Fixture)
        {
            events.Add(new(DateTimeOffset.Now.AddMinutes(-6),"Demo  ·  Upload comparison","Higher delay during upload. No changes applied."));
            events.Add(new(DateTimeOffset.Now.AddMinutes(-1),"Demo  ·  Replay","Three public-server spikes. Compare another target before attributing a cause."));
        }
        if(state is { Remember:true, Events:not null }) events.AddRange(state.Events.Where(e=>e?.Title!=null && e.Details!=null).TakeLast(50));
        themeChoices[Math.Clamp(state?.Theme??0,0,2)].IsChecked=true;
        animationChoices[Math.Clamp(state?.Motion??0,0,1)].IsChecked=true;
        profiles[Math.Clamp((int)(state?.Goal??Profile.Balanced),0,profiles.Length-1)].IsChecked=true;
        remember.IsChecked=state?.Remember==true;
        target=Math.Clamp(state?.Target??0,0,Targets.Length-1);
        targetChoices[target].IsChecked=true;
        OnBoostTargetChanged();
        ready=true;
        foreach(var b in themeChoices.Concat(animationChoices).Concat(profiles).Concat(targetChoices))
            b.Checked+=(_,_)=>SaveLocalState();
        remember.Click+=(_,_)=>SaveLocalState();
    }
    private void SaveLocalState()
    {
        if (!ready || options.Fixture || options.Automated) return;
        var state=new Saved(Array.FindIndex(themeChoices,b=>b.IsChecked==true),animate?0:1,target,TuningGoal,remember.IsChecked==true,
            remember.IsChecked==true ? events : []);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LocalFile)!);
            var tmp=LocalFile+Guid.NewGuid().ToString("N")+".tmp";
            try { File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(state)); File.Move(tmp,LocalFile,true); }
            finally { if(File.Exists(tmp)) File.Delete(tmp); }
            saveNote.Text="Saved locally.";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { saveNote.Text="Couldn’t save preferences."; }
    }
    private void Record(string title,string details)
    {
        if(!Dispatcher.CheckAccess()){ Dispatcher.InvokeAsync(()=>Record(title,details));return; }
        events.Add(new(DateTimeOffset.Now,title,details.Length>3000?details[..3000]+"…":details));
        if(events.Count>50) events.RemoveAt(0);
        if(remember?.IsChecked==true) SaveLocalState();
        if(page==7) RefreshHistoryPage();
    }
    private FrameworkElement BuildPreferences()
    {
        var goals=Segments("Adapter tuning goal",["Balanced","Competitive","Extreme competitive","Wi-Fi stability","Custom"],_=>{},out profiles);
        remember=new CheckBox { Content="Remember the last 50 activities on this PC" }.Named("Remember activity history");
        remember.SetResourceReference(ForegroundProperty,"Ink");
        string edition=options.Fixture?"Demo data":options.Installed?"Installed":"Portable";
        return Stack(Box(Stack(H2("Adapter tuning goal"),goals.Space(top:10),Txt("Controls eligible driver trials. Boost uses a separate competitive safety check.",14,"Soft").Space(top:9))),
            Box(Stack(H2("Permissions"),Txt("Wi-Fi details depend on Windows location permissions. Traffic capture requests administrator consent each time.",14,"Soft").Space(top:8),
                FlowActions(Btn("See traffic by app",()=>LaunchAdvanced("traffic")),Btn("Wi-Fi details",()=>OpenLab("channels")),
                    Btn("Location settings",()=>OpenLocation())))).Space(top:14),
            Box(Stack(H2("Privacy"),Txt("No account or telemetry. Ping and load tests contact your chosen targets. Activity details can include local app or network names.",14,"Soft").Space(top:9),
                remember.Space(top:12),FlowActions(Btn("History and export",()=>Navigate(7)),Btn("Clear activity",ClearActivity)),saveNote.Space(top:7))).Space(top:14),
            Box(Stack(H2($"LowerPING   ·   {edition}   ·   0.1.3 beta 3"),
                Txt("Portable includes Replay, measurement and diagnostics. Installed adds recoverable trials with the matching service and approval. Equipment and evidence requirements still apply.",14,"Soft").Space(top:8))).Space(top:14));
    }
    private void OpenLocation()
    {
        if(options.Fixture || options.Automated){MessageBox.Show(this,"Demo mode leaves Windows settings closed.");return;}
        try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-location"){UseShellExecute=true});}
        catch(Exception ex) {MessageBox.Show(this,ex.Message);}
    }
    private FrameworkElement BuildHistoryPage()=>Stack(H1("History"),Txt("Review your tests and restore changes. Activity and the protected recovery journal are separate.",15,"Soft").Space(top:6),
        Box(Stack(H2("Recovery"),Txt("Turn off active Boost settings first. Restore saved changes one at a time, starting with any pending recovery.",14,"Soft").Space(top:7),
            FlowActions(Btn("Review Boost",()=>Navigate(0)),Btn("Check pending recovery",()=>LaunchAdvanced("verify")),Btn("Undo saved driver change",()=>LaunchAdvanced("recovery")))),"Flag").Space(top:20),
        FlowActions(Btn("Export report",ExportActivity,true),Btn("Clear activity",ClearActivity)),activityList.Space(top:14)).Space(28,10,28,38);
    private void RefreshHistoryPage()
    {
        activityList.Children.Clear();
        if(events.Count==0) activityList.Children.Add(Box(Stack(H2("No activity yet"),Txt("Completed tests and trials appear here.",14,"Soft"),FlowActions(Btn("Open tests",()=>Navigate(5))))));
        foreach(var row in events.AsEnumerable().Reverse())
            activityList.Children.Add(Box(Stack(Txt(row.At.ToLocalTime().ToString("g"),13,"Soft"),H2(row.Title).Space(top:4),Txt(row.Details,14,"Soft").Space(top:6))).Space(bottom:10));
    }
    private void ClearActivity()
    {
        if(MessageBox.Show(this,"Clear activity on this device? This leaves the recovery journal and any active changes intact.","Clear activity",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        events.Clear();SaveLocalState();RefreshHistoryPage();
    }
    private void ExportActivity()
    {
        var dialog=new SaveFileDialog{Title="Export local activity • review before sharing",FileName="LowerPING-report.json",Filter="JSON report (*.json)|*.json"};
        if(dialog.ShowDialog(this)!=true) return;
        try { File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(new { Demo=options.Fixture, Activity=events,
            Target=Targets[target],Samples=history.Window(15).Select(r=>new {r.At,r.Local,r.Remote}) },new JsonSerializerOptions{WriteIndented=true})); }
        catch(Exception ex) {MessageBox.Show(this,ex.Message);}
    }
}
