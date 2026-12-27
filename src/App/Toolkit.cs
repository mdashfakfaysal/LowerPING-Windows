using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private readonly TextBox toolkitQuery = ToolkitText("Search tools and adapter settings");
    private readonly TextBlock toolkitNote = Txt("", 14, "Yellow");
    private RadioButton[] toolkitCategories = [];
    private readonly List<(string Group, string Text, FrameworkElement Row, Action<bool> Expand)> toolkitRows = [];
    private string toolkitCategory = "Everything";

    private static TextBox ToolkitText(string label)
    {
        var input = new TextBox { FontSize=14, Padding=new(10,7,10,7), MaxLength=100 }.Named(label);
        input.SetResourceReference(ForegroundProperty,"Ink");
        input.SetResourceReference(BackgroundProperty,"Asphalt");
        input.SetResourceReference(BorderBrushProperty,"Edge");
        input.SetResourceReference(TextBox.CaretBrushProperty,"Ink");
        return input;
    }

    private void OpenToolkit(string search = "")
    {
        Navigate(1);
        toolkitCategories[0].IsChecked=true;
        toolkitQuery.Text=search;
        if(search.Length>0)
            foreach(var item in toolkitRows.Where(x=>x.Row.Visibility==Visibility.Visible)) item.Expand(true);
        toolkitQuery.SelectAll();
        toolkitQuery.Focus();
        Dispatcher.InvokeAsync(()=>
        {
            if(page!=1 || !toolkitQuery.IsVisible) return;
            scroll.UpdateLayout();
            var y=toolkitQuery.TranslatePoint(new Point(0,0),scroll).Y;
            scroll.ScrollToVerticalOffset(Math.Max(0,scroll.VerticalOffset+y-150));
        });
    }

    private static WrapPanel ToolkitButtons(params FrameworkElement[] items)
    {
        var panel=new WrapPanel();
        foreach(var item in items) panel.Children.Add(item.Space(right:8,top:8));
        return panel;
    }

    private FrameworkElement BuildToolkit()
    {
        var tools=Stack();
        var empty=Txt("No matching tools. Clear your search or choose Everything.",14,"Soft");
        var categories=Segments("Filter tools", ["Everything","Apps","Wi-Fi","Ethernet","Internet"],
            value=> { toolkitCategory=value; Filter(); }, out toolkitCategories);
        var reset=Btn("Clear",()=>OpenToolkit());
        var top=Pair(toolkitQuery.Space(right:8),reset);
        var label=Txt("Search tools and adapter settings",13,"Soft",true);
        toolkitQuery.TextChanged+=(_,_)=>Filter();
        toolkitNote.Visible(false);
        AutomationProperties.SetLiveSetting(toolkitNote,AutomationLiveSetting.Polite);

        void Filter()
        {
            var words=toolkitQuery.Text.Replace("wifi","Wi-Fi",StringComparison.OrdinalIgnoreCase).Split(' ',StringSplitOptions.RemoveEmptyEntries);
            int count=0;
            foreach(var row in toolkitRows)
            {
                bool show=(toolkitCategory=="Everything" || row.Group==toolkitCategory) &&
                    words.All(word=>row.Text.Contains(word,StringComparison.OrdinalIgnoreCase));
                row.Row.Visible(show);
                if(show) count++;
            }
            empty.Visible(count==0);
        }

        void Add(string group,string name,string status,string purpose,FrameworkElement details,string keywords="")
        {
            var heading=Stack(Txt(name,15,"Ink",true),Txt(purpose,14,"Soft").Space(top:3));
            var type=Txt(status,12.5,"Accent",true);
            Button more=null!;
            var expanded=Stack(details).Space(top:8);
            void Toggle(bool open)
            {
                expanded.Visible(open);
                more.Content=open ? "Less" : "Details";
                more.Named((open ? "Hide " : "Show ")+name);
                AutomationProperties.SetItemStatus(more,open ? "Expanded" : "Collapsed");
            }
            more=Btn("Details",()=>Toggle(expanded.Visibility!=Visibility.Visible));
            Toggle(false);
            var header=Flexible(Pair(heading,ToolkitButtons(type,more)));
            var symbol=group switch { "Apps"=>"pc","Wi-Fi"=>"router","Ethernet"=>"lane",_=>"server" };
            var line=new DockPanel();
            line.Children.Add(Box(new Glyph(symbol,21,"SelectedIcon"),"Sel",12,9,9).Space(right:14,top:3));
            line.Children.Add(header);
            var item=Stack(Rule(),line.Space(top:11),expanded).Space(bottom:14);
            tools.Children.Add(item);
            toolkitRows.Add((group,$"{group} {name} {purpose} {status} {keywords}",item,Toggle));
        }

        FrameworkElement Guide(string text, params FrameworkElement[] actions) =>
            Box(Stack(Txt(text,14),ToolkitButtons(actions)),"Sel",12,15,12);
        Button Settings(string label,string area)=>Btn(label,()=>ToolkitOpenSettings(area));
        Button Advanced(string label,string tab)=>Btn(label,()=>ToolkitAdvanced(tab));

        Add("Apps","Limit a background upload","App trial","Find a busy uploader and test a temporary outbound limit.",ToolkitCap(),"cap ETW traffic processes QoS");
        Add("Apps","Download brake","Guided","Reduce Windows delivery traffic while you play.",
            Guide("Open Delivery Optimization → Advanced options. Note the original limits. If available, lower the background download limit. For a launcher, pause downloads in the launcher itself. Compare the same workload in Replay, then restore your limits.",
                Settings("Delivery Optimization","delivery-optimization"),Btn("Open Replay",()=>Navigate(2))),"store quiet background traffic");
        Add("Apps","Stop update sharing","Guided","Review peer uploads without disabling security updates.",
            Guide("In Delivery Optimization, check “Allow downloads from other PCs”. If enabled, note your selection and turn it off for a comparison. Updates can still download from Microsoft. For OneDrive, use the tray menu to pause sync temporarily.",
                Settings("Delivery Optimization","delivery-optimization"),Advanced("Check app traffic","traffic")),"Windows Update uploads sync");
        Add("Internet","Faster route","No relay","Measure the direct path before considering a relay.",
            Guide("No relay service is connected. LowerPING cannot reroute your packets. Compare direct targets at the same time of day. A missing hop alone cannot identify congestion.",
                Btn("Inspect routes",()=>Navigate(4))),"internet detour trace");
        Add("Internet","Closer server","Guided","Compare servers and select a region in the game itself.",
            Guide("Use a published endpoint from your game when available. Public ping targets are references. LowerPING does not restrict matchmaking through firewall rules.",
                Btn("Compare targets",()=>Navigate(4))),"games region");
        Add("Wi-Fi","Better Wi-Fi network","Compare","Compare saved networks or test USB placement in three short runs.",ToolkitCompare(false),"compare saved networks band placement access point");
        Add("Wi-Fi","Signal and roaming","Read only","Review channel overlap, signal, link rates and roaming events.",ToolkitChannel(),"radio channels cochannel router");
        Add("Wi-Fi","Radio always awake","Guided","Check Windows power options and USB power saving.",
            Guide("If Windows exposes Wireless Adapter Settings in Advanced Power Options, note the original mode before comparing Maximum Performance while plugged in. This can use more power. Restore the original mode after the comparison. A supported selective-suspend trial may also appear in Driver fields.",
                Settings("Power and battery","powersleep"),Btn("Driver fields",()=>OpenToolkit("Driver fields"))),"selective suspend sleep battery");
        Add("Wi-Fi","Wi-Fi priority tag","Router required","Check whether your access point supports traffic prioritization.",
            Guide("Check the router's WMM or traffic priority page. A driver field named QoS alone does not establish end-to-end priority. This app does not force packet markings. Compare loaded ping before and after any manual change and restore the original if there is no clear win.",
                Btn("Open Tests",()=>Navigate(5))),"QoS WMM DSCP");
        Add("Wi-Fi","Driver fields","Inspect","Check preferred band, roaming, power and vendor restrictions.",ToolkitDriver(true),"USB selective suspend locked adaptivity QoS matrix");
        Add("Ethernet","Ethernet tuning bench","Inspect","Compare current values and eligible alternatives reported by your driver.",ToolkitDriver(false),
            "driver matrix EEE energy efficient ethernet interrupt moderation RSS queues buffers offload checksum flow control LSO RSC");
        Add("Ethernet","Cable and link check","Compare","Compare speed, duplex, errors and latency before and after a cable swap.",ToolkitCompare(true),"wired counter discards");
        Add("Internet","Router queue guide","Tests","Compare download and upload delay before tuning router queues.",
            Guide("Use a controlled test with a data budget. A rate-limited run cannot rule out congestion at higher rates.",
                Btn("Open Tests",()=>Navigate(5))),"load test SQM DNS lookup packet size MTU bufferbloat adapter counters");
        Add("Internet","Instant TCP replies","Excluded","Why LowerPING leaves TCP acknowledgments alone.",
            Guide("Changing TCP acknowledgment behavior system-wide has no proven benefit for this workload. It cannot speed up UDP replies. We leave the registry untouched. DNS changes also cannot shorten an established route.",
                Btn("Check the path",()=>Navigate(4))),"TcpAckFrequency registry gaming DNS");
        toolkitCategories[0].IsChecked=true;
        return Box(Stack(H2("All tools   ·   14"),categories.Space(top:12),label.Space(top:14),top.Space(top:5),
            toolkitNote.Space(top:8),tools.Space(top:17),empty)).Space(top:15);
    }

    private void ToolkitWarn(string text)
    {
        toolkitNote.Text=text;
        toolkitNote.Visible(true);
        toolkitNote.BringIntoView();
        Announce(toolkitNote);
    }

    private bool ToolkitBlocked()
    {
        if (options.Fixture || options.Automated) ToolkitWarn("Demo only. Windows and advanced controls stay closed.");
        else if (ProtectedGame || LabRunning || busy || Active().Length!=0)
            ToolkitWarn("End the current session, finish testing and restore active changes first.");
        else { toolkitNote.Visible(false); return false; }
        return true;
    }

    private void ToolkitAdvanced(string tab)
    {
        if (options.Fixture || !ToolkitBlocked()) LaunchAdvanced(tab);
    }

    private void ToolkitOpenSettings(string area)
    {
        if (ToolkitBlocked()) return;
        try { using var settings=Process.Start(new ProcessStartInfo("ms-settings:"+area){UseShellExecute=true}); }
        catch(Exception) { ToolkitWarn("Couldn’t open Windows Settings. Open it manually from Start."); }
    }

    private string? suggestedMbps;
    private FrameworkElement ToolkitCap()
    {
        var speed=ToolkitText("Measured upload speed in Mbps");
        var share=new Slider { Minimum=5,Maximum=95,Value=70,TickFrequency=5,IsSnapToTickEnabled=true }.Named("Share of upload for the background app");
        var output=Txt("",14,"Ink",true);
        if(options.Fixture) speed.Text="20";
        bool Calculate()
        {
            bool valid=double.TryParse(speed.Text,System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.CurrentCulture,out var rate) && rate is >0 and <=1000 &&
                rate*share.Value/100>=.256;
            output.Text=valid
                ? $"{share.Value:0}% of uplink · Enter {rate*share.Value/100:0.000} Mbps as the app cap. This is a starting point only."
                : $"{share.Value:0}% of uplink · Supply a measured rate up to 1,000 Mbps. The cap must reach 0.256 Mbps.";
            return valid;
        }
        speed.TextChanged+=(_,_)=>Calculate();
        share.ValueChanged+=(_,_)=>Calculate();
        Calculate();
        return Stack(Txt("Measured upload (Mbps)",13,"Soft"),speed.Space(top:4),share.Space(top:10),output.Space(top:5),
            Txt("Start traffic monitoring with consent. Choose a background uploader, never your game. Enter the cap in the traffic window and review the confirmation before testing.",14,"Soft").Space(top:7),
            ToolkitButtons(Btn(options.Fixture ? "Preview upload cap" : "App traffic and limits",()=>
            {
                suggestedMbps=Calculate() ? (double.Parse(speed.Text)*share.Value/100).ToString("0.000") : null;
                if(options.Fixture || !ToolkitBlocked()) LaunchAdvanced("traffic");
            }),Btn("Open Tests",()=>Navigate(5))));
    }
}
