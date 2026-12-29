using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static class ToolboxUi
{
#if DREDGEN
    internal static Vector4 Accent => DredgenTheme.Accent;
    internal static Vector4 Selected => Background(DredgenTheme.Selected);
    internal static Vector4 Rail => Background(DredgenTheme.Rail);
    internal static Vector4 Surface => Background(DredgenTheme.Surface);
#else
    internal static readonly Vector4 Accent = new(.335f, .752f, .86f, .93f);
    internal static Vector4 Selected => Background(new(.054f, .255f, .33f, .78f));
    internal static Vector4 Rail => Background(new(.026f, .062f, .104f, .51f));
    internal static Vector4 Surface => Background(new(.028f, .073f, .127f, .405f));
#endif
    [ThreadStatic] private static float surfaceScale;

    private static float Scaled(float alpha) => surfaceScale == 0 ? alpha : Math.Min(.965f, alpha * surfaceScale);
    internal static Vector4 Background(Vector4 color) => color with { W = Scaled(color.W) };
    internal static uint Backdrop(uint color) => (color & 0x00ffffffu) |
        ((uint)MathF.Round(255 * Scaled((color >> 24) / 255f)) << 24);
    internal static Action<HelpTopic>? Favorite;
#if DREDGEN
    internal static HelpTopic? Jump;
#else
    internal static ToolLink? Jump;
    internal static Action<HelpTopic>? OpenTopic;
    internal static Action<List<ToolSections.Section>, bool>? Directory;
#endif

    // Scope all overrides to our own Begin/End. Other Dalamud windows keep
    // the player's fonts, scaling and theme, even if a panel fails to draw.
    // Also scoped to our group titles, but without changing margins or the embedded plugin's own style.
    internal readonly struct Palette : IDisposable
    {
        private readonly float previous;
        public Palette() : this(Configuration.DefaultTransparency) { }
        internal Palette(int transparency)
        {
            previous = surfaceScale;
            surfaceScale = (100 - Math.Clamp(transparency, 5, 85)) / 70f;
            for (var i = 0; i < (int)ImGuiCol.Count; ++i)
            {
                var key = (ImGuiCol)i;
#if DREDGEN
                var tint = DredgenTheme.Tint(key);
#else
                var tint = Tint(key);
#endif
                var color = key switch
                {
                    ImGuiCol.WindowBg or ImGuiCol.ChildBg or ImGuiCol.TitleBg or ImGuiCol.TitleBgActive
                        or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg or ImGuiCol.DockingEmptyBg
                        or ImGuiCol.FrameBg or ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.Tab
                        or ImGuiCol.TabUnfocused or ImGuiCol.TableHeaderBg or ImGuiCol.TableRowBg
                        or ImGuiCol.TableRowBgAlt or ImGuiCol.ScrollbarBg => Background(tint),
                    ImGuiCol.PopupBg => tint with { W = Math.Max(.63f, Scaled(tint.W)) },
                    ImGuiCol.ButtonHovered or ImGuiCol.HeaderHovered or ImGuiCol.FrameBgHovered
                        or ImGuiCol.TabHovered => tint with { W = Math.Max(.40f, Scaled(tint.W)) },
                    _ => tint,
                };
                ImGui.PushStyleColor(key, color);
            }
        }

#if !DREDGEN
        // The window, its child and a card within it blend successively. Keep nested backgrounds light on alpha.
        private static Vector4 Tint(ImGuiCol key) => key switch
        {
            ImGuiCol.WindowBg => new(.015f, .033f, .062f, .70f),
            ImGuiCol.ChildBg => new(.018f, .041f, .074f, .09f),
            ImGuiCol.PopupBg => new(.023f, .057f, .091f, .89f),
            ImGuiCol.TitleBg or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg => new(.024f, .055f, .09f, .73f),
            ImGuiCol.TitleBgActive => new(.035f, .089f, .137f, .81f),
            ImGuiCol.DockingEmptyBg or ImGuiCol.ScrollbarBg => new(.008f, .022f, .045f, .39f),
            ImGuiCol.Border or ImGuiCol.Separator or ImGuiCol.TableBorderStrong => new(.17f, .28f, .365f, .62f),
            ImGuiCol.TableBorderLight => new(.18f, .29f, .365f, .34f),
            ImGuiCol.BorderShadow => new(.004f, .009f, .023f, .16f),
            ImGuiCol.FrameBg => new(.024f, .064f, .11f, .58f),
            ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.Tab or ImGuiCol.TabUnfocused => new(.055f, .135f, .195f, .62f),
            ImGuiCol.ButtonHovered or ImGuiCol.HeaderHovered or ImGuiCol.FrameBgHovered or ImGuiCol.TabHovered
                => new(.074f, .226f, .318f, .72f),
            ImGuiCol.ButtonActive or ImGuiCol.HeaderActive or ImGuiCol.FrameBgActive
                or ImGuiCol.TabActive or ImGuiCol.TabUnfocusedActive => Selected,
            ImGuiCol.TableHeaderBg => new(.055f, .115f, .179f, .69f),
            ImGuiCol.TableRowBg => new(.014f, .035f, .060f, .15f),
            ImGuiCol.TableRowBgAlt => new(.092f, .178f, .258f, .23f),
            ImGuiCol.ResizeGrip or ImGuiCol.ScrollbarGrab => new(.16f, .28f, .39f, .55f),
            ImGuiCol.ResizeGripHovered or ImGuiCol.ScrollbarGrabHovered or ImGuiCol.SeparatorHovered
                => new(.18f, .39f, .52f, .77f),
            ImGuiCol.ResizeGripActive or ImGuiCol.ScrollbarGrabActive or ImGuiCol.SeparatorActive
                or ImGuiCol.SliderGrab => new(.19f, .51f, .64f, .85f),
            ImGuiCol.SliderGrabActive or ImGuiCol.CheckMark or ImGuiCol.NavHighlight
                or ImGuiCol.DragDropTarget or ImGuiCol.PlotHistogramHovered or ImGuiCol.PlotLinesHovered => Accent,
            ImGuiCol.TextSelectedBg or ImGuiCol.DockingPreview => new(.085f, .32f, .47f, .58f),
            ImGuiCol.ModalWindowDimBg or ImGuiCol.NavWindowingDimBg => new(.008f, .016f, .031f, .48f),
            ImGuiCol.NavWindowingHighlight or ImGuiCol.PlotHistogram or ImGuiCol.PlotLines
                => new(.33f, .60f, .72f, .77f),
            ImGuiCol.TextDisabled => new(.555f, .648f, .736f, .89f),
            _ => new(.815f, .879f, .934f, .945f),
        };
#endif

        public void Dispose()
        {
            ImGui.PopStyleColor((int)ImGuiCol.Count);
            surfaceScale = previous;
        }
    }

    internal readonly struct Theme : IDisposable
    {
        private readonly Palette palette;
        public Theme() : this(Configuration.DefaultTransparency) { }
        internal Theme(int transparency)
        {
            palette = new Palette(transparency);
            var unit = ImGui.GetFontSize();
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, unit * .27f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, unit * .4f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, unit * .5f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(unit * .73f));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(unit * .48f, unit * .29f));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(unit * .42f, unit * .42f));
        }
        public void Dispose()
        {
            ImGui.PopStyleVar(6);
            palette.Dispose();
        }
    }

    internal static void Section(string title)
    {
#if DREDGEN
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Accent, title);
        ImGui.Separator();
