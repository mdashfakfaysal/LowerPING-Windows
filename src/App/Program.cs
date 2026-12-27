using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LowerPING.App;

internal sealed record Options(bool Demo, bool Smoke, string? Shots, bool Cpu)
{
    internal bool StartTools { get; init; }
    internal bool Installed { get; init; }
    public bool Automated => Smoke || Shots!=null || Cpu;
    public bool Fixture => Demo || Shots!=null;

    public static Options Parse(string[] args)
    {
        string? folder=null;
        bool demo=false, smoke=false, cpu=false, tools=false;
        for(int i=0;i<args.Length;i++)
            switch(args[i])
            {
                case "--demo": demo=true; break;
                case "--tools": tools=true; break;
                case "--smoke": smoke=true; break;
                case "--shots" when i+1<args.Length && !args[i+1].StartsWith("--"): folder=Path.GetFullPath(args[++i]); break;
                case "--cpu": cpu=true; break;
                default: throw new ArgumentException("Expected --demo, --smoke, --shots <folder> or --demo --cpu.");
            }
        if(cpu && !demo) throw new ArgumentException("--cpu needs --demo");
        return new(demo,smoke,folder,cpu) { StartTools=tools };
    }
}

public delegate ITweakEngine CreateEngine(Func<BoostRequest> current, Func<LoadPlan?> upload, Func<FramePlan?> frames);
public delegate Task RunWorker(string command, object? payload, Action<Notice> update, CancellationToken ct);

