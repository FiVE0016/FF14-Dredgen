using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

// ImGui is composited after the game's UI. Its background list keeps plugin windows
// above the map, but cannot by itself put a game window above the replacement disk.
// Keep only this frame's screen rectangles; no native object or plugin reference survives.
internal sealed class PvpMiniLayers
{
    private readonly List<Vector4> masks = new(64);
    private List<Vector4> visible = new(16), next = new(16);
    private int start, zoomMasks;
    private Vector4 northLock;
    internal int MaskCount => masks.Count;
    internal Vector4 ZoomGap { get; private set; }
    internal bool Covered(Vector2 min, Vector2 max) => Intersects(min, max, 0);
    internal bool WindowCovered(Vector2 min, Vector2 max) => Intersects(min, max, zoomMasks);
    private bool Intersects(Vector2 min, Vector2 max, int first)
    {
        if (northLock.Z > northLock.X && min.X < northLock.Z && min.Y < northLock.W &&
            max.X > northLock.X && max.Y > northLock.Y) return true;
        for (var i = first; i < masks.Count; i++)
        {
            var r = masks[i];
            if (min.X < r.Z && min.Y < r.W && max.X > r.X && max.Y > r.Y) return true;
        }
        return false;
    }
    internal bool FullyCovered { get; private set; }
    internal string? SkipReason { get; private set; }

    // This sentinel is for clipping only. Never write it into an addon or
    // the saved layout. Real layers still follow the current CN draw order.
    internal const uint BehindAll = uint.MaxValue;
    internal static bool Above(uint mapLayer, ushort mapOrder, uint layer, ushort order) =>
        mapLayer == BehindAll || layer < mapLayer || layer == mapLayer && order is > 0 and < ushort.MaxValue &&
        mapOrder is > 0 and < ushort.MaxValue && order > mapOrder;

    internal unsafe void Capture(AtkStage* stage, AddonNaviMap* nav, Vector2 origin, Vector2 size)
    {
        masks.Clear();
        zoomMasks = 0;
        northLock = ZoomGap = default;
        if (nav == null || stage == null || stage->RaptureAtkUnitManager == null) return;
        // Button bounds may extend into the circular disk. Reserve them for the
        // square map and labels only. Nothing here creates an input region.
        var upper = Protect(nav->ZoomInButton, origin);
        var lower = Protect(nav->ZoomOutButton, origin);
        zoomMasks = masks.Count;
        if (zoomMasks == 2)
        {
            if (upper.Y > lower.Y) (upper, lower) = (lower, upper);
            ZoomGap = new(Math.Max(upper.X, lower.X), upper.W, Math.Min(upper.Z, lower.Z), lower.Y);
        }
        // Preserve north lock even when a zoom button is hidden and the switch
        // needs a fallback position. This is an input guard, not a terrain mask.
        var north = nav->LockNorthCheckbox;
        if (north != null && north->OwnerNode != null)
        {
            var node = &north->OwnerNode->AtkResNode;
            if (PvpNativeMaps.Visible(node) && PvpNativeMaps.Bounds(node, out var p, out var span, out _))
                northLock = new(origin + p, origin.X + p.X + span.X, origin.Y + p.Y + span.Y);
        }
        var depth = PvpCrystalAnchor.MapPolicy is 5 or 6 ? BehindAll : nav->DepthLayer;
        CaptureWindows(stage, &nav->AtkUnitBase, depth, nav->DrawOrderIndex, origin, size);
    }

    internal unsafe void CaptureStandalone(AtkStage* stage, uint mapLayer, ushort mapOrder)
    {
        masks.Clear();
        zoomMasks = 0;
        northLock = ZoomGap = default;
        if (stage == null || stage->RaptureAtkUnitManager == null) return;
        var view = ImGui.GetMainViewport();
        CaptureWindows(stage, null, mapLayer, mapOrder, view.Pos, view.Size);
    }

