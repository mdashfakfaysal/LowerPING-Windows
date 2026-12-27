using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using static LowerPING.App.Palette;

namespace LowerPING.App;

internal sealed class Plot(bool mini = false) : Diagram
{
    private Trace trace = new([],5);
    private int selection = -1;
    private const double Left = 44, Right = 44;
    public event Action<int>? Scrub;
    private double Fraction(Reading r) => 1 - (trace.Rows[^1].At - r.At).TotalMinutes / trace.Minutes;
    public void Show(Trace data, int index = -1)
    {
        trace = data;
        selection = index;
        var text = data.Rows.Length == 0 ? "Start measuring to see the trend." :
            $"Server median {Reading.Ms(data.Server.Median)}, peak {Reading.Ms(data.Server.Maximum)}. " +
            $"Router median {Reading.Ms(data.Router.Median)}. {data.Spikes.Count} server spikes. " +
            data.Rows[index < 0 ? data.Rows.Length-1 : index].Description;
        Describe($"{data.Minutes}-minute ping trend. " + text);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (mini) return;
        CaptureMouse();
        Seek(e);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Seek(e); }
    private void Seek(MouseEventArgs e)
    {
        if (trace.Rows.Length < 1) return;
        double fraction = (e.GetPosition(this).X-Left)/Math.Max(1,ActualWidth-Left-Right);
        Scrub?.Invoke(Enumerable.Range(0,trace.Rows.Length).MinBy(i => Math.Abs(Fraction(trace.Rows[i])-fraction)));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double l = mini ? 1 : Left, top = mini ? 4 : 30, b = ActualHeight-(mini ? 3 : 36);
        double width = ActualWidth-l-(mini ? 1 : Right);
        if (width<20) return;
        dc.DrawRectangle(Brushes.Transparent,null,new(RenderSize));
        var rows = trace.Rows;
        if (rows.Length == 0 || (trace.Server.Received == 0 && (mini || trace.Router.Received == 0)))
        {
            Art.Label(this,dc,rows.Length==0 ? "Waiting for measurements" : "No replies to plot",
                ActualWidth/2,ActualHeight/2,"Soft");
            return;
        }
        double max = Math.Max(trace.Server.Maximum ?? 0,mini ? 0 : trace.Router.Maximum ?? 0);
        double step = Math.Max(1, Math.Ceiling(max/100)*20);
        double ceiling = Math.Max(step,Math.Ceiling(max/step)*step);
        double X(int i) => l + Fraction(rows[i])*width;
        double Y(double v) => b-v/ceiling*(b-top);
        if (!mini)
        {
            Art.Label(this,dc,"ms",l-22,12,"Soft");
            for (double v=0; v<=ceiling; v+=step)
            {
                dc.DrawLine(new(ColorOf("Rule"),1),new(l,Y(v)),new(l+width,Y(v)));
                Art.Label(this,dc,v.ToString("0"),l-22,Y(v),"Soft",12);
            }
            int ticks = width < 420 ? 2 : 5;
            for (int i=0; i<=ticks; i++)
            {
                var instant = rows[^1].At.AddMinutes(-trace.Minutes*(1-i/(double)ticks));
                Art.Label(this,dc,instant.ToString(trace.Minutes==1 ? "HH:mm:ss" : "HH:mm"),
                    l+width*i/ticks,b+21,"Soft",12);
            }
        }
        double prev = -40;
        for (int i=0; i<trace.Spikes.Count; i++)
        {
            var s = trace.Spikes[i];
            double x=X(s.Start), run=Math.Max(mini ? 3 : 6,X(s.End)-x);
            dc.PushOpacity(mini ? .24 : .14);
            dc.DrawRoundedRectangle(ColorOf("Yellow"),null,new(x-1,top,run,b-top),2,2);
            dc.Pop();
            double center = X(s.Peak);
            if (mini || center-prev<28) continue;
            prev = center;
            dc.DrawRoundedRectangle(ColorOf("Yellow"),null,new(center-12,3,24,19),3,3);
            Art.Label(this,dc,(i+1).ToString(),center,12,"Glass",12,true);
        }
        void Series(bool router)
        {
            var stroke = ColorOf(router ? "Router" : "Net");
            var pen = Art.Line(stroke,2);
            if (router && SystemParameters.HighContrast) pen.DashStyle = DashStyles.Dash;
            var line = new StreamGeometry();
            using (var path = line.Open())
            {
                bool gap = true;
                for (int i=0; i<rows.Length; i++)
                {
                    if ((router ? rows[i].Local : rows[i].Remote) is not double value) { gap = true; continue; }
                    Point p = new(X(i),Y(value));
                    if (gap || rows[i].At-rows[i-1].At > TimeSpan.FromSeconds(2.5))
                    {
                        path.BeginFigure(p,false,false);
                        dc.DrawEllipse(stroke,null,p,1.7,1.7);
                    }
                    else path.LineTo(p,true,true);
                    gap = false;
                }
            }
            line.Freeze();
            dc.DrawGeometry(null,pen,line);
            if (selection>=0 && (router ? rows[selection].Local : rows[selection].Remote) is double at)
                dc.DrawEllipse(stroke,new(ColorOf("Glass"),2),new(X(selection),Y(at)),5,5);
        }
        if (selection>=0) dc.DrawLine(new(ColorOf("Ink"),1.5),new(X(selection),top),new(X(selection),b));
        if (!mini) Series(true);
        Series(false);
    }
}
