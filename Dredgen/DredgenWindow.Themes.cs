using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class DredgenWindow
{
    private void DrawThemePicker()
    {
        ToolboxUi.Section("DREDGEN   ·   界面主题");
        var em = ImGui.GetFontSize();
        var size = new Vector2(Math.Max(6.7f * em, ImGui.CalcTextSize(DredgenTheme.At(DredgenTheme.Crucible).Name).X + em), 4.08f * em);
        var draw = ImGui.GetWindowDrawList();
        for (var i = DredgenTheme.Den; i <= DredgenTheme.Gambit; ++i)
        {
            if (i != DredgenTheme.Den) ImGui.SameLine();
            var start = ImGui.GetCursorScreenPos();
            var end = start + size;
            var style = DredgenTheme.At(i);
            var active = preferences.Current.InterfaceTheme == i;
            if (Hit("##theme" + i, start, size) && !active)
            {
                var chosen = i;
                Save(c => c.InterfaceTheme = chosen);
            }
            var hovered = PointerOverItem();
            var hover = hovered || ImGui.IsItemFocused();
            if (hovered) ImGui.SetTooltip(style.Name + "  ·  " + style.Legend);
            var edge = DredgenTheme.Ink(style.Accent);
            draw.AddRectFilled(start, end, DredgenTheme.Ink(style.Base), .2f * em);
            Pattern(i, start + new Vector2(2), end - new Vector2(2, 1.76f * em));
            draw.AddRectFilled(new(start.X + 2, end.Y - 1.76f * em), end - new Vector2(2),
                DredgenTheme.Ink(active ? style.Pressed : hover ? style.Hover : style.Panel));
            Text(new(start.X + size.X * .5f, end.Y - .92f * em), style.Name, DredgenTheme.Ink(style.Text), center: true);
            draw.AddRect(start, end, active || hover ? edge : DredgenTheme.Ink(style.Border), .2f * em);
            if (active)
                draw.AddRectFilled(new(start.X + 2, end.Y - 3), new(end.X - 2, end.Y), edge);
        }
        ImGui.Spacing();
    }

    // All three marks are drawn in screen space. The picker and the page heading
    // use the same artwork, clipped to the measured space left by text.
    private static void Pattern(int theme, Vector2 a, Vector2 b)
    {
        var draw = ImGui.GetWindowDrawList();
        var s = DredgenTheme.At(theme);
        var w = b.X - a.X;
        var h = b.Y - a.Y;
        if (w < 1 || h < 1) return;
        var mid = new Vector2(b.X - Math.Min(w * .4f, h * 1.45f), a.Y + .5f * h);
        var ink = Surface(s.Accent, 158);
        var dim = Surface(s.Accent, 62);
        var spark = Surface(s.Highlight, 200);
        draw.PushClipRect(a, b, true);
        try
        {
            if (theme == DredgenTheme.Crucible)
            {
                // Inclined cuts into a hot rim with a three-tier central flame.
                for (var x = b.X; x > a.X - h; x -= h * .51f)
                {
                    draw.AddLine(new(x, b.Y), new(x + h * .48f, a.Y), dim, .115f * h);
                    draw.AddLine(new(x + h * .14f, b.Y), new(x + h * .62f, a.Y), dim);
                }
                draw.AddCircleFilled(mid, .46f * h, Surface(s.Base, 228), 32);
                draw.AddCircle(mid, .46f * h, ink, 32, 1.4f);
                for (var i = 0; i < 3; ++i)
                {
                    var tip = mid + new Vector2(0, h * (-.31f + i * .18f));
                    var side = h * (.28f - .046f * i);
                    var color = i == 0 ? spark : ink;
                    draw.AddLine(tip + new Vector2(-side, h * .22f), tip, color, h * .065f);
                    draw.AddLine(tip, tip + new Vector2(side, h * .22f), color, h * .065f);
                }
            }
            else if (theme == DredgenTheme.Gambit)
            {
                // Interlocking lozenges orbiting the central counter.
                for (var x = mid.X + h * 2; x > a.X - h; x -= .5f * h)
                    Diamond(draw, new(x, mid.Y), h * .7f, h * .46f, dim);
                for (var side = -1; side <= 1; side += 2)
                {
                    var p = mid + new Vector2(side * h * .32f, 0);
                    draw.AddCircle(p, h * .28f, ink, 32, 1.4f);
                    draw.AddCircleFilled(p, h * .052f, spark, 10);
                }
                Diamond(draw, mid, h * .26f, h * .43f, ink);
                Diamond(draw, mid, h * .15f, h * .24f, spark);
            }
            else
            {
                Span<Vector2> points = stackalloc Vector2[ContourSamples];
                for (var row = 0; row < Contours.Length; ++row)
                {
                    var profile = Contours[row];
                    for (var i = 0; i < ContourSamples; ++i)
                        points[i] = new(a.X + w * i / (ContourSamples - 1), a.Y + profile[i] * h);
                    draw.AddPolyline(ref points[0], ContourSamples, row % 5 == 0 ? ink : dim,
                        ImDrawFlags.None, 1f);
                }
            }
            var fade = Surface(s.Base, 180);
            draw.AddRectFilledMultiColor(a, new(a.X + w * .38f, b.Y), fade, 0, 0, fade);
        }
        finally { draw.PopClipRect(); }
    }

    private static void Diamond(ImDrawListPtr draw, Vector2 center, float width, float height, uint ink)
    {
        var x = new Vector2(width, 0);
        var y = new Vector2(0, height);
        draw.AddLine(center - x, center - y, ink);
        draw.AddLine(center - y, center + x, ink);
        draw.AddLine(center + x, center + y, ink);
        draw.AddLine(center + y, center - x, ink);
    }
}