    private unsafe void CaptureWindows(AtkStage* stage, AtkUnitBase* map, uint mapLayer, ushort mapOrder,
        Vector2 origin, Vector2 size)
    {
        var manager = stage->RaptureAtkUnitManager;
        ref var loaded = ref manager->AllLoadedUnitsList;
        var entries = loaded.Entries;
        for (var i = 0; i < loaded.Count && i < entries.Length; i++)
        {
            var unit = entries[i].Value;
            if (unit == null || unit == map || !unit->IsReady || !unit->IsVisible || unit->Alpha == 0 ||
                unit->UiFlagsHideCount != 0) continue;
            // Some HUDs paint directly into a compact root instead of a
            // WindowNode. Never use an arbitrary collision canvas as a mask.
            var area = unit->Name.StartsWith("AreaMap\0"u8);
            var hotbar = HotbarSlots(unit->Name);
            var compact = mapLayer == BehindAll && unit->WindowNode == null && CompactHud(unit->Name);
            if ((unit->WindowNode == null && !area && hotbar == 0 && !compact) || unit->Name.StartsWith("_NaviMap\0"u8)) continue;
            if (!Above(mapLayer, mapOrder, unit->DepthLayer, unit->DrawOrderIndex))
            {
                var orderUnknown = unit->DepthLayer == mapLayer &&
                    (unit->DrawOrderIndex is 0 or ushort.MaxValue || mapOrder is 0 or ushort.MaxValue);
                if (!orderUnknown || (!area && unit != manager->FocusedAddon &&
                    (stage->AtkCollisionManager == null || unit != stage->AtkCollisionManager->IntersectingAddon)))
                    continue;
            }
            if (unit->RootNode == null || !PvpNativeMaps.Visible(unit->RootNode)) continue;
            if (hotbar != 0)
            {
                CaptureIcons((AddonActionBarBase*)unit, hotbar, origin);
                continue;
            }
            var body = unit->WindowNode == null ? unit->RootNode : &unit->WindowNode->AtkResNode;
            if (!PvpNativeMaps.Visible(body) || !PvpNativeMaps.Bounds(body, out var pos, out var span, out _)) continue;
            // A chat canvas can be almost the entire viewport even when the
            // visible chat panel occupies only a small corner.
            if ((compact || unit->Name.StartsWith("ChatLog"u8)) && span.X >= size.X * .75f && span.Y >= size.Y * .65f) continue;
            Cover(origin + pos, origin + pos + span);
        }
    }

    private static bool CompactHud(ReadOnlySpan<byte> name) =>
        name.StartsWith("JobHud"u8) || name.StartsWith("_PartyList\0"u8) ||
        name.StartsWith("_ParameterWidget\0"u8) || name.StartsWith("_MainCommand\0"u8) ||
        name.StartsWith("_TargetInfo"u8) || name.StartsWith("_FocusTargetInfo\0"u8) ||
        name.StartsWith("_EnemyList\0"u8) || name.StartsWith("_AllianceList"u8);

    // Only known API 15 action-bar layouts can be interpreted as AddonActionBarBase.
    private static int HotbarSlots(ReadOnlySpan<byte> name)
    {
        if (name.StartsWith("_ActionCross\0"u8)) return 16;
        if (name.StartsWith("_ActionBar\0"u8)) return 12;
        return name.Length >= 13 && name.StartsWith("_ActionBar0"u8) &&
            name[11] is >= (byte)'1' and <= (byte)'9' && name[12] == 0 ? 12 : 0;
    }

    private unsafe void CaptureIcons(AddonActionBarBase* bar, int expected, Vector2 origin)
    {
        ref var vector = ref bar->ActionBarSlotVector;
        if (bar->DragDropInProgress || bar->DisplayPetBar || vector.First == null ||
            vector.Count < expected || vector.Count > 16 || vector.Last > vector.End) return;
        for (var i = 0; i < expected; i++)
        {
            var slot = vector[i].ComponentDragDrop;
            if (slot == null || slot->OwnerNode == null || !PvpNativeMaps.Visible(&slot->OwnerNode->AtkResNode)) continue;
            var icon = slot->AtkComponentIcon;
            if (icon == null || icon->IconId is 0 or uint.MaxValue || icon->OwnerNode == null ||
                !PvpNativeMaps.Visible(&icon->OwnerNode->AtkResNode)) continue;
            var image = icon->IconImage;
            if (image == null || !PvpNativeMaps.Visible(&image->AtkResNode) ||
                PvpMapImageLease.Asset(image) == null ||
                !PvpNativeMaps.Bounds(&image->AtkResNode, out var pos, out var span, out _) ||
                span.X is < 8 or > 160 || span.Y is < 8 or > 160 || MathF.Abs(span.X - span.Y) > 4) continue;
            Cover(origin + pos, origin + pos + span);
        }
    }