public static class BetaHost
{
    [STAThread]
    public static int Run(string[] args, bool installed, CreateEngine create, RunWorker launch)
    {
        try
        {
            var options=Options.Parse(args) with { Installed=installed };
            var app=new Application();
            app.Resources.MergedDictionaries.Add(new(){Source=new Uri("/LowerPING.App;component/Styles.xaml",UriKind.Relative)});
            Palette.Set("Dark");
            app.DispatcherUnhandledException+=(_,e)=>
            {
                Console.Error.WriteLine(e.Exception);
                e.Handled=true;
                app.Shutdown(1);
            };
            return app.Run(new MainWindow(options,create,launch));
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

internal sealed partial class MainWindow
{
    private async Task Verify()
    {
        if (options.Shots is { } folder) Directory.CreateDirectory(folder);
        foreach(int palette in options.Shots!=null || options.Smoke ? new[]{0,1} : Array.Empty<int>())
        {
            themeChoices[palette].IsChecked=true;
            for (int i=0;i<Names.Length;i++)
            {
                Navigate(i);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Require(pages[i].IsVisible && pages[i].ActualWidth>0 && (!options.Fixture || demoBadge.IsVisible), Names[i]);
                if (options.Shots!=null) Capture(Path.Combine(options.Shots,$"{Names[i]}-{theme}.png"));
                Console.WriteLine($"PASS {Names[i]} {theme}");
            }
        }
        if (options.Smoke)
        {
            CheckReadings();
            CheckLabs();
            Require(BudgetEstimate(20,true)>345 && BudgetEstimate(20,false)<110,"per-kind budget forecast");
            Require(!options.Demo || options.Fixture,"demo label");
            if (!options.Fixture)
            {
                Require(engine is TweakEngine,"live engine binding");
                if(!options.Installed) Require(!CanTestWifi && tweaks.All(t=>!t.Switch.IsEnabled),"portable changes blocked");
            }
            if (options.Demo)
            {
                Require(engine is SimulatedTweakEngine,"demo isolation");
                themeChoices[0].IsChecked=true;
                OpenToolkit();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Require(toolkitRows.Count==14,"full toolkit");
                scroll.UpdateLayout();
                if(options.Shots!=null) Capture(Path.Combine(options.Shots,"All-tools.png"));
                OpenToolkit("Ethernet tuning bench");
                Require(toolkitRows.Count(t=>t.Row.Visibility==Visibility.Visible)==1,"filtered tools");
                Require(CandidatePlanner.Plan(ToolkitSampleDriver(true),Profile.Competitive,true).Length==0 &&
                    CandidatePlanner.Plan(ToolkitSampleDriver(false),Profile.Competitive,true).Length>0,"adapter capability gating");
                OpenToolkit();
                foreach(var row in toolkitRows) row.Expand(false);
                foreach(var tab in labTabs.Values) tab.IsChecked=true;
                Require(labTabs.Count==9,"all diagnostic tabs");
                OpenLab("targets");OpenLab("load");
                Console.WriteLine("PASS toolkit search, adapter gating, routes and diagnostics");
                SelectMode("Calls"); SelectMode("Whole PC"); SelectMode("Games");
                ToggleSession(); TryTweaks(Candidates()); Require(ProtectedGame && !busy,"protected session"); ToggleSession();
                Navigate(2);
                Require(!diagram.Moving,"animation outside Home");
                Jump(-1);
                Require(selectedAt!=null,"spike jump");
                Seek(-1);
                targetChoices[1].IsChecked=true;
                Require(target==1 && selectedAt==null,"change target");
                targetChoices[0].IsChecked=true;
                Navigate(0);
                animationChoices[1].IsChecked=true;
                Require(!diagram.Moving,"animation disabled");
                animationChoices[0].IsChecked=true;
                Require(diagram.Moving==CanMove,"animation policy");
                ToggleSession();
                Require(ProtectedGame && !diagram.Moving,"no animation during protected play");
                ToggleSession();
                Navigate(0);
                Require(BeginLab(()=>{}),"start diagnostic");
                Require(!diagram.Moving,"no animation during diagnostics");
                EndLab();
                Require(diagram.Moving==CanMove,"restore motion after diagnostics");
                Console.WriteLine("PASS protected play and diagnostic motion gating");
                TryTweaks(Candidates());
                CancelTest();
                await UntilReady();
                Require(Winners().Length==0 && Active().Length==0,"cancel");
                TryTweaks(Candidates());
                await UntilReady();
                Require(Winners() is [TweakKind.GameLane],"measured winners only");
                if(options.Shots!=null)
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Capture(Path.Combine(options.Shots,"Review.png"));
                }
                Keep(Winners());
                await UntilReady();
                Require(Active() is [TweakKind.GameLane],"keep");
                Restore(Active());
                await UntilReady();
                Require(Active().Length==0,"restore");
                StartBoost();
                await UntilReady();
                Require(Active() is [TweakKind.ScanBlocker],"automatic Wi-Fi winner");
                Restore(Active());
                await UntilReady();
                Require(Active().Length==0,"automatic rollback");
                Console.WriteLine("PASS replay, cancel, test, keep, restore and automatic Wi-Fi");
            }
            foreach(var size in new[]{new Size(1040,700),new Size(1920,1080),new Size(520,350)})
            {
                Width=size.Width;
                Height=size.Height;
                foreach (int i in Enumerable.Range(0,Names.Length))
                {
                    Navigate(i);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Require(scroll.ExtentWidth<=scroll.ViewportWidth+1,$"{size} {Names[i]} horizontal overflow");
                    CheckBounds(scroll);
                    if (options.Shots!=null && (size.Width==1040 || i==0))
                        Capture(Path.Combine(options.Shots,$"{Names[i]}-{size.Width}.png"));
                }
                Console.WriteLine($"PASS {size}");
            }
        }
        if (options.Cpu)
        {
            themeChoices[0].IsChecked=true;
            Navigate(0);
            foreach (int choice in new[]{1,0})
            {
                animationChoices[choice].IsChecked=true;
                await Task.Delay(3000);
                bool moving = diagram.Moving;
                string state = $"visible={IsVisible} state={WindowState} windowsAnimation={SystemParameters.ClientAreaAnimation}";
                var start=Environment.CpuUsage.TotalTime;
                var watch=Stopwatch.StartNew();
                await Task.Delay(10000);
                var used=Environment.CpuUsage.TotalTime-start;

                double pct=100*used.TotalSeconds/watch.Elapsed.TotalSeconds;
                Console.WriteLine($"Home requested={choice==0} moving={moving}->{diagram.Moving} {state} elapsed={watch.Elapsed.TotalSeconds:F2}s cpu={used.TotalMilliseconds:F1}ms cores={Environment.ProcessorCount} process={pct/Environment.ProcessorCount:F3}% one-core={pct:F2}%");
                Require(moving == (choice==0) && diagram.Moving == moving && IsVisible && WindowState!=WindowState.Minimized,
                    "Home motion was unavailable or interrupted. No comparable CPU pair.");
            }
        }
        Application.Current.Shutdown(0);
    }
    private void CheckBounds(DependencyObject parent)
    {
        for(int n=0;n<VisualTreeHelper.GetChildrenCount(parent);n++)
        {
            var child=VisualTreeHelper.GetChild(parent,n);
            if (child is UIElement { IsVisible:false }) continue;
            if (child is System.Windows.Controls.Primitives.ButtonBase button)
            {
                var offset=button.TranslatePoint(new(),scroll);
                Require(offset.X>=-1 && offset.X+button.ActualWidth<=scroll.ActualWidth+1,
                    $"{Names[page]} clipped control {System.Windows.Automation.AutomationProperties.GetName(button)} at {offset.X} width {button.ActualWidth}/{scroll.ActualWidth}");
            }
            CheckBounds(child);
        }
    }
    private static void CheckReadings()
    {
        var samples=new History();
        DateTimeOffset now=DateTimeOffset.Now;
        for (int i=0;i<905;i++)
        {
            var t=now.AddSeconds(i);
            samples.Add(new(t,new(t,3,"Ok"),new(t,i==900 ? 89 : 31,"Ok"),"route"));
        }
        var data=new Trace(samples.Window(5),5);
        Require(data.Rows.Length==301 && samples.Window(15).Length==901,"bounded history");
        Require(data.Spikes.Count==1 && data.Rows[data.Spikes[0].Peak].Remote==89,"spike peak");
        samples.Add(new(now.AddSeconds(906),null,new(now,null,"Timeout"),"new route"));
        var gap=new Trace(samples.Window(5),5);
        Require(gap.Rows.Length==1 && gap.Server.Median==null && gap.Router.Sent==0 &&
            gap.Spikes.Count==0 && samples.Peak==0,"route reset and missing replies");
        samples.Clear();
        Require(samples.Last==null && samples.Window(5).Length==0,"empty history");
        foreach(bool wifi in new[]{true,false})
        {
            var link=new History();
            for(int i=0;i<40;i++)
            {
                var t=now.AddSeconds(i);
                link.Add(new(t,new(t,i%2==0 ? 3 : 29,"Success"),new(t,i%2==0 ? 12 : 70,"Success"),"route",wifi));
            }
            var cause=link.Cause(new Trace(link.Window(5),5));
            Require(wifi ? cause.Title.Contains("Wi-Fi") && !cause.Detail.Contains("cable")
                : cause.Detail.Contains("cable"),"adapter-specific troubleshooting");
        }
        Console.WriteLine("PASS bounded history, spikes, route change, missing replies and wireless advice");
    }
    private static void Require(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private async Task UntilReady()
    {
        for(int n=0;busy && n<500;n++) await Task.Delay(25);
        Require(!busy,"Tweak engine timeout");
    }
    private void Capture(string path)
    {
        var root=(FrameworkElement)Content;
        root.UpdateLayout();
        var image=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file=File.Create(path);
        png.Save(file);
    }
}
