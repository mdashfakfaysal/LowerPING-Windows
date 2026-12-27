using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;
using static LowerPING.App.Palette;

namespace LowerPING.App;

internal sealed class PathDiagram : Diagram
{
    private readonly DrawingVisual packets = new();
    private readonly ContainerVisual lane = new();
    private readonly TranslateTransform travel = new();
    private Reading? last;
    private double scale;
    private bool moving;
    private readonly DispatcherTimer frame = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    private double position, from;
    private long slideStart, flowStart;
    private void Advance(object? sender, EventArgs e)
    {
        travel.X = (Stopwatch.GetElapsedTime(flowStart).TotalSeconds * 156) % 84;
        if (last?.Remote is not double target || position==target) return;
        double remaining=Math.Max(0,1-Stopwatch.GetElapsedTime(slideStart).TotalMilliseconds/240);
        position=target+(from-target)*remaining*remaining;
        InvalidateVisual();
    }

    public PathDiagram()
    {
        Height = 212;
        frame.Tick += Advance;
        AddVisualChild(lane);
        lane.Children.Add(packets);
        packets.Transform = travel;
        Describe("No path measured. Start measuring to see router and public server pings.");
    }
    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => lane;
    public bool Moving => moving;
    public void Motion(bool enabled)
    {
        enabled &= last?.Remote != null;
        if (enabled == moving) return;
        moving = enabled;
        if (!enabled)
        {
            frame.Stop();
            position=last?.Remote ?? 0;
            travel.X=0;
        }
        else
        {
            flowStart=Stopwatch.GetTimestamp();
            frame.Start();
        }
        InvalidateVisual();
    }

    public void Show(Reading? reading, double peak)
    {
        var old = last;
        last = reading;
        double step = NiceStep(peak);
        double next = step * 6;
        double target = reading?.Remote ?? 0;
        from=position;
        slideStart=Stopwatch.GetTimestamp();
        if (!moving || old?.Remote == null || reading?.Remote == null || next != scale || Math.Abs(from-target) <= .05)
            position=target;
        scale = next;
        Describe(reading == null ? "No path measured. Start measuring to compare replies." :
            $"This PC · Router {reading.RouterText} · Public server {Reading.Ms(reading.Remote)}. Independent round trips. Distance and detour cannot be separated.");
        InvalidateVisual();
    }

    // Hold the scale as ping falls. A new session high can expand it.
    private static double NiceStep(double peak)
    {
        double unit = Math.Pow(10,Math.Floor(Math.Log10(Math.Max(1,peak)/5.5)));
        return unit * new double[] { 1,1.5,2,2.5,3,4,5,6,8,10 }.First(n => n*unit*6 >= peak);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, start = Math.Min(58,w*.14), end = w - Math.Min(76,w*.17);
        const double y = 104;
        using var stream = packets.RenderOpen();
        if (w < 210) return;
        void Text(string t,double x,double top,double font=13,bool digits=false)
            => Art.Label(this,dc,t,x,top,"Ink",font,true,digits);
        void Node(string icon,double x,string color,double size, double cy = y)
        {
            var b = ColorOf(color);
            dc.DrawRoundedRectangle(ColorOf("Glass"),new(b,2),new(x-size/2,cy-size/2,size,size),size*.32,size*.32);
            Art.Draw(dc,icon,b,x,cy,size*.58);
        }
        if (last?.Remote == null)
        {
            dc.DrawLine(new Pen(ColorOf("Edge"),3){DashStyle=DashStyles.Dash},new(start,y),new(end,y));
            Node("pc",start,"Accent",40);
            Node("server",end,"Edge",44);
            Text(last == null ? "No readings yet" : "No server reply", w/2,68,15);
            if (last?.Local != null) Text("Router  " + last.RouterText,w/2,140);
            return;
        }
        double k = (end-start)/scale;
        for (int i=0; i<=6; i+=w<450 ? 2 : 1)
        {
            double tick = start + i*(end-start)/6;
            dc.DrawLine(new(ColorOf("Edge"),1), new(tick,164),new(tick,172));
            Art.Label(this,dc,i==0 ? "0 ms" : (scale*i/6).ToString("0.##"),tick,186,"Ink",12.5,false,true);
        }
        double server = start + k*position;
        double router = start + (last.Local ?? 0)*k;
        void Band(double a, double b, string key)
        {
            if (b <= a) return;
            var brush = ColorOf(key);
            dc.PushOpacity(.2);
            dc.DrawRectangle(brush,null,new(a,y-11,b-a,22));
            dc.Pop();
            foreach (int dy in new[] {-11,11}) dc.DrawLine(new(brush,2),new(a,y+dy),new(b,y+dy));
        }
        bool split = last.Local != null && router < server;
        if (split) Band(start,router,"Accent");
        Band(split ? router : start,server,"Dist");
        if (server-start > 50)
        {
            var trail = new LinearGradientBrush(Colors.Transparent, ((SolidColorBrush)ColorOf("Ink")).Color, 0);
            // Keep the clip stationary while the packet layer moves.
            for (double d = 0; d < server-start+84; d+=84)
                stream.DrawRoundedRectangle(trail,null,new(start+d-28,y-2,28,4),2,2);
            Geometry clip = new RectangleGeometry(new(start+21,y-4,server-start-44,8));
            if (router-start>46 && Math.Abs(server-router)>44)
                clip=new CombinedGeometry(GeometryCombineMode.Exclude,clip,new RectangleGeometry(new(router-15,y-5,30,10)));
            lane.Clip=clip;
        }
        bool shortPath = server - start < 52;
        if (last.Local != null)
        {
            if (router-start>46 && Math.Abs(server-router)>44) Node("router",router,"Accent",28);
            else dc.DrawLine(new(ColorOf("Accent"),2),new(router,y-26),new(router,y-14));
        }
        if (w>=470 && !shortPath)
        {
            double left = Math.Max(76,Math.Min(router,w-290));
            Text("Router",left,43);
            Text(last.RouterText,left,62,16,true);
            double middle = Math.Clamp((server+(split ? router : start))/2,left+176,w-108);
            Text("Distance + detour",middle,43);
            Art.Label(this,dc,"Combined in server ping",middle,62,"Soft");
        }
        else Text($"Router  {last.RouterText}",w/2,shortPath ? 14 : 30);
        Node("pc",start,"Accent",40);
        Node("server",server,"Dist",44,shortPath ? 54 : y);
        Text(Reading.Ms(last.Remote),server,144,18,true);
    }
}
