using System.Net;
using System.Windows;
using System.Windows.Controls;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private static DriverState ToolkitSampleDriver(bool wifi)
    {
        var adapter=new DriverAdapter(Guid.Empty,wifi ? "Demo USB Wi-Fi" : "Demo Ethernet","demo","1.0","",
            "Up",wifi ? "866 Mbps" : "1 Gbps",true,wifi ? "Wi-Fi" : "Ethernet","True");
        if (wifi)
        {
            string[] keys=["AdaptivityPara","EnableAdaptivity","HLDiffForAdaptivity","L2HForAdaptivity","LdpcCap",
                "QoS","StbcCap","Vht24g","WirelessMode"];
            return new(adapter,[..keys.Select(k=>new DriverProperty(k,k,[],[],[],null,null,null))]);
        }
        static DriverProperty Flag(string name,string label)=>new("*"+name,label,["1"],["0","1"],["Disabled","Enabled"],null,null,null);
        return new(adapter,[Flag("EEE","Energy Efficient Ethernet"),Flag("InterruptModeration","Interrupt moderation"),
            Flag("RSS","Receive side scaling"),new("*NumRssQueues","RSS queues",["4"],["2","4","8"],[],null,null,null),
            new("*ReceiveBuffers","Receive buffers",["512"],[],[],64,2048,64),new("*TransmitBuffers","Transmit buffers",["512"],[],[],64,2048,64),
            Flag("RscIPv4","Receive segment coalescing"),Flag("LsoV2IPv4","Large send offload"),Flag("FlowControl","Flow control")]);
    }

    private FrameworkElement ToolkitDriver(bool wifi)
    {
        var note=Txt("Inspect the adapter used to reach the selected target. Reading driver values does not change them.",14,"Soft");
        var output=Stack();
        var stop=Btn("Cancel",()=>{});
        stop.Visible(false);

        var trialButton=Btn("Open adapter trials",()=>ToolkitAdvanced("adapter"));
        var search=ToolkitText("Filter driver properties");
        var searchPanel=Stack(Txt("Filter by name or keyword",13,"Soft"),search.Space(top:4)).Space(top:10);
        searchPanel.Visible(false);
        RadioButton[] filters=[];
        DriverState? state=null; Profile profile=default;
        var showAll=Segments(wifi ? "Wireless fields" : "Wired fields", ["All fields","Eligible","Locked"],_=>Filter(),out filters);
        showAll.Visible(false);
        var inspect=Btn("Read driver fields",()=>_=ToolkitRun(note,stop,Inspect),true);
        void Redraw()
        {
            output.Children.Clear();
            if (state==null) return;
            var plan=CandidatePlanner.Plan(state,profile,true);
            int count=plan.Select(c=>c.Keyword).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            note.Text=$"{state.Adapter.Name} · {state.Adapter.LinkSpeed} · {state.Adapter.Status} · Driver {state.Adapter.DriverVersion}\n"+
                $"{profile} · {count} eligible fields out of {state.Properties.Length} with load evidence. "+
                (count>0 ? "Trials still require a supported installation and validation." :
                 "No changes available under this profile. Compare your connection or test a background upload.");
            foreach(var p in state.Properties.OrderByDescending(p=>plan.Any(c=>c.Keyword==p.Keyword)).ThenBy(p=>p.Label))
            {
                var candidates=plan.Where(c=>c.Keyword==p.Keyword).ToArray();
                bool eligible=candidates.Length!=0;
                if(filters[1].IsChecked==true && !eligible || filters[2].IsChecked==true && eligible) continue;
                string title=string.IsNullOrWhiteSpace(p.Label) || p.Label==p.Keyword ? p.Keyword : $"{p.Label} · {p.Keyword}";
                if(!title.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)) continue;
                string before=p.Current.Length==0 ? "Unavailable" : string.Join(", ",p.Current.Select(p.Describe));
                string next=eligible ? " → "+string.Join(" or ",candidates.Select(c=>p.Describe(c.After))) : "";
                string explanation=eligible ? candidates[0].Hypothesis :
                    !CandidatePlanner.IsAllowed(p.Keyword) ? "Read only. No verified tuning rule for this field." :
                    "Locked by the current profile, driver range or adapter state.";
                output.Children.Add(Stack(Rule(),Txt(title,14,"Ink",true).Space(top:9),
                    Txt($"Current · {before}{next}",14,eligible ? "Accent" : "Soft").Space(top:4),Txt(explanation,13,"Soft").Space(top:3)).Space(top:12));
            }
            if(output.Children.Count==0)
                output.Children.Add(Txt(state.Properties.Length==0 ? "The driver reported no advanced properties." :
                    "No properties match this filter.",14,"Soft").Space(top:9));
        }
        async Task Inspect(CancellationToken ct)
        {
            var ip=IPAddress.Parse(Targets[target]);
            state=null; output.Children.Clear();
            searchPanel.Visible(false); showAll.Visible(false);
            note.Text="Reading adapter information…";
            var data=options.Fixture || options.Automated ? ToolkitSampleDriver(wifi) :
                await Task.Run(async ()=>
                {
                    var adapter=ToolkitRoute(ip,!wifi).Adapter;
                    var read=await WindowsSettings.InspectAsync(adapter.Id,ct);
                    if(ToolkitRoute(ip,!wifi).Adapter.Id!=read.Adapter.Id)
                        throw new ToolkitException("The route changed while reading the adapter. Repeat the check.");
                    return read;
                },ct);
            ct.ThrowIfCancellationRequested();
            state=data; profile=TuningGoal;
            searchPanel.Visible(true); showAll.Visible(true);
            filters[0].IsChecked=true;
            search.Text="";
            Redraw();
        }
        void Filter()=>Redraw();
        search.TextChanged+=(_,_)=>Redraw();
        return Stack(note,ToolkitButtons(inspect,stop,trialButton,Btn("Change tuning goal",()=>Navigate(3))),
            searchPanel,showAll.Space(top:8),output);
    }
}
