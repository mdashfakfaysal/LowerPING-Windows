using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private sealed class RowState(TweakKind kind, string name, string icon, string description, string how, string when, string cost)
    {
        public TweakKind Kind => kind;
        public string Name => name;
        public string Description => description;
        public string[] Facts => [how,when,cost];
        public readonly TextBlock Status=Txt("",13,"Soft"), Brief=Txt("",13,"Soft",true);
        public readonly CheckBox Switch=new CheckBox{ Style=(Style)Application.Current.FindResource("Switch") }.Named(name);
        public readonly CheckBox Include=new CheckBox{ Content="Include in tests", IsChecked=true,
            VerticalAlignment=VerticalAlignment.Center }.Named("Include "+name+" in tests");
        public readonly StackPanel More=Stack();
        public Button Details=null!, Test=null!;
        public TweakStatus State=new(kind,TweakPhase.Unavailable,"Checking availability…");
        public Border Icon() => Box(new Glyph(icon,22,"SelectedIcon"),"Sel",12,9,9).Space(right:14);
    }

    private readonly RowState[] tweaks=[
        new(TweakKind.GameLane,"Game lane","lane","Holds other uploads just below your line speed.",
            "Windows traffic rules would limit other apps’ uploads on this PC.",
            "When uploads on this PC coincide with slower replies. It cannot slow other devices.",
            "Backups and other uploads may take longer."),
        new(TweakKind.ScanBlocker,"Scan blocker","scan","Pauses background Wi-Fi scans while you play.",
            "Asks Windows for Wi-Fi streaming mode while you stay connected.",
            "When short, regular spikes coincide with Wi-Fi scans. Some drivers ignore the request.",
            "Windows may take longer to find a better network.")];
    private readonly List<Grid> flexible=[];
    private readonly TextBlock overviewTitle=H2("What Boost will try"), lead=Txt("",15,"Soft"),
        resultText=Txt("",14), progressText=Txt("",14,"Soft");
    private readonly ProgressBar progress=new() { Height=6, Minimum=0 };
    private readonly StackPanel info=Stack();
    private Button boostHere=null!;
    private CancellationTokenSource? trial;
    private bool busy;
    private string message="";
    private IReadOnlyList<TweakResult> results=[];
    private readonly HashSet<TweakKind> unverified=[];
    private TweakKind[] Candidates()=>[.. tweaks.Where(t=>t.State.Phase==TweakPhase.Off && t.Include.IsChecked==true).Select(t=>t.Kind)];
    private TweakKind[] Active()=>[.. tweaks.Where(t=>t.State.Phase is TweakPhase.On or TweakPhase.NeedsRecovery ||
        unverified.Contains(t.Kind)).Select(t=>t.Kind)];
    private TweakKind[] Winners()=>results.Any(r=>!r.Restored || r.Outcome is Outcome.Cancelled or Outcome.Failed) ? [] : [.. results.Where(r=>r is {Outcome:Outcome.Improved, Restored:true, GainMs:>0} &&
        Find(r.Kind).State.Phase==TweakPhase.Off).Select(r=>r.Kind)];
    private RowState Find(TweakKind kind)=>tweaks.Single(t=>t.Kind==kind);
    private Grid Flexible(Grid grid) { flexible.Add(grid); return grid; }

    private Border BuildOverview()
    {
        var list=Stack(Flexible(Pair(overviewTitle,BuildHomeModes())));
        progress.SetResourceReference(ForegroundProperty,"Accent");
        progress.Named("Boost progress");
        AutomationProperties.SetLiveSetting(progressText,AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(resultText,AutomationLiveSetting.Polite);
        info.Children.Add(progressText);
        info.Children.Add(progress.Space(top:8,bottom:6));
        info.Children.Add(resultText);
        list.Children.Add(info.Space(top:12));
        foreach(var t in tweaks)
        {
            if (t!=tweaks[0]) list.Children.Add(Rule());
            var details=Btn("Details",()=> { Expand(t,true); Navigate(1); t.Details.Focus(); }).Named("Details of "+t.Name);
            var text=Stack(t.Kind==TweakKind.GameLane ? laneTitles[0] : Txt(t.Name,15,"Ink",true),Txt(t.Description,14,"Soft").Space(top:3));
            var row=Flexible(Pair(text,Row(t.Brief.Space(10,0,12),details)));
            var dock=new DockPanel();
            dock.Children.Add(t.Icon());
            dock.Children.Add(row);
            list.Children.Add(dock.Space(top:13,bottom:13));
        }
        var tools=new WrapPanel();
        tools.Children.Add(Btn("All 14 tools",()=>OpenToolkit(),true).Space(right:8,bottom:6));
        tools.Children.Add(Btn("Advanced tests",()=>Navigate(6)).Space(right:8,bottom:6));
        tools.Children.Add(Btn("Limit one app",()=>LaunchAdvanced("traffic")).Space(bottom:6));
        list.Children.Add(tools.Space(top:8));
        return Box(list);
    }

    private FrameworkElement BuildTweaks()
    {
        boostHere=Btn("Boost",StartBoost,true,glyph:"bolt");
        var header=Pair(Stack(H1("Tweaks"),lead.Space(top:8,right:15)),boostHere);
        var list=Stack(H2("Boost trials").Space(bottom:6));
        foreach(var t in tweaks)
        {
            if (t!=tweaks[0]) list.Children.Add(Rule());
            t.Details=Btn("Details",()=>Expand(t,t.More.Visibility!=Visibility.Visible));
            t.Test=Btn("Test it here",()=>TryTweaks([t.Kind]),true).Named("Test "+t.Name);
            t.Include.SetResourceReference(ForegroundProperty,"Ink");
            t.Include.FocusVisualStyle=(Style)Application.Current.FindResource("Focus");
            t.Include.Click+=(_,_)=> { ClearResults(); RenderActions(); };
            t.Switch.Click+=(_,_)=>
            {
                t.Switch.IsChecked=t.State.Phase==TweakPhase.On;
                if (Active().Contains(t.Kind)) Restore([t.Kind]);
                else if (Winners().Contains(t.Kind)) Keep([t.Kind]);
                else TryTweaks([t.Kind]);
            };
            var text=Stack(t.Kind==TweakKind.GameLane ? laneTitles[1] : Txt(t.Name,15,"Ink",true),Txt(t.Description,14,"Soft").Space(top:3),t.Status.Space(top:4));
            var dock=new DockPanel();
            dock.Children.Add(t.Icon());
            dock.Children.Add(Flexible(Pair(text,Row(t.Details,t.Switch.Space(left:14)).Space(12,5))));
            list.Children.Add(dock.Space(top:13,bottom:13));
            var facts=new WrapPanel();
            string[] labels=["How it works","When it helps","What it costs"];
            for (int i=0;i<3;i++) facts.Children.Add(Stack(Txt(labels[i],13.5,"Ink",true),
                Txt(t.Facts[i],14,"Soft").Space(top:4)).Space(right:18,bottom:14));
            facts.SizeChanged+=(_,_)=> {
                double available=Math.Max(180,facts.ActualWidth);
                foreach (FrameworkElement col in facts.Children)
                    col.Width=Math.Floor(available/(available>=650 ? 3 : 1))-19;
            };
            t.More.Children.Add(facts);
            t.More.Children.Add(Row(t.Test,t.Include.Space(left:18)));
            list.Children.Add(t.More.Space(54,4,0,20));
            Expand(t,false);
        }
        var setup=Btn("Advanced tests",()=>Navigate(6));
        var shortcuts=new WrapPanel();
        shortcuts.Children.Add(setup.Space(right:8,bottom:5));
        shortcuts.Children.Add(Btn("Browse 14 more tools",()=>OpenToolkit()).Space(bottom:5));
        list.Children.Add(shortcuts.Space(top:6));
        return Stack(header,Box(list).Space(top:18),BuildToolkit()).Space(28,10,28,40);
    }
    private static void Expand(RowState t,bool expand)
    {
        t.More.Visible(expand);
        t.Details.Content=expand ? "Less" : "Details";
        t.Details.Named((expand ? "Hide details of " : "Details of ")+t.Name);
        AutomationProperties.SetItemStatus(t.Details,expand ? "Expanded" : "Collapsed");
    }

    private void RenderActions()
    {
        diagram.Motion(CanMove);
        bool recovery=unverified.Count>0 || tweaks.Any(t=>t.State.Phase==TweakPhase.NeedsRecovery);
        bool active=Active().Length>0, review=results.Count>0 || message.Length>0;
        bool locked=busy || active || LabRunning || ProtectedGame || closing;
        bool available=tweaks.Any(t=>t.State.Phase==TweakPhase.Off);
        bool eligible=!locked && Winners().Length>0;
        monitor.IsEnabled=!busy && !LabRunning && !ProtectedGame;
        foreach(var choice in targetChoices) choice.IsEnabled=!locked;
        bool portable=!options.Installed && !options.Fixture;
        boost.Visible(!locked && !review);
        boost.IsEnabled=boostHere.IsEnabled=!locked;
        string action=CanTestWifi ? "Boost" : "Check link";
        foreach(var button in new[]{boost,boostHere})
        {
            if(button.Content is StackPanel row && row.Children[1] is TextBlock caption) caption.Text=action;
            button.Named(action);
        }
        undo.Visible(!busy && active);
        undo.Content=recovery ? "Retry put back" : "Turn Boost off";
        undo.Named((string)undo.Content);
        keep.Visible(eligible);
        stop.Visible(trial!=null);
        stop.IsEnabled=trial is { IsCancellationRequested:false };
        dismiss.Visible(!locked && review);
        dismiss.Content=eligible ? "Put everything back" : "Close";
        dismiss.Named((string)dismiss.Content);
        overviewTitle.Text=busy ? "Boost progress" : recovery ? "Check recovery" :
            active ? "Working for you" : review ? "What each tweak did" : portable ? "Boost · installed only" : CanTestWifi ? "Boost tests Scan blocker" : "Available checks";
        string reason=tweaks[0].State.Detail;
        lead.Text=ProtectedGame ? "Protected session. End it in Games to resume testing." : LabRunning ? "A diagnostic is in progress." : busy ? "A test is in progress. Go to Home for details." : recovery ? "Restore the original settings before trying another tweak." :
            active ? "Use the switch to put a tweak back." :
            available ? "Test each tweak first. Only a measured improvement can be kept." : reason;
        var r=history.Last;
        heading.Text=busy ? trial!=null ? "Testing your connection" : "Checking settings" : recovery ? "Restore not verified" : active ? "Your tweaks are on" :
            ProtectedGame ? "Session protected" : eligible ? "Review your result" : review ? "Test complete" : r?.Remote is double ping ?
            $"Public server ping is {Reading.Ms(ping)}" : Running ? r==null ? "Still measuring" : "No server reply yet" : "See your ping";
        summary.Text=busy ? progressText.Text : recovery ? "Review Tweaks and retry putting the changes back." :
            active ? "Turn Boost off to put your original settings back." : ProtectedGame ? "You can replay spikes. End the session in Games before testing." : eligible ?
            "Original settings are back. Choose a result within two minutes. Kept tweaks last until you close LowerPING." :
            review ? "See the test details below." : Running ?
            $"Round trip to {Targets[target]}, a public address. Ping alone can’t separate distance from a provider detour." :
            $"Start measuring to check your router and {Targets[target]}, a public address. This is not a game server.";
        hint.Text=busy || review || active || LabRunning || ProtectedGame ? "" : CanTestWifi ?
            "Experimental · Tests Wi-Fi and keeps a repeatable improvement until you close the app." : "Checks your ping and suggests a next step. No settings change.";
        hint.Visible(hint.Text.Length>0);
        progress.Visible(trial!=null);
        progressText.Visible(busy);
        resultText.Text=string.Join("\n",results.Select(x=>
            $"{Find(x.Kind).Name} · {x.Reason}"+(x.GainMs is double g ? $" Slow ping change {(-g):+0.0;-0.0;0.0} ms." : "")));
        if (message.Length>0) resultText.Text+=(results.Count>0 ? "\n" : "")+message;
        resultText.Visible(review);
        info.Visible(busy || review);
        foreach(var t in tweaks)
        {
            bool on=t.State.Phase==TweakPhase.On, restore=Active().Contains(t.Kind);
            bool test=!locked && t.State.Phase==TweakPhase.Off;
            t.Test.IsEnabled=t.Include.IsEnabled=test;
            t.Switch.IsEnabled=!busy && (restore || test);
            t.Switch.IsChecked=on;
            t.Switch.ToolTip=restore ? "Put back" : Winners().Contains(t.Kind) ? "Keep this result" :
                test ? "Test before turning on" : t.State.Detail;
            AutomationProperties.SetHelpText(t.Switch,(string)t.Switch.ToolTip);
            t.Status.Text=unverified.Contains(t.Kind) ? "Not verified. Use the switch to retry restoration." : t.State.Detail;
            var gain=results.SingleOrDefault(x=>x.Kind==t.Kind)?.GainMs ?? t.State.MeasuredGainMs;
            t.Brief.Text=restore && !on ? "Check" : gain is >0 ? $"−{gain:0.0} ms" : on ? "On" : t.State.Phase==TweakPhase.Unavailable ? "Unavailable" : t.Kind==TweakKind.GameLane && !options.Fixture ? "Lab required" : "Off";
        }
        RenderGames();
    }

    private async Task RefreshStatus()
    {
        try
        {
            var status=await Task.Run(()=>engine.StatusAsync(CancellationToken.None));
            foreach(var t in tweaks) t.State=status.Single(s=>s.Kind==t.Kind);
        }
        catch(Exception)
        {
            foreach(var t in tweaks) t.State=new(t.Kind,TweakPhase.Unavailable,"Couldn’t read tweak status. Reopen the window to retry.");
        }
    }
    private void ClearResults() { message=""; results=[]; }
    private void Dismiss()
    {
        // TryAsync has already restored and verified the original state.
        ClearResults();
        RenderActions();
        boost.Focus();
    }
    private void CancelTest()
    {
        if (trial==null) return;
        trial.Cancel();
        progressText.Text="Stopping and checking the original settings…";
        RenderActions();
    }
    private void TryTweaks(TweakKind[] kinds)=>Run(Operation.Test,kinds);
    private void Keep(TweakKind[] kinds)=>Run(Operation.Keep,kinds);
    private void Restore(TweakKind[] kinds)
    {
        if (kinds.Any(k=>unverified.Contains(k) || Find(k).State.Phase==TweakPhase.NeedsRecovery) &&
            !tweaks.Any(t=>t.State.Phase==TweakPhase.On))
            LaunchAdvanced("verify");
        else Run(Operation.Restore,kinds);
    }
    private enum Operation { Test, Keep, Restore }

    private async void Run(Operation op,TweakKind[] kinds,bool automatic=false)
    {
        if (busy || closing || kinds.Length==0) return;
        if (op!=Operation.Restore && (LabRunning || ProtectedGame)) return;
        if (op!=Operation.Restore && Active().Length>0) return;
        if (op==Operation.Keep && !kinds.All(Winners().Contains)) return;
        if (op==Operation.Test && kinds.Any(k=>Find(k).State.Phase!=TweakPhase.Off)) return;
        if (op==Operation.Test && !automatic && !ReviewBoost(kinds)) return;
        if (op==Operation.Keep && !options.Demo && MessageBox.Show(this,
            "Apply "+string.Join(" and ",kinds.Select(k=>Find(k).Name))+" until turned off or LowerPING closes?"+
            (kinds.Contains(TweakKind.GameLane) ? "\nOther uploads including NAS may slow down. App DSCP markings may reset." : "")+
            (kinds.Contains(TweakKind.ScanBlocker) ? "\nWi-Fi roaming may be slower." : "")+
            (kinds.Length>1 ? "\nThe changes were tested individually. Their combined effect is unknown." : ""),
            "Keep verified changes",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        if (op==Operation.Keep && !options.Demo && DateTimeOffset.UtcNow>=decisionDeadline)
        {
            ClearResults();
            message="The review window expired. Repeat the test.";
            RenderActions();
            return;
        }
        busy=true;
        ClearResults();
        progress.Value=0;
        progressText.Text=op switch { Operation.Test=>"Measuring how it is now",Operation.Keep=>"Keeping your choice…",_=>"Checking the original settings…" };
        using var source=new CancellationTokenSource();
        if (op==Operation.Test) trial=source;
        var report=new Progress<TweakProgress>(p=>
        {
            if (trial!=source || source.IsCancellationRequested) return;
            progress.Maximum=Math.Max(1,p.Steps);
            progress.Value=p.Step;
            progressText.Text=$"{p.Label} · Step {p.Step} of {p.Steps}" + (p.MedianMs is double m ? $" · Median {Reading.Ms(m)}" : "");
            RenderActions();
            Announce(progressText);
        });
        Navigate(0);
        if (trial!=null) stop.Focus();
        try
        {
            if (op==Operation.Test)
            {
                var request=options.Demo && !automatic ? new BoostRequest(kinds,Targets[target],null,0) : CurrentBoostRequest();
                var response=await Task.Run(()=>engine.TryAsync(request,report,source.Token));
                if (response.Any(r=>!kinds.Contains(r.Kind)) || !kinds.All(k=>response.Count(r=>r.Kind==k)==1))
                {
                    unverified.UnionWith(kinds);
                    throw new InvalidOperationException("Incomplete test results. Verify recovery.");
                }
                foreach(var r in response.Where(r=>!r.Restored)) unverified.Add(r.Kind);
                source.Token.ThrowIfCancellationRequested();
                results=response;
                decisionDeadline=DateTimeOffset.UtcNow.AddMinutes(2);
                if (automatic && !closing && Winners() is [TweakKind.ScanBlocker])
                {
                    progressText.Text="Applying the verified Wi-Fi improvement…";
                    await Task.Run(()=>engine.KeepAsync(kinds,source.Token));
                    op=Operation.Keep;
                    if (source.IsCancellationRequested || closing)
                    {
                        await Task.Run(()=>engine.RestoreAsync(kinds,CancellationToken.None));
                        op=Operation.Restore;
                        results=[];
                    }
                }
                else if (unverified.Count>0) message="Restoration needs verification.";
                else if (Winners().Length==0) message="No improvement confirmed. No change was kept.";
            }
            else if (op==Operation.Keep) await Task.Run(()=>engine.KeepAsync(kinds,CancellationToken.None));
            else
            {
                await Task.Run(()=>engine.RestoreAsync(kinds,CancellationToken.None));
                foreach(var k in kinds) unverified.Remove(k);
            }
        }
        catch(OperationCanceledException) when (source.IsCancellationRequested) { message="Stopped. No result was kept."; }
        catch(Exception ex)
        {
            message="Boost stopped. "+ex.Message;
            if (op==Operation.Restore) unverified.UnionWith(kinds);
            if (automatic) results=[];
        }
        finally
        {
            trial=null;
            approvedUpload=null;
            approvedFrames=null;
            await RefreshStatus();
            foreach(var k in kinds)
            {
                var phase=Find(k).State.Phase;
                if (phase==TweakPhase.NeedsRecovery || (op!=Operation.Keep && phase==TweakPhase.On) ||
                    (phase==TweakPhase.Unavailable && op!=Operation.Test)) unverified.Add(k);
                if (op==Operation.Keep && phase!=TweakPhase.On) message="Couldn’t verify that the change is on.";
            }
            busy=false;
            if (op==Operation.Restore && message.Length==0)
                message=unverified.Count==0 ? "Selected changes restored." : "Check recovery before testing again.";
            if (op==Operation.Keep && message.Length==0) message="Tweaks are on until restoration or app exit.";
            if (!closing && !options.Fixture && (Active().Length!=0 || Winners().Length!=0)) boostWatch.Start();
            Record("Boost · "+op,string.Join(" · ",kinds.Select(k=>Find(k).Name))+" · "+
                (results.Count==0 ? op==Operation.Test ? "Stopped" : "Status" : string.Join(" · ",results.Select(r=>r.Outcome.ToString())))+
                (unverified.Count>0 ? " · Recovery pending" : Active().Length>0 ? " · Active" : " · No active change"));
            Render();
            if (page==0)
            {
                Announce(resultText);
                new[]{keep,undo,dismiss,boost}.FirstOrDefault(b=>b.IsVisible && b.IsEnabled)?.Focus();
            }
            if (closing) Close();
        }
    }
    private static void Announce(TextBlock label)
    {
        if (label.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(label)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
