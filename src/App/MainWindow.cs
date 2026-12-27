using System.ComponentModel;
using System.Net;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow : Window
{
    private static readonly string[] Names = ["Home","Tweaks","Replay","Settings","Routes","Tests","Games","History"];
    private static readonly int[] Order=[0,1,4,2,5,6,7,3];
    private readonly RunWorker worker;
    private static readonly string[] Targets = ["1.1.1.1","8.8.8.8","9.9.9.9"];
    private ITweakEngine engine;
    private readonly CreateEngine makeEngine;
    private readonly Options options;
    private readonly History history = new();
    private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Focusable=false };
    private readonly Button[] nav = new Button[Names.Length];
    private readonly Glyph logo = new("mark",46,"Accent");
    private readonly FrameworkElement[] pages;
    private readonly TextBlock heading = H1("See your ping");
    private readonly TextBlock summary = Txt("",15);
    private readonly TextBlock hint = Txt("",13,"Soft");
    private readonly TextBlock cause = H2("");
    private readonly TextBlock evidence = Txt("",14,"Soft");
    private readonly TextBlock current = Txt("",30,"Ink",true,true);
    private readonly TextBlock pathText = Txt("",13,"Soft");
    private readonly PathDiagram diagram = new();
    private readonly Plot trend = new(true) { Height=64 };
    private readonly Button targetButton, monitor;
    private readonly Button boost, stop, keep, dismiss, undo;
    private readonly Grid heroHeader, lower, replayGrid;
    private readonly RadioButton[] themeChoices, animationChoices, targetChoices;
    private readonly TextBlock motionInfo = Txt("",13,"Soft");
    private readonly StackPanel cta;
    private readonly Border demoBadge;
    private int page, target;
    private bool animate = true, closing;
    private string theme = "Dark";
    private CancellationTokenSource? sampling;
    private bool demoPaused;
    private bool Running => sampling != null || (options.Fixture && !demoPaused);
    private bool CanMove => animate && SystemParameters.ClientAreaAnimation && IsVisible &&
        WindowState != WindowState.Minimized && page==0 && (IsActive || options.Automated) &&
        !ProtectedGame && !busy && !LabRunning && !closing;

    public MainWindow(Options options, CreateEngine create, RunWorker launch)
    {
        this.options=options;
        makeEngine=create;
        worker=options.Fixture || options.Automated ? (_,_,_,_)=>throw new InvalidOperationException("Offline mode.") : launch;
        engine=options.Fixture ? new SimulatedTweakEngine() : create(CurrentBoostRequest,ApprovedUploadPlan,LiveFramePlan);
        Title=options.Fixture ? "LowerPING · Demo data" : "LowerPING";
        Width=Math.Min(1280,SystemParameters.WorkArea.Width);
        Height=Math.Min(820,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(520,SystemParameters.WorkArea.Width);
        MinHeight=Math.Min(350,SystemParameters.WorkArea.Height);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        ShowActivated=!options.Automated;
        FontFamily=new("Segoe UI Variable Text, Segoe UI");
        FontSize=14;
        SetResourceReference(BackgroundProperty,"Asphalt");
        SetResourceReference(ForegroundProperty,"Ink");
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);

        var rail = new DockPanel { Width=92, LastChildFill=false };
        rail.SetResourceReference(BackgroundProperty,"Rail");
        logo.Space(top:14,bottom:14);
        DockPanel.SetDock(logo,Dock.Top);
        rail.Children.Add(logo);
        string[] icons = ["home","bolt","replay","gear","route","test","game","history"];
        for (int i=0; i<nav.Length; i++)
        {
            int n=Order[i];
            var button = Btn(Names[n],()=>Navigate(n)).Space(8,1,8,n==3 ? 10 : 1);
            button.Content=Stack(new Glyph(icons[n],24),new TextBlock { Text=Names[n], FontSize=12.5,
                HorizontalAlignment=HorizontalAlignment.Center }.Space(top:4));
            button.Padding=new(0,7,0,7);
            button.BorderBrush=Brushes.Transparent;
            button.ToolTip=$"{Names[n]}  Ctrl+{i+1}";
            nav[n]=button;
            DockPanel.SetDock(button,n==3 ? Dock.Bottom : Dock.Top);
            rail.Children.Add(button);
        }
        targetButton=Btn("",()=>Navigate(3)).Space(left:10);
        targetButton.Tag="pill";
        targetButton.MinHeight=36;
        targetButton.SetResourceReference(BackgroundProperty,"Glass");
        targetButton.SetResourceReference(BorderBrushProperty,"Rule");
        monitor=Btn("Start measuring",ToggleMonitoring);
        monitor.Tag="pill";
        monitor.MinHeight=36;
        monitor.Visible(!options.Fixture);
        demoBadge=Box(Txt("Demo data",13,"Yellow",true),"Glass",16,12,6).Named("Demo data");
        demoBadge.Visible(options.Fixture);
        demoBadge.VerticalAlignment=VerticalAlignment.Center;
        var bar = Pair(Row(wordmark,searchButton=Btn("Find anything    Ctrl K",OpenSearch).Space(left:24)),
            Row(demoBadge,monitor.Space(7,0,7),targetButton,adapterButton=Btn("Connection",ShowConnection).Space(left:8))).Space(24,0,24);
        bar.Height=58;
        bar.RowDefinitions[0].Height=new(1,GridUnitType.Star);

        boost=Btn("Boost",StartBoost,true,true,"bolt");
        stop=Btn("Stop",CancelTest,large:true);
        keep=Btn("Keep Boost on",()=>Keep(Winners()),true,true);
        dismiss=Btn("Put everything back",Dismiss).Space(top:8);
        undo=Btn("Turn Boost off",()=>Restore(Active()),large:true);
        hint.TextAlignment=TextAlignment.Center;
        hint.MaxWidth=212;
        cta=Stack(boost,stop,keep,dismiss,undo,hint.Space(top:8));
        cta.HorizontalAlignment=HorizontalAlignment.Center;
        cta.VerticalAlignment=VerticalAlignment.Center;
        heroHeader=Pair(Stack(heading,summary.Space(top:8)).Space(right:18),cta);
        var hero=Box(Stack(heroHeader.Space(26,22,26),diagram,pathText.Space(26,0,26,15)),"Hero",22,0,0);
        pathText.TextAlignment=TextAlignment.Center;
        var card=Box(Stack(Flexible(Pair(Row(current,Txt("right now",13,"Soft").Space(8,4)),Btn("Open replay",()=>Navigate(2)))),
            trend.Space(top:10,bottom:10),cause,evidence.Space(top:5),Txt("Last five minutes",12.5,"Soft").Space(top:12)));
        var tweaks=BuildTweaks();
        lower=Pair(BuildOverview(),card,1.55);
        var home=Stack(hero,lower.Space(top:18),BuildQuickTools().Space(top:14)).Space(28,4,28,28);
        replayGrid=BuildReplay();
        var settings=BuildSettings(out themeChoices,out animationChoices,out targetChoices);
        pages=[home,tweaks,replayGrid,settings,BuildRoutes(),BuildTests(),BuildGames(),BuildHistoryPage()];
        var main=new DockPanel();
        DockPanel.SetDock(bar,Dock.Top);
        main.Children.Add(bar);
        main.Children.Add(scroll);
        var shell=new DockPanel();
        shell.SetResourceReference(Panel.BackgroundProperty,"Asphalt");
        var navScroll=new ScrollViewer { Content=rail, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Focusable=false };
        navScroll.SetResourceReference(BackgroundProperty,"Rail");
        shell.Children.Add(navScroll);
        shell.Children.Add(main);
        Content=shell;
        LoadLocalState();
        Navigate(0);
        SizeChanged+=(_,_)=>LayoutPages();
        StateChanged+=(_,_)=>UpdateMotion();
        Activated+=(_,_)=>UpdateMotion();
        Deactivated+=(_,_)=>UpdateMotion();
        IsVisibleChanged+=(_,_)=>UpdateMotion();
        SystemParameters.StaticPropertyChanged+=WindowsChanged;
        SourceInitialized+=(_,_)=> ((HwndSource)PresentationSource.FromVisual(this)).AddHook(ThemeMessage);
        Closed+=(_,_)=> { SystemParameters.StaticPropertyChanged-=WindowsChanged; sampling?.Cancel(); diagram.Motion(false); };
        Closing+=OnClosing;
        ContentRendered+=Start;
    }

    private async void Start(object? sender,EventArgs args)
    {
        ContentRendered-=Start;
        try
        {
            RefreshAdapter();
            await RefreshStatus();
            if (options.Fixture) Seed();
            Render();
            if (options.Automated) await Verify();
            else
            {
                if (options.StartTools) OpenToolkit();
                if (options.Fixture) await StreamDemo();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Application.Current.Shutdown(1);
        }
    }

    private void LayoutPages()
    {
        bool narrow=ActualWidth<1000;
        logo.Visible(ActualHeight>=575);
        adapterButton.Visible(ActualWidth>=1000);
        searchButton.Visible(ActualWidth>=845);
        wordmark.Visible(ActualWidth>=645);
        targetButton.Visible(ActualWidth>=610);
        bool compact=ActualHeight<765 && !narrow;
        pages[0].Margin=new(28,4,28,compact ? 10 : 28);
        diagram.Margin=compact ? new Thickness(0,-18,0,-10) : new();
        lower.Margin=new(0,compact ? 12 : 18,0,0);
        trend.Height=compact ? 48 : 64;
        foreach (Border panel in lower.Children) panel.Padding=new(22,compact ? 12 : 20,22,compact ? 12 : 20);
        Reflow(lower,narrow);
        lower.Children[0].SetValue(MarginProperty,narrow ? new Thickness(0,0,0,18) : new Thickness(0,0,18,0));
        Reflow(heroHeader,ActualWidth<820);
        cta.Margin=ActualWidth<820 ? new(0,12,0,0) : new();
        heading.FontSize=Math.Clamp(ActualWidth*.03,30,44);
        Reflow(replayGrid,narrow);
        replayGrid.ColumnDefinitions[0].Width=new(Math.Max(310,ActualWidth*.23));
        replayGrid.Children[0].SetValue(MarginProperty,narrow ? new Thickness(0,0,0,18) : new Thickness(0,0,18,0));
        plot.Height=Math.Clamp(ActualHeight-495,195,430);
        targetButton.Content=ActualWidth<720 ? Targets[target] : $"Public target   {Targets[target]}   ⌄";
        targetButton.Named($"Ping target {Targets[target]}. Open Settings");
        foreach (var grid in flexible) Reflow(grid,ActualWidth<850);
    }

    private void Navigate(int index)
    {
        page=index;
        if (index==7) RefreshHistoryPage();
        for(int i=0;i<nav.Length;i++)
        {
            bool active=page==i;
            var button=nav[i];
            if (active) button.SetResourceReference(BackgroundProperty,"Sel");
            else button.Background=Brushes.Transparent;
            button.SetResourceReference(ForegroundProperty,active ? "SelectedInk" : "Soft");

            ((Glyph)((StackPanel)button.Content).Children[0]).SetResourceReference(ForegroundProperty,active ? "SelectedIcon" : "Soft");
            AutomationProperties.SetItemStatus(button,active ? "Current page" : "");
        }
        scroll.Content=pages[page];
        scroll.ScrollToTop();
        if (IsActive) nav[page].Focus();
        if (page!=2) selectedAt=null;
        LayoutPages();
        Render();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.K) { OpenSearch(); e.Handled=true; }
        else if (Keyboard.Modifiers==ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D8)
        {
            Navigate(Order[e.Key-Key.D1]);
            e.Handled=true;
        }
        else if (e.Key==Key.Escape && trial!=null) { CancelTest(); e.Handled=true; }
        base.OnPreviewKeyDown(e);
    }

    private FrameworkElement BuildSettings(out RadioButton[] themes,out RadioButton[] motion,out RadioButton[] targets)
    {
        var palette=Segments("Theme",["Dark","Light","Follow Windows"],t=> { theme=t; ApplyTheme(); },out themes);
        var animations=Segments("Animation",["On","Off"],t=> { animate=t=="On"; UpdateMotion(); },out motion);
        string[] labels=["Cloudflare, 1.1.1.1","Google, 8.8.8.8","Quad9, 9.9.9.9"];
        var picker=Segments("Ping target",labels,t=>ChangeTarget(Array.IndexOf(labels,t)),out targets);
        Grid Setting(string title, Border choices)
        {
            var label=Txt(title);
            label.Width=110;
            var row=Flexible(Pair(label,choices));
            row.HorizontalAlignment=HorizontalAlignment.Left;
            return row.Space(top:16);
        }
        var body=Stack(H1("Settings"),H2("Display").Space(top:24),Setting("Theme",palette),
            Setting("Animation",animations),motionInfo.Space(top:12),H2("Measuring").Space(top:28),
            Txt("Ping target").Space(top:18,bottom:7),picker,Txt("Public ping addresses, not game servers. Changing the target clears this trend and replay.",14,"Soft").Space(top:9),
            BuildPreferences().Space(top:22));
        return body.Space(28,10,28,40);
    }

    private nint ThemeMessage(nint hwnd,int msg,nint w,nint l,ref bool handled)
    {
        if (msg is 0x1a or 0x31a) Dispatcher.InvokeAsync(ApplyTheme);
        return 0;
    }
    private void WindowsChanged(object? sender,PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            Dispatcher.InvokeAsync(ApplyTheme);
    }
    private void ApplyTheme()
    {
        Palette.Set(theme);
        foreach (var view in new FrameworkElement[]{diagram,trend,plot}) view.InvalidateVisual();
        UpdateMotion();
    }
    private void UpdateMotion()
    {
        diagram.Motion(CanMove);
        motionInfo.Text=SystemParameters.ClientAreaAnimation ? "Home animation pauses in the background, during tests and in protected sessions." :
            "Animation is off in Windows.";
    }
    private void ChangeTarget(int n)
    {
        if (target==n || busy || ProtectedGame || LabRunning || Active().Length>0) return;
        bool restart=sampling!=null;
        sampling?.Cancel();
        sampling=null;
        target=n;
        OnBoostTargetChanged();
        RefreshAdapter();
        history.Clear();
        ClearResults();
        selectedAt=null;
        if (options.Fixture) Seed();
        if (restart) ToggleMonitoring();
        LayoutPages();
        Render();
    }
    private async void ToggleMonitoring()
    {
        if (options.Automated) return;
        if (options.Fixture) { demoPaused=!demoPaused; Render(); return; }
        if (sampling!=null)
        {
            sampling.Cancel();
            sampling=null;
            history.Clear();
            selectedAt=null;
            ClearResults();
            Render();
            return;
        }
        var token=sampling=new CancellationTokenSource();
        var ip=IPAddress.Parse(Targets[target]);
        Render();
        try
        {
            await Task.Run(()=>Sampling.MonitorAsync(ip,r=>Dispatcher.InvokeAsync(()=>
            {
                if (sampling==token) Add(r);
            }),token.Token,SessionIntervalMs));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { token.Dispose(); }
    }

    private int tick;
    private void Seed()
    {
        history.Clear();
        var now=DateTimeOffset.Now;
        for (tick=0;tick<=900;tick++) history.Add(Fixture.Point(now.AddSeconds(tick-900),tick));
    }
    private async Task StreamDemo()
    {
        while (!closing)
        {
            await Task.Delay(1000);
            if (!demoPaused) Add(Fixture.Point(DateTimeOffset.Now,tick++));
        }
    }
    private void Add(Reading reading)
    {
        if (history.Last?.Route!=reading.Route)
        {
            if(history.Last!=null) { ClearResults(); CancelTest(); OnBoostTargetChanged(); }
            RefreshAdapter();
            selectedAt=null;
        }
        history.Add(reading);
        TrackSession(reading);
        Render();
    }

    private void Render()
    {
        monitor.Content=Running ? "Stop measuring" : "Start measuring";
        monitor.Named((string)monitor.Content);
        if (page==2) RenderReplay();
        if (page==0)
        {
            var r=history.Last;
            current.Text=r==null ? "—" : Reading.Ms(r.Remote);
            current.FontSize=r is { Remote:null } || r?.Remote>=100 ? 23 : 30;
            var recent=new Trace(history.Window(5),5);
            (cause.Text,evidence.Text)=history.Cause(recent);
            diagram.Show(r,history.Peak);
            trend.Show(recent);
            pathText.Text=r==null ? "No readings yet. Start measuring to ping your router and the selected public address." :
                $"This PC    ·    Router  {r.RouterText}    ·    Public server  {Reading.Ms(r.Remote)}    ·    Queue delay needs a load comparison.";
        }
        RenderActions();
        if(LabRunning || ProtectedGame || Active().Length>0)
            foreach(var choice in targetChoices) choice.IsEnabled=false;
        UpdateMotion();
    }
}