#else
        WinMan.GhostUi.SectionLine(title, true);
#endif
    }

    internal static bool Tab(string title, bool active, float width = 0)
    {
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, Selected);
            ImGui.PushStyleColor(ImGuiCol.Text, Accent);
        }
        try { return ImGui.Button(title, new Vector2(width, 0)); }
        finally { if (active) ImGui.PopStyleColor(2); }
    }

    internal static bool Toggle(string label, ref bool value, string? id = null)
    {
        // Retain a native keyboard/gamepad button, with a wrapped clickable
        // label. Its visible width leaves room for the existing inline help.
        var font = ImGui.GetFontSize();
        var size = new Vector2(font * 2.08f, ImGui.GetFrameHeight());
        ImGui.PushID(id ?? label);
        ImGui.BeginGroup();
        try
        {
            var start = ImGui.GetCursorScreenPos();
            var empty = Vector4.Zero;
            ImGui.PushStyleColor(ImGuiCol.Button, empty);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, empty);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, empty);
            bool changed;
            try { changed = ImGui.Button("##toggle", size); }
            finally { ImGui.PopStyleColor(3); }
            var hover = ImGui.IsItemHovered();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.PushTextWrapPos(0);
            try { ImGui.TextUnformatted(label); }
            finally { ImGui.PopTextWrapPos(); }
            changed |= ImGui.IsItemClicked();
            hover |= ImGui.IsItemHovered();
            if (changed) value = !value;
            var draw = ImGui.GetWindowDrawList();
            float r = font * .55f, mid = start.Y + size.Y * .5f;
#if DREDGEN
            var color = value ? DredgenTheme.Accent : new Vector4(.235f, .235f, .27f, .82f);
            var knob = value ? new Vector4(.99f, .99f, 1f, .98f) : new Vector4(.69f, .69f, .73f, .93f);
#else
            var color = value ? new Vector4(.045f,.56f,.68f,.97f) : new Vector4(.17f,.25f,.32f,.72f);
            var knob = value ? new Vector4(.90f,.98f,1f,.98f) : new Vector4(.53f,.64f,.71f,.82f);
#endif
            if (hover) color = Vector4.Lerp(color, Accent, .23f);
            draw.AddRectFilled(new(start.X, mid-r), new(start.X+size.X, mid+r), ImGui.GetColorU32(color), r);
            draw.AddCircleFilled(new(start.X+(value ? size.X-r : r), mid), r * .70f, ImGui.GetColorU32(knob));
            return changed;
        }
        finally { ImGui.EndGroup(); ImGui.PopID(); }
    }

#if !DREDGEN
    internal static bool Header(string title, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        if (Jump?.Header == title) ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        return ImGui.CollapsingHeader(title, flags);
    }
#endif

    internal static void Reveal(HelpTopic topic)
    {
#if DREDGEN
        if (Jump != topic) return;
#else
        if (Jump?.Topic != topic) return;
#endif
        ImGui.SetScrollHereY(.25f);
        Jump = null;
    }
}
