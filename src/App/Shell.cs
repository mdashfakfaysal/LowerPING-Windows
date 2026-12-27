using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private readonly TextBlock wordmark=Txt("LowerPING",17,"Ink",true);
    private readonly Button searchButton,adapterButton;
    private FrameworkElement BuildQuickTools()
    {
        var actions=FlowActions(Btn("Compare Wi-Fi",()=>OpenToolkit("Better Wi-Fi network")),
            Btn("Radio always awake",()=>OpenToolkit("Radio always awake")),
            Btn("Ethernet tuning",()=>OpenToolkit("Ethernet tuning bench")),
            Btn("Download brake",()=>OpenToolkit("Download brake")),
            Btn("Faster route",()=>OpenLab("relay")),
            Btn("Router SQM",()=>OpenLab("sqm")));
        return Box(Stack(H2("More ways to troubleshoot"),actions),"Glass",16,22,16);
    }
    private Action? cancelLab;
    private bool LabRunning => cancelLab!=null;
    private void CancelLab()=>cancelLab?.Invoke();
    private bool BeginLab(Action cancel,bool recovery=false)
    {
        if (LabRunning || busy || ProtectedGame || !recovery && Active().Length!=0 || closing) return false;
        cancelLab=cancel;
        Render();
        return true;
    }
    private void EndLab()
    {
        cancelLab=null;
        Render();
        if (closing && !busy) Close();
    }

    private static WrapPanel FlowActions(params FrameworkElement[] items)
    {
        var panel=new WrapPanel();
        foreach(var item in items) panel.Children.Add(item.Space(right:9,top:8));
        return panel;
    }
    private static TextBox Entry(string label,string value="",double width=250)
    {
        var box=new TextBox { Text=value, MinHeight=34, Padding=new(9,6,9,6), MaxLength=2048,
            FontSize=14, Width=width, HorizontalAlignment=HorizontalAlignment.Left }.Named(label);
        box.SetResourceReference(ForegroundProperty,"Ink");
        box.SetResourceReference(BackgroundProperty,"Glass");
        box.SetResourceReference(BorderBrushProperty,"Edge");
        box.SetResourceReference(TextBox.CaretBrushProperty,"Accent");
        return box;
    }
    private Window PanelWindow(string title,FrameworkElement content,double width=630,double height=570)
    {
        var window=new Window { Owner=this,Title=title,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(width,SystemParameters.WorkArea.Width),Height=Math.Min(height,SystemParameters.WorkArea.Height),
            ShowInTaskbar=false,FontFamily=FontFamily,FontSize=14,MinWidth=350,MinHeight=250,
            Content=new ScrollViewer { Content=content.Space(22,20,22,22),VerticalScrollBarVisibility=ScrollBarVisibility.Auto } };
        window.SetResourceReference(BackgroundProperty,"Asphalt");
        window.SetResourceReference(ForegroundProperty,"Ink");
        window.PreviewKeyDown+=(_,e)=>{ if(e.Key==Key.Escape) { window.Close(); e.Handled=true; } };
        return window;
    }
    private async void RefreshAdapter()
    {
        int selected=target;
        string name="No route";
        try
        {
            if(options.Fixture) name="TP-Link USB Wi-Fi";
            else if (!options.Automated) name=(await Task.Run(()=>Network.Path(IPAddress.Parse(Targets[selected]))))?.Adapter.Name??name;
        }
        catch(Exception) { name="Check connection"; }
        if(target!=selected || closing) return;
        adapterButton.MaxWidth=185;
        adapterButton.ToolTip=name;
        adapterButton.Content=(name.Length>18?name[..16]+"…":name)+"   ⌄";
        adapterButton.Named("Connection • "+name);
    }
    private void ShowConnection()
    {
        var cards=Stack(H1("Network adapters"),Txt("Trials follow the Windows route to the selected target. Select a connection in Windows, then refresh.",14,"Soft").Space(top:8));
        var dialog=PanelWindow("Connections",cards);
        try
        {
            var path=options.Fixture ? null : Network.Path(IPAddress.Parse(Targets[target]));
            if(options.Fixture) cards.Children.Add(Box(Stack(H2("TP-Link USB Wi-Fi  ·  Demo"),Txt("5 GHz • 866 Mbps link"),Txt("Ethernet • disconnected"))).Space(top:14));
            else foreach(var a in Network.Discover().OrderByDescending(a=>a.Id==path?.Adapter.Id).ThenBy(a=>a.Name))
                cards.Children.Add(Box(Stack(H2(a.Name+(a.Id==path?.Adapter.Id?"   ·   Active route":"")),
                    Txt(a.Description,14,"Soft"),Txt($"{a.Type}  ·  {a.Status}  ·  {Math.Max(0,a.LinkBits)/1e6:0.#} Mbps link  ·  MTU {a.Mtu}",14).Space(top:6))).Space(top:12));
        }
        catch(Exception ex) { cards.Children.Add(Txt(ex.Message)); }
        cards.Children.Add(FlowActions(Btn("Compare networks",()=>{dialog.Close();OpenLab("wifi");},true),
            Btn("Driver settings",()=>{dialog.Close();LaunchAdvanced("adapter");}),Btn("Refresh route",()=>{dialog.Close();RefreshAdapter();OnBoostTargetChanged();})));
        dialog.ShowDialog();
    }
    private void OpenSearch()
    {
        var search=Entry("Search actions",width:double.NaN);
        search.HorizontalAlignment=HorizontalAlignment.Stretch;
        var matches=Stack();
        var dialog=PanelWindow("Find anything",Stack(H2("Find anything"),search.Space(top:14,bottom:8),matches));
        var items=Order.Select((n,i)=>(Name:Names[n]+"    ·    Ctrl "+(i+1),Run:(Action)(()=>Navigate(n)))).ToList();
        void Item(string title,Action action)=>items.Add((title,action));
        Item("Select adapter • Wi-Fi / Ethernet",ShowConnection);
        Item("Game lane / Scan blocker / Boost",()=>Navigate(1));
        foreach(var tool in new[]{"Driver fields","Ethernet tuning bench","Cable and link check","Better Wi-Fi network","Signal and roaming","Closer server"})
            Item(tool,()=>OpenToolkit(tool));
        Item("USB placement",()=>OpenToolkit("USB placement"));
        Item("Gaming, calls, Whole PC, profiles",()=>Navigate(6));
        Item("Process traffic / Upload cap",()=>LaunchAdvanced("traffic"));
        Item("NIC trial / Ethernet / Adapter optimization",()=>LaunchAdvanced("adapter"));
        Item("Frame timing / PresentMon",()=>LaunchAdvanced("frames"));
        Item("Undo / Recovery / Export",()=>Navigate(7));
        Item("Permissions / Privacy / Theme",()=>Navigate(3));
        foreach(var label in new[]{"Download brake","Faster route","Radio always awake","Wi-Fi priority tag","Instant TCP replies","Stop update sharing"})
            Item(label,()=>OpenToolkit(label));
        foreach(var (title,id) in new[]{("Quick test / Bufferbloat / Upload / Download","load"),("USB placement comparison","placement"),
            ("Wi-Fi channels","channels"),("Router SQM","sqm"),("DNS timing","dns"),("MTU","mtu"),("Interface counters","counters"),
            ("Ping targets","targets"),("Route hops","route")}) Item(title,()=>OpenLab(id));
        Action? first=null;
        void Filter()
        {
            first=null; matches.Children.Clear();
            foreach(var item in items.Where(x=>x.Name.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)))
            {
                void Pick(){dialog.Close();item.Run();}
                first??=Pick;
                matches.Children.Add(Btn(item.Name,Pick).Space(top:6));
            }
            if(first==null) matches.Children.Add(Txt("No matching tools.",14,"Soft"));
        }
        search.TextChanged+=(_,_)=>Filter();
        search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){ e.Handled=true;first?.Invoke(); }};
        dialog.Loaded+=(_,_)=>search.Focus();
        Filter();dialog.ShowDialog();
    }
}
