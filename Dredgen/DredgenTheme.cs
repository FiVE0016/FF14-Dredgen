using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static class DredgenTheme
{
    // ToolboxUi.Palette applies the player's transparency setting to the background layers.
    internal static Vector4 Tint(ImGuiCol key) => key switch
    {
        ImGuiCol.WindowBg => new(.034f, .034f, .045f, .70f),
        ImGuiCol.ChildBg => new(.064f, .064f, .078f, .14f),
        ImGuiCol.PopupBg => new(.062f, .061f, .076f, .93f),
        ImGuiCol.TitleBg or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg => new(.05f, .05f, .062f, .78f),
        ImGuiCol.TitleBgActive => new(.117f, .066f, .084f, .82f),
        ImGuiCol.DockingEmptyBg or ImGuiCol.ScrollbarBg => new(.029f, .029f, .038f, .39f),
        ImGuiCol.Border or ImGuiCol.Separator or ImGuiCol.TableBorderStrong => new(.28f, .278f, .309f, .61f),
        ImGuiCol.TableBorderLight => new(.258f, .258f, .29f, .43f),
        ImGuiCol.BorderShadow => new(0f, 0f, .009f, .15f),
        ImGuiCol.FrameBg => new(.072f, .072f, .09f, .71f),
        ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.Tab or ImGuiCol.TabUnfocused => new(.15f, .149f, .174f, .65f),
        ImGuiCol.ButtonHovered or ImGuiCol.HeaderHovered or ImGuiCol.FrameBgHovered or ImGuiCol.TabHovered
            => new(.33f, .094f, .13f, .77f),
        ImGuiCol.ButtonActive or ImGuiCol.HeaderActive or ImGuiCol.FrameBgActive
            or ImGuiCol.TabActive or ImGuiCol.TabUnfocusedActive => ToolboxUi.Selected,
        ImGuiCol.TableHeaderBg => new(.149f, .143f, .165f, .72f),
        ImGuiCol.TableRowBg => new(.065f, .065f, .08f, .2f),
        ImGuiCol.TableRowBgAlt => new(.185f, .18f, .205f, .23f),
        ImGuiCol.ResizeGrip or ImGuiCol.ScrollbarGrab => new(.36f, .35f, .40f, .62f),
        ImGuiCol.ResizeGripHovered or ImGuiCol.ScrollbarGrabHovered or ImGuiCol.SeparatorHovered
            => new(.68f, .15f, .217f, .8f),
        ImGuiCol.ResizeGripActive or ImGuiCol.ScrollbarGrabActive or ImGuiCol.SeparatorActive
            or ImGuiCol.SliderGrab => new(.918f, .103f, .18f, .94f),
        ImGuiCol.SliderGrabActive or ImGuiCol.CheckMark or ImGuiCol.NavHighlight
            or ImGuiCol.DragDropTarget or ImGuiCol.PlotHistogramHovered or ImGuiCol.PlotLinesHovered => ToolboxUi.Accent,
        ImGuiCol.TextSelectedBg or ImGuiCol.DockingPreview => new(.68f, .091f, .15f, .56f),
        ImGuiCol.ModalWindowDimBg or ImGuiCol.NavWindowingDimBg => new(.02f, .019f, .03f, .55f),
        ImGuiCol.NavWindowingHighlight or ImGuiCol.PlotHistogram or ImGuiCol.PlotLines
            => new(.9f, .383f, .43f, .87f),
        ImGuiCol.TextDisabled => new(.695f, .691f, .737f, .90f),
        _ => new(.959f, .961f, .983f, .97f),
    };
}
