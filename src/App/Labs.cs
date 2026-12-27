using System.Net;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private readonly Dictionary<string,RadioButton> labTabs=[];
    private readonly List<FrameworkElement> labInputs=[];
    private readonly List<(Border Panel,TextBlock Text)> labNotices=[];
    private CancellationTokenSource? labStop;

    private static TextBlock LabNote(string message) => Txt(message,14,"Soft").Space(top:6,bottom:8);
    private static WrapPanel LabFlow(params UIElement[] children)
    {
        var panel=new WrapPanel();
        foreach(FrameworkElement child in children) panel.Children.Add(child.Space(right:10,top:6,bottom:4));
        return panel;
    }

    private static TextBox LabField(string name,string text="",double width=145)
    {
        var field=new TextBox { Text=text, Width=width, MaxLength=2048, Padding=new(9,6,9,6), FontSize=14,
            HorizontalAlignment=HorizontalAlignment.Left }.Named(name);
        field.SetResourceReference(ForegroundProperty,"Ink");
        field.SetResourceReference(BackgroundProperty,"Raise");
        field.SetResourceReference(BorderBrushProperty,"Edge");
        field.SetResourceReference(TextBox.CaretBrushProperty,"Ink");
        return field;
    }

    private static StackPanel LabLabel(string name,FrameworkElement field) => Stack(Txt(name,13,"Soft",true).Space(bottom:5),field);

    private FrameworkElement BuildTests()=>LabPage("Tests","Check for lag under load, inspect your link or compare two setups. Each test starts only when you ask.",
        ("Quick test",LabLoad()),("Adapter",LabAdapter()),("Compare A/B",LabCompare()),("DNS",LabDns()),("Router SQM",LabSqm()));

    private FrameworkElement BuildRoutes()=>LabPage("Servers and routes","Measure direct paths. Round trips include distance, your provider’s route and how quickly each server replies.",
        ("Compare servers",LabServers()),("Trace hops",LabPath(false)),("Path MTU",LabPath(true)),("Faster route",LabRelay()));

    private FrameworkElement LabPage(string title,string intro,params (string Name,FrameworkElement View)[] tabs)
    {
        var status=Txt("",14,"Ink",true);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        var notice=Box(Pair(status.Space(right:12),Btn("Cancel",()=>labStop?.Cancel())),"Flag",14,18,12).Space(bottom:12);
        notice.Visible(false);
        labNotices.Add((notice,status));
        var content=Stack();
        var selector=Segments(title,tabs.Select(t=>t.Name).ToArray(),name=>
        {
            content.Children.Clear();
            content.Children.Add(tabs.Single(t=>t.Name==name).View);
        },out var buttons);
        for(int j=0;j<tabs.Length;j++) labTabs[tabs[j].Name]=buttons[j];
        buttons[0].IsChecked=true;
        return Stack(H1(title),LabNote(intro),selector.Space(top:8,bottom:16),notice,content).Space(28,10,28,35);
    }

    private void OpenLab(string id)
    {
        string tab=id switch
        {
            "targets"=>"Compare servers", "route"=>"Trace hops", "mtu"=>"Path MTU", "relay"=>"Faster route",
            "dns"=>"DNS", "placement" or "compare"=>"Compare A/B", "wifi" or "link" or "channels" or "cable" or "counters"=>"Adapter",
            "sqm"=>"Router SQM", _=>"Quick test"
        };
        labTabs[tab].IsChecked=true;
        Navigate(tab is "Trace hops" or "Path MTU" or "Compare servers" or "Faster route" ? 4 : 5);
    }

    private FrameworkElement LabCard(FrameworkElement controls,StackPanel output)
    {
        labInputs.Add(controls);
        return Stack(Box(controls,"Hero"),output.Space(top:14));
    }
    private static void LabShow(StackPanel output,string heading,string detail)
    {
        output.Children.Clear();
        output.Children.Add(Box(Stack(H2(heading),LabNote(detail))));
    }

    private async void LabRun(StackPanel output,string title,Func<CancellationToken,Task<string>> work)
    {
        using var stop=new CancellationTokenSource();
        if (labStop!=null) return;
        if (ProtectedGame || !BeginLab(stop.Cancel))
        {
            LabShow(output,"Test paused","End the protected session or finish the current operation first.");
            return;
        }
        labStop=stop;
        foreach(var input in labInputs) input.IsEnabled=false;
        foreach(var (panel,_) in labNotices) panel.Visible(true);
        output.Children.Clear();
        LabProgress(title+" in progress…");
        try
        {
            var summary=await work(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            Record(title,summary);
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested)
        {
            LabShow(output,"Stopped","No verdict. Partial samples have been discarded.");
            Record(title,"Stopped before completion.");
        }
        catch(Exception ex)
        {
            LabShow(output,"Couldn’t finish",ex is ArgumentException or FormatException ? ex.Message :
                "Check your connection, target and permissions. No conclusion was drawn. "+ex.GetType().Name);
        }
        finally
        {
            labStop=null;
            foreach(var input in labInputs) input.IsEnabled=true;
            foreach(var (panel,_) in labNotices) panel.Visible(false);
            EndLab();
        }
    }

    private void LabProgress(string text)
    {
        foreach(var (_,label) in labNotices) { label.Text=text; Announce(label); }
    }
    private bool LabDemo=>options.Fixture || options.Automated;
    private static NetworkPath LabResolve(IPAddress ip)=>Network.Path(ip) ?? throw new ArgumentException("No active route to this address. Reconnect and retry.");
    private static IPAddress LabAddress(string input)=>IPAddress.TryParse(input.Trim(),out var ip) && Network.IsProbeTarget(ip)
        ? ip : throw new ArgumentException("Enter an individual IPv4 or IPv6 address, not a hostname or range.");
    private static string LabMs(double? value)=>value is double ms ? $"{ms:0.0} ms" : "—";
    private static string LabStats(ProbeStatistics s)=>s.Sent==0 ? "No probes" :
        $"Median {LabMs(s.Median)}   ·   p95 {LabMs(s.P95)}   ·   p99 {LabMs(s.P99)}   ·   jitter {LabMs(s.Jitter)}   ·   {s.Unanswered}/{s.Sent} unanswered";
    private static Border LabPhase(string name,ProbeStatistics server,ProbeStatistics router,string detail)
    {
        var body=Stack(H2(name),LabNote(detail),Rule().Space(bottom:8),
            Txt("Public target",13,"Dist",true),Txt(LabStats(server),14).Space(top:4,bottom:10),
            Txt("Router",13,"Router",true),Txt(LabStats(router),14).Space(top:4));
        return Box(body).Space(bottom:12);
    }

    private static ProbeStatistics LabSample(double value)=>new(40,40,value-1,value,value+.3,value+4,value+2,value+3,.8);
}
