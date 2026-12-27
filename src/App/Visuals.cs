using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace LowerPING.App;

internal static class Palette
{
    public static Brush ColorOf(string key) => (Brush)Application.Current.Resources[key];

    public static void Set(string theme)
    {
        bool light = theme == "Light";
        if (theme == "Follow Windows")
        {
            try { light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 1; }
            catch (UnauthorizedAccessException) { light = true; }
        }
        var resources = Application.Current.Resources;
        bool contrast = SystemParameters.HighContrast;
        var ink = SystemColors.WindowTextBrush;
        var bg = SystemColors.WindowBrush;
        var selected = SystemColors.HighlightBrush;
        var on = SystemColors.HighlightTextBrush;

        void Token(string name, string dark, string day, Brush hc)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + (light ? day : dark)));
            brush.Freeze();
            resources[name] = contrast ? hc : brush;
        }
        Token("Asphalt","0b1626","edf4f8",bg);
        Token("Rail","081120","e2ecf3",bg);
        Token("Raise","17283f","f4f9fc",bg);
        Token("Glass","101d31","ffffff",bg);
        Token("Rule","22364f","cfdde7",ink);
        Token("Edge","5d7896","64798c",ink);
        Token("Ink","eef6fb","0d2236",ink);
        Token("Soft","a5b8ca","47607a",ink);
        Token("Accent","5fe3d0","00756d",selected);
        Token("OnAccent","04231f","ffffff",on);
        Token("Sel","1b3049","d8e8f0",selected);
        Token("SelectedInk","eef6fb","0d2236",on);
        Token("SelectedIcon","5fe3d0","00756d",on);
        Token("Yellow","ffc272","b56a00",ink);
        Token("Dist","6fb4ff","1f6fc4",ink);
        Token("Net","3a93ef","1f7ad6",ink);
        Token("Router","d9783a","c4601a",ink);
        Token("Sky","1a4a63","bfe9ee",bg);
        Token("Mid","12304a","dcf0f6",bg);
        Token("Tint","1c3b49","dbefef",bg);
        Token("Frame","101d31","ffffff",ink);
        resources["HeroFrame"]=contrast ? ink : Brushes.Transparent;
        Color C(string key) => ((SolidColorBrush)ColorOf(key)).Color;
        resources["Hero"] = new RadialGradientBrush
        {
            Center = new(.78, 0), GradientOrigin = new(.78, 0), RadiusX = 1.2, RadiusY = 1.3,
            GradientStops = [new(C("Sky"),0), new(C("Mid"),light ? .38 : .34), new(C("Glass"),light ? .76 : .72)]
        };
        resources["Flag"] = new LinearGradientBrush(C("Tint"), C("Glass"), 90);
    }
}

