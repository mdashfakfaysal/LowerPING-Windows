using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace LowerPING.App;

internal static class Layout
{
    public static T Space<T>(this T e, double left=0, double top=0, double right=0, double bottom=0) where T:FrameworkElement
    {
        e.Margin = new(left,top,right,bottom);
        return e;
    }
    public static T Named<T>(this T e,string name) where T:FrameworkElement
    {
        AutomationProperties.SetName(e,name);
        return e;
    }
    public static void Visible(this UIElement e,bool show) => e.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    public static TextBlock Txt(string text="", double size=14, string color="Ink", bool bold=false, bool digits=false)
    {
        var t = new TextBlock { Text=text, FontSize=size, FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping=TextWrapping.Wrap, VerticalAlignment=VerticalAlignment.Center };
        if (digits || size>=18) t.FontFamily = new FontFamily(digits ? "Bahnschrift, Segoe UI" : "Segoe UI Variable Display, Segoe UI");
        t.SetResourceReference(TextBlock.ForegroundProperty,color);
        return t;
    }
    public static TextBlock H2(string text) => Txt(text,18.5,"Ink",true);
    public static TextBlock H1(string text) => Txt(text,31,"Ink",true);
    public static StackPanel Stack(params UIElement[] elements)
    {
        var p = new StackPanel();
        foreach (var e in elements) p.Children.Add(e);
        return p;
    }
    public static StackPanel Row(params UIElement[] elements)
    {
        var p = Stack(elements);
        p.Orientation = Orientation.Horizontal;
        p.VerticalAlignment = VerticalAlignment.Center;
        return p;
    }
    public static Grid Pair(UIElement a, UIElement b, double ratio=0)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new(){ Width=new GridLength(ratio>0 ? ratio : 1,GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new(){ Width=ratio>0 ? new(1,GridUnitType.Star) : GridLength.Auto });
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        grid.Children.Add(a);
        grid.Children.Add(b);
        Grid.SetColumn(b,1);
        return grid;
    }
    public static void Reflow(Grid grid, bool narrow)
    {
        Grid.SetColumn(grid.Children[1],narrow ? 0 : 1);
        Grid.SetRow(grid.Children[1],narrow ? 1 : 0);
        Grid.SetColumnSpan(grid.Children[0],narrow ? 2 : 1);
        Grid.SetColumnSpan(grid.Children[1],narrow ? 2 : 1);
    }
    public static Border Box(UIElement child,string color="Glass",double radius=16,double x=22,double y=20)
    {
        var b = new Border { Child=child, CornerRadius=new(radius), Padding=new(x,y,x,y),
            BorderThickness=new(1), VerticalAlignment=VerticalAlignment.Top };
        b.SetResourceReference(Border.BackgroundProperty,color);
        if (color == "Glass") b.SetResourceReference(Border.BorderBrushProperty,"Frame");
        else if (color is "Flag" or "Hero") b.SetResourceReference(Border.BorderBrushProperty,"HeroFrame");
        return b;
    }
    public static Button Btn(string name, Action action, bool primary=false, bool large=false, string? glyph=null)
    {
        var b = new Button { Content=name, VerticalAlignment=VerticalAlignment.Center }.Named(name);
        if (primary) b.Style = (Style)Application.Current.FindResource("Go");
        if (large)
        {
            b.Tag="pill";
            b.FontSize=16.5;
            b.MinHeight=52;
            b.Padding=new(26,6,26,6);
        }
        if (glyph!=null) b.Content=Row(new Glyph(glyph,22).Space(right:8),new TextBlock{Text=name});
        b.Click+=(_,_)=>action();
        return b;
    }
    public static Border Segments(string group, string[] options, Action<string> choose, out RadioButton[] buttons)
    {
        buttons = options.Select(t =>
        {
            var radio = new RadioButton { Content=t, GroupName=group }.Named($"{group} · {t}");
            radio.Checked+=(_,_)=>choose(t);
            return radio;
        }).ToArray();
        var panel = new WrapPanel();
        foreach (var radio in buttons) panel.Children.Add(radio);
        var b = Box(panel,"Glass",19,1,1);
        b.SetResourceReference(Border.BorderBrushProperty,"Rule");
        b.HorizontalAlignment=HorizontalAlignment.Left;
        return b;
    }
    public static Border Rule()
    {
        var b = new Border { Height=1 };
        b.SetResourceReference(Border.BackgroundProperty,"Rule");
        return b;
    }
}