    private unsafe Vector4 Protect(AtkComponentButton* button, Vector2 origin)
    {
        if (button == null || button->OwnerNode == null) return default;
        var node = &button->OwnerNode->AtkResNode;
        if (!PvpNativeMaps.Visible(node) || !PvpNativeMaps.Bounds(node, out var p, out var span, out var scale))
            return default;
        p += origin;
        Cover(p, p + span);
        // CN NaviMap.uld components 1002/1003 use a 20x20 hit box at (4,2)
        // within a 28x28 image. Reserve the full image for terrain clipping.
        // Unknown layouts conservatively reserve the whole button for input too.
        if (node->Width == 28 && node->Height == 28)
        {
            p += new Vector2(4, 2) * scale;
            span = new Vector2(20 * scale);
        }
        return new(p, p.X + span.X, p.Y + span.Y);
    }

    internal void Cover(Vector2 a, Vector2 b)
    {
        if (a.X < b.X && a.Y < b.Y && float.IsFinite(a.LengthSquared() + b.LengthSquared()))
            masks.Add(new(MathF.Floor(a.X), MathF.Floor(a.Y), MathF.Ceiling(b.X), MathF.Ceiling(b.Y)));
    }

    // Subtract each covering rectangle. The output is disjoint, so translucent
    // lines never get drawn twice at the seams of overlapping game windows.
    private bool Cut(Vector4 rect, bool reserveZoomButtons)
    {
        visible.Clear();
        visible.Add(rect);
        for (var i = reserveZoomButtons ? 0 : zoomMasks; i < masks.Count; i++)
        {
            var mask = masks[i];
            if (mask.X >= rect.Z || mask.Z <= rect.X || mask.Y >= rect.W || mask.W <= rect.Y) continue;
            next.Clear();
            foreach (var r in visible)
            {
                var x = Math.Max(r.X, mask.X);
                var y = Math.Max(r.Y, mask.Y);
                var z = Math.Min(r.Z, mask.Z);
                var w = Math.Min(r.W, mask.W);
                if (x >= z || y >= w) { next.Add(r); continue; }
                if (r.Y < y) next.Add(new(r.X, r.Y, r.Z, y));
                if (w < r.W) next.Add(new(r.X, w, r.Z, r.W));
                if (r.X < x) next.Add(new(r.X, y, x, w));
                if (z < r.Z) next.Add(new(z, y, r.Z, w));
            }
            // Fall back to the native image for a fully hidden or highly fragmented disk.
            if (next.Count is 0 or > 32)
            {
                FullyCovered = next.Count == 0;
                SkipReason = next.Count == 0 ? "上层控件完全覆盖" : "遮挡区域过于分散";
                return false;
            }
            (visible, next) = (next, visible);
        }
        return true;
    }

    internal bool Begin(ImDrawListPtr draw, Vector2 min, Vector2 max, bool reserveZoomButtons = true)
    {
        var limit = draw.CmdHeader.ClipRect;
        min = Vector2.Max(min, new(limit.X, limit.Y));
        max = Vector2.Min(max, new(limit.Z, limit.W));
        FullyCovered = false;
        SkipReason = null;
        if (min.X >= max.X || min.Y >= max.Y)
        {
            SkipReason = "超出当前绘制区域";
            return false;
        }
        if (!Cut(new(min, max.X, max.Y), reserveZoomButtons)) return false;
        if (visible.Count == 1)
        {
            var r = visible[0];
            draw.PushClipRect(new(r.X, r.Y), new(r.Z, r.W), true);
            start = -1;
        }
        else
        {
            draw.PushClipRect(min, max, true);
            // Isolate our geometry even if the previous overlay used the same clip.
            if (draw.CmdBuffer[draw.CmdBuffer.Size - 1].ElemCount != 0) draw.AddDrawCmd();
            start = draw.CmdBuffer.Size - 1;
        }
        return true;
    }

    internal void End(ImDrawListPtr draw)
    {
        try
        {
            if (start < 0) return;
            // API 15's DX11 renderer honors each command's IdxOffset / VtxOffset.
            // Reuse the same vertices for each scissor, without reprojecting the map.
            var end = draw.CmdBuffer.Size;
            for (var i = start; i < end; i++)
            {
                var cmd = draw.CmdBuffer[i];
                if (cmd.ElemCount == 0) continue;
                cmd.ClipRect = visible[0];
                draw.CmdBuffer[i] = cmd;
                for (var j = 1; j < visible.Count; j++)
                {
                    draw.AddDrawCmd();
                    cmd.ClipRect = visible[j];
                    draw.CmdBuffer[draw.CmdBuffer.Size - 1] = cmd;
                }
            }
            draw.AddDrawCmd();
        }
        finally { draw.PopClipRect(); }
    }
}
