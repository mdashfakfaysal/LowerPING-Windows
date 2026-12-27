using System.Net;
using System.Windows;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private bool CanTestWifi => (options.Installed || options.Fixture) &&
        Find(TweakKind.ScanBlocker).State.Phase == TweakPhase.Off &&
        Find(TweakKind.ScanBlocker).Include.IsChecked == true;

    private void StartBoost()
    {
        if (busy || closing || LabRunning || ProtectedGame || Active().Length != 0) return;
        if (!CanTestWifi)
        {
            if (!options.Automated) CheckConnection();
            return;
        }
        var address = Targets[target];
        if (!options.Fixture && (options.Automated || MessageBox.Show(this,
            $"LowerPING will compare ping to your router and {address} with normal Wi-Fi and with background scans paused. " +
            "This takes about five minutes. Finish calls and games first.\n\n" +
            "If slow pings improve twice, scans will stay paused until you turn Boost off or close LowerPING. " +
            "Switching access points may take longer. Otherwise your settings go back automatically.\n\n" +
            "No upload test or driver change. Windows will ask for administrator approval. Start now?",
            "Experimental Wi-Fi Boost", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)) return;
        approvedUpload = null;
        approvedFrames = null;
        string? game = string.IsNullOrWhiteSpace(boostExe.Text) ? null : boostExe.Text.Trim();
        boostRequest = new([TweakKind.ScanBlocker], address, game, 0) { AutomaticWifi = true };
        Run(Operation.Test, [TweakKind.ScanBlocker], automatic:true);
    }

    // Ethernet, portable use and opt-outs get a plain diagnostic, never an uncalibrated global cap.
    private async void CheckConnection()
    {
        using var source = new CancellationTokenSource();
        trial = source;
        busy = true;
        ClearResults();
        progress.Maximum = 1;
        progress.Value = 0;
        var address = Targets[target];
        progressText.Text = $"Checking your router and {address} for about 10 seconds…";
        Navigate(0);
        stop.Focus();
        try
        {
            var phase = await Task.Run(async () =>
            {
                var path = Network.Path(IPAddress.Parse(address)) ?? throw new InvalidOperationException("No active route. Check your connection.");
                return await Benchmark.MeasureAsync("Connection check", path, 40, 250, null, null, source.Token);
            },source.Token);
            source.Token.ThrowIfCancellationRequested();
            message = phase.Comparable ? Network.Diagnose(phase.Local, phase.Remote, phase.Wireless) :
                "The connection changed or measurements were incomplete. Try again on a steady link.";
            message += !options.Installed ? " Portable mode only checks the connection. Install LowerPING for Wi-Fi Boost." :
                phase.Wireless ? " No settings changed. Check Scan blocker under Tweaks." :
                " No settings changed. Use Tests to check upload delay or Tweaks to review supported driver options.";
        }
        catch (OperationCanceledException) { message = "Check stopped. No settings changed."; }
        catch (Exception ex) { message = "Connection check stopped. " + ex.Message; }
        finally
        {
            trial = null;
            busy = false;
            Record("Connection check", message);
            Render();
            if (closing) Close();
            else { dismiss.Focus(); Announce(resultText); }
        }
    }
}
