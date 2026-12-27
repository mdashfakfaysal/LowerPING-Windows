using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    // Only immutable snapshots cross the engine boundary. No dispatcher access from a worker.
    private volatile BoostRequest boostRequest=new([], "1.1.1.1", null, 0);
    private volatile LoadPlan? approvedUpload;
    private volatile FramePlan? approvedFrames;
    private bool disposingEngine, engineClosed, checkingWorker;
    private DateTimeOffset decisionDeadline;
    private readonly DispatcherTimer boostWatch = new() { Interval=TimeSpan.FromSeconds(5) };

    internal BoostRequest CurrentBoostRequest()=>boostRequest;
    internal LoadPlan? ApprovedUploadPlan()=>approvedUpload;
    internal FramePlan? LiveFramePlan()=>approvedFrames;

    private async void OnBoostTargetChanged()
    {
        boostRequest=boostRequest with {Target=Targets[target]};
        if (IsLoaded && !busy && !options.Fixture)
        {
            await RefreshStatus();
            if (!closing) RenderActions();
        }
    }

    internal static int BudgetEstimate(double mbps, bool scans) =>
        (int)Math.Ceiling(mbps*1e6/8*((scans ? 126 : 36)*1.15+2)/1048576);

    private bool ReviewBoost(TweakKind[] kinds)
    {
        if (options.Demo) return true;
        if (options.Automated) return false;
        try
        {
            var lane=kinds.Contains(TweakKind.GameLane);
            var scan=kinds.Contains(TweakKind.ScanBlocker);
            string? game=boostExe.Text.Trim() is { Length:>0 } path ? path : null;
            if (lane && game==null) throw new ArgumentException("Choose the local application that should be exempt from the upload limit.");
            if (game!=null && (!LocalPath.IsSafeFile(game,".exe",4L*1024*1024*1024) ||
                game.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\",StringComparison.OrdinalIgnoreCase) ||
                game.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Choose a local application outside the Windows folder and different from LowerPING.");
            ulong uplink=0;
            if (lane)
            {
                if (!decimal.TryParse(boostSpeed.Text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.CurrentCulture,out var speed) ||
                    speed is <0.5m or >1000m) throw new ArgumentException("Enter a measured upload speed from 0.5 to 1000 Mbps.");
                uplink=(ulong)(speed*1_000_000);
            }
            if (!Uri.TryCreate(boostEndpoint.Text.Trim(),UriKind.Absolute,out var uri) || uri.Scheme!="https" ||
                uri.Query.Length>0 || uri.UserInfo.Length>0 || uri.Fragment.Length>0)
                throw new ArgumentException("Use an approved HTTPS upload address without credentials, query strings or fragments.");
            if (!int.TryParse(boostBudget.Text,out int budget) || budget is <16 or >8192)
                throw new ArgumentException("Set each upload phase to 16–8192 MiB.");
            if(double.TryParse(boostSpeed.Text,NumberStyles.AllowDecimalPoint,CultureInfo.CurrentCulture,out var rate)
                && rate is >0 and <=1000 && BudgetEstimate(rate,scan)>budget)
                if(MessageBox.Show(this,$"At {rate:0.##} Mbps, allow roughly {BudgetEstimate(rate,scan):N0} MiB per phase with warm-up. Your {budget} MiB cap may stop the test early. Keep this cap and continue to review?",
                    "Limited test budget",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return false;
            var upload=new LoadPlan(null,uri,budget);
            upload.Validate();
            if (!int.TryParse(boostPid.Text,out var pid) || pid<0 || !LocalPath.IsSafeFile(boostCsv.Text,".csv",128*1024*1024))
                throw new ArgumentException("Attach a live PresentMon CSV and enter its process ID. Use 0 to detect a single process.");
            int phases=kinds.Length*4;
            string risks=(lane ? $"• Prioritize {Path.GetFileName(game)}. Other uploads including NAS transfers may slow down. The selected app’s DSCP marking may reset. A verified PC calibration is required.\n" : "")+
                (scan ? "• Temporarily suppress Wi-Fi scans. Moving between access points may be slower.\n" : "");
            string targetIp=Targets[target];
            string description=$"Run {string.Join(" and ",kinds.Select(k=>Find(k).Name))} against {targetIp}?\n\n"+
                $"Upload generated data to {uri.AbsoluteUri}\n{phases} phases × {budget:N0} MiB = up to {phases*budget:N0} MiB including warm-up, plus protocol overhead. "+
                $"Allow about {(lane?5:0)+(scan?11:0)} minutes plus setup. This may saturate your upload. Your router and the target will receive ping probes.\n\n"+
                risks+"\nWindows will ask for administrator approval. Each change is temporary. Review the results before keeping anything. You can stop from Home.";
            if (MessageBox.Show(this,description,"Confirm one Boost test",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return false;
            approvedUpload=upload;
            approvedFrames=new(boostCsv.Text,pid);
            boostRequest=new(kinds.ToArray(),targetIp,game,uplink);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            gameSetupNote.Text=ex.Message;
            Navigate(6);
            Announce(gameSetupNote);
            return false;
        }
    }

    private async void CheckBoostWorker(object? sender,EventArgs args)
    {
        if (options.Fixture || busy || checkingWorker || closing) return;
        if (Active().Length==0 && Winners().Length==0) { boostWatch.Stop(); return; }
        checkingWorker=true;
        try
        {
            var held=Active();
            await RefreshStatus();
            if (busy || closing) return;
            if (held.Length!=0 && held.Any(k=>Find(k).State.Phase!=TweakPhase.On))
            {
                foreach (var kind in held.Where(k=>Find(k).State.Phase is TweakPhase.Unavailable or TweakPhase.NeedsRecovery))
                    unverified.Add(kind);
                message=unverified.Count==0 ? "Boost stopped. Check the current status in Tweaks." : "Restoration needs verification.";
                boostWatch.Stop();
                Record("Boost interrupted",message);
            }
            else if (held.Length==0 && results.Count!=0 && DateTimeOffset.UtcNow>=decisionDeadline)
            {
                results=[];
                message="The review window expired. Repeat the test to keep a change.";
                boostWatch.Stop();
            }
            RenderActions();
        }
        finally { checkingWorker=false; }
    }

    private async void OnClosing(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        closing=true;
        boostWatch.Stop();
        if (busy || LabRunning)
        {
            e.Cancel=true;
            CancelTest();
            if (LabRunning) CancelLab();
            return;
        }
        if (engineClosed || engine is not IAsyncDisposable disposable) return;
        e.Cancel=true;
        if (disposingEngine) return;
        disposingEngine=true;
        IsEnabled=false;
        await Task.Yield();
        try { await Task.Run(async ()=>await disposable.DisposeAsync()); }
        catch (Exception)
        {
            Record("Boost recovery","The worker could not confirm restoration on exit.");
            if (!options.Automated)
                MessageBox.Show(this,"Restoration could not be confirmed. Use History to check recovery before another trial.",
                    "Recovery pending",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally { engineClosed=true; Close(); }
    }
}