internal static class Art
{
    // The reference's two-path icons use a 24-unit view box. Spaces separate SVG arc flags for WPF.
    private static readonly Dictionary<string, (Geometry Fill, Geometry Stroke)> Icons = new()
    {
        ["home"] = Icon("M4 11l8-7 8 7v9H4z","M4 11l8-7 8 7v9h-5v-6H9v6H4z"),
        ["bolt"] = Icon("M13 2L5 14h6l-1 8 9-12h-6z"),
        ["replay"] = Icon("M3 12a9 9 0 1 0 18 0 9 9 0 1 0 -18 0","M4 8a9 9 0 1 1 -1 5M4 3v5h5M12 8v4l3 2"),
        ["route"] = Icon("M7 6a3 3 0 1 0 -6 0a3 3 0 1 0 6 0M23 18a3 3 0 1 0 -6 0a3 3 0 1 0 6 0","M7 6a3 3 0 1 0 -6 0a3 3 0 1 0 6 0H17a3 3 0 0 1 0 6H7a3 3 0 0 0 0 6H17a3 3 0 1 0 6 0a3 3 0 1 0 -6 0"),
        ["test"] = Icon("M2 17a10 10 0 1 1 20 0z","M2 17a10 10 0 1 1 20 0M1 20h22M12 17l5-8"),
        ["game"] = Icon("M8 5h8q4 0 5 5l2 7q0 5-5 2l-3-3H9l-3 3q-5 3-5-2l2-7q1-5 5-5z","M8 5h8q4 0 5 5l2 7q0 5-5 2l-3-3H9l-3 3q-5 3-5-2l2-7q1-5 5-5zM5 11h5M7.5 8.5v5M15 12h.4M18 9.5h.4"),
        ["history"] = Icon("M5 3h14v18H5z","M5 3h14v18H5zM9 8h6M9 12h6M9 16h3"),
        ["gear"] = Icon("M8 12a4 4 0 1 0 8 0 4 4 0 1 0 -8 0","M4 7h9M17 7h3M4 17h3M11 17h9M13 7a2 2 0 1 0 4 0 2 2 0 1 0 -4 0M7 17a2 2 0 1 0 4 0 2 2 0 1 0 -4 0"),
        ["lane"] = Icon("M9 3h6l2 18H7z","M5 3L2 21M19 3l3 18M12 4v3M12 10v4M12 17v4"),
        ["scan"] = Icon("M12 12L5 5a10 10 0 0 1 14 0z","M5 5a10 10 0 0 0 0 14M19 5a10 10 0 0 1 0 14M8 8a5.5 5.5 0 0 0 0 8M16 8a5.5 5.5 0 0 1 0 8M12 12h.01M3 3l18 18"),
        ["pc"] = Icon("M3 4h18v12H3z","M3 4h18v12H3zM8 20h8M12 16v4"),
        ["router"] = Icon("M3 13h18v7H3z","M3 13h18v7H3zM7 16.5h.01M11 16.5h.01M17 13V5M13.5 7a5 5 0 0 1 7 0"),
        ["server"] = Icon("M4 3h16v8H4z","M4 3h16v8H4zM4 13h16v8H4zM8 7h.01M8 17h.01M12 7h4M12 17h4")
    };

    private static (Geometry, Geometry) Icon(string fill, string? stroke = null)
        => (Geometry.Parse(fill), Geometry.Parse(stroke ?? fill));
    public static Pen Line(Brush b, double width) => new(b, width)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    public static void Draw(DrawingContext dc, string name, Brush brush, double x, double y, double size)
    {
        dc.PushTransform(new TranslateTransform(x - size/2, y - size/2));
        if (name == "mark")
        {
            dc.DrawGeometry(null, Line(brush,5), Geometry.Parse("M5 12h13c7 0 5 11 12 11h11"));
            dc.DrawLine(Line(Palette.ColorOf("Dist"),5),new(5,34),new(14,34));
            dc.DrawEllipse(brush,null,new(41,23),5,5);
        }
        else
        {
            dc.PushTransform(new ScaleTransform(size/24, size/24));
            var icon = Icons[name];
            dc.PushOpacity(.26);
            dc.DrawGeometry(brush, null, icon.Fill);
            dc.Pop();
            dc.DrawGeometry(null, Line(brush,1.7),icon.Stroke);
            dc.Pop();
        }
        dc.Pop();
    }

    public static void Label(Visual owner, DrawingContext dc, string text, double x, double y,
        string color = "Ink", double size = 13, bool bold = false, bool digits = false)
    {
        var face = new Typeface(new FontFamily(digits ? "Bahnschrift, Segoe UI" : "Segoe UI Variable Text, Segoe UI"),
            FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            face, size, Palette.ColorOf(color), VisualTreeHelper.GetDpi(owner).PixelsPerDip);
        dc.DrawText(ft, new(x-ft.Width/2,y-ft.Height/2));
    }
}

internal sealed class Glyph : Control
{
    private readonly string name;
    public Glyph(string name, double size, string? color = null)
    {
        this.name = name;
        Width = Height = size;
        Focusable = false;
        IsTabStop = false;
        if (color != null) SetResourceReference(ForegroundProperty,color);
    }
    protected override void OnRender(DrawingContext dc) => Art.Draw(dc,name,Foreground, Width/2,Height/2,Width);
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty) InvalidateVisual();
    }
}

internal class Diagram : FrameworkElement
{
    protected override AutomationPeer OnCreateAutomationPeer() => new DiagramPeer(this);
    private sealed class DiagramPeer(Diagram owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => "Diagram";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }
    protected void Describe(string text)
    {
        AutomationProperties.SetName(this,text);
        ToolTip = text;
    }
}
