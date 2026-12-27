using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using static LowerPING.App.Layout;

namespace LowerPING.App;

internal sealed partial class MainWindow
{
    private readonly Plot plot = new() { Cursor=Cursors.Cross };
    private readonly Slider position = new() { Minimum=0,SmallChange=1,TickFrequency=1,
        IsSnapToTickEnabled=true, IsMoveToPointEnabled=true };
    private readonly TextBlock serverValue=Txt("",20,"Ink",true,true), localValue=Txt("",20,"Ink",true,true),
        timeValue=Txt("",20,"Ink",true,true), liveLabel=Txt("Live",12.5,"Soft");
    private readonly TextBlock headline=H1(""), detail=Txt(), stats=Txt("",14,"Soft"),
        spikeLabel=H2(""), spikeText=Txt("",14,"Soft"), chosen=Txt("",14,"Soft");
    private readonly Button live=Btn("Back to live",()=>{}), previous=Btn("Previous spike",()=>{}), next=Btn("Next spike",()=>{});
    private int minutes=5;
    private Trace trace=new([],5);
    private DateTimeOffset? selectedAt;
    private bool updating;

    private Grid BuildReplay()
    {
        var badge=Box(new Border{Width=11,Height=11},"Accent",8,0,0).Space(right:9);
        badge.VerticalAlignment=VerticalAlignment.Center;
        var flag=Box(Stack(Row(badge,Txt("Connection replay",14,"Soft",true)),headline.Space(top:14),
            detail.Space(top:14),Rule().Space(top:24,bottom:14),H2("In this window"),stats.Space(top:8)),
            "Flag",18,24,22);
        var ranges=Segments("Time window",["1 min","5 min","15 min"],s=>
        {
            minutes=int.Parse(s.Split(' ')[0]);
            selectedAt=null;
            if (page==2) RenderReplay();
        },out var radios);
        radios[1].IsChecked=true;
        live.Click+=(_,_)=>Seek(-1);
        previous.Click+=(_,_)=>Jump(-1);
        next.Click+=(_,_)=>Jump(1);
        var read=new WrapPanel();
        read.Children.Add(Stack(liveLabel,timeValue).Space(right:26,bottom:9));
        read.Children.Add(Stack(Txt("━  Public server",12.5,"Net",true),serverValue).Space(right:26,bottom:9));
        read.Children.Add(Stack(Txt("┄  Router",12.5,"Router",true),localValue).Space(right:26,bottom:9));
        read.Children.Add(live.Space(right:18,bottom:9));
        read.Children.Add(ranges);
        position.FocusVisualStyle=(Style)Application.Current.FindResource("Focus");
        position.PreviewKeyDown+=(_,e)=>
        {
            if (e.Key is Key.PageUp or Key.PageDown)
            {
                Jump(e.Key==Key.PageUp ? -1 : 1);
                e.Handled=true;
            }
        };
        position.ValueChanged+=(_,_)=> { if (!updating) Seek((int)Math.Round(position.Value)); };
        plot.Scrub+=i=> { position.Focus(); Seek(i); };
        var controls=new WrapPanel();
        controls.Children.Add(previous.Space(right:10,bottom:6));
        controls.Children.Add(next.Space(bottom:6));
        var stage=Box(Stack(read,plot.Space(top:12),position.Space(36,3,36),chosen.Space(top:9),Rule().Space(top:16,bottom:12),
            spikeLabel,spikeText.Space(top:6,bottom:10),controls),"Glass",18);
        return Pair(flag,stage,1).Space(28,10,28,24);
    }

    private void Jump(int direction)
    {
        int index=selectedAt==null ? (direction==1 ? -1 : trace.Rows.Length) : (int)position.Value;
        var peaks=trace.Spikes.Select(s=>s.Peak).ToArray();
        if (peaks.Length==0) return;
        Seek(direction==1 ? peaks.FirstOrDefault(i=>i>index,peaks[0]) :
            peaks.LastOrDefault(i=>i<index,peaks[^1]));
    }

    private void RenderReplay()
    {
        trace=new(history.Window(minutes),minutes);
        (headline.Text,detail.Text)=history.Cause(trace);
        stats.Text=trace.Rows.Length==0 ? "Waiting for measurements." :
            $"Server median  {Reading.Ms(trace.Server.Median)}\nServer peak  {Reading.Ms(trace.Server.Maximum)}\nRouter median  {Reading.Ms(trace.Router.Median)}\nServer replies  {trace.Server.Received} of {trace.Server.Sent}";
        spikeLabel.Text=trace.Server.Received<20 ? "Still measuring" :
            trace.Spikes.Count switch {0=>"No spikes detected",1=>"One server spike",_=>$"{trace.Spikes.Count} server spikes"};
        spikeText.Text=trace.Server.Received<20 ? "Collect more server replies to establish a baseline." :
            "Bands mark pings more than 20 ms above the median. Gaps mean missing readings.";
        next.IsEnabled=previous.IsEnabled=trace.Spikes.Count>0;
        int index=Array.FindIndex(trace.Rows,r=>r.At==selectedAt);
        Seek(index);
    }

    private void Seek(int index)
    {
        var rows=trace.Rows;
        bool scrub=index>=0 && index<rows.Length;
        int at=scrub ? index : rows.Length-1;
        Reading? r=at>=0 ? rows[at] : null;
        selectedAt=scrub ? r?.At : null;
        live.Visible(scrub);
        liveLabel.Text=scrub ? "At" : Running ? "Live" : "Time";
        timeValue.Text=r?.At.ToString("HH:mm:ss") ?? "—";
        serverValue.Text=r==null ? "—" : Reading.Ms(r.Remote);
        localValue.Text=r?.RouterText ?? "—";
        updating=true;
        position.IsEnabled=rows.Length>1;
        position.Maximum=Math.Max(0,rows.Length-1);
        position.Value=Math.Max(0,at);
        position.Named("Replay position. " + r?.Description + ". Arrows move between samples. Page Up and Page Down move between spikes.");
        updating=false;
        chosen.Text=r==null ? "Start measuring to see a replay." : scrub ? r.Description :
            "Drag the chart or use the arrow keys. Page Up and Page Down jump between spikes.";
        plot.Show(trace,scrub ? at : -1);
    }
}
