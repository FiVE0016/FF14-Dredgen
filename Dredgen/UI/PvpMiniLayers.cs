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
    internal bool Ready { get; private set; }
    internal bool FullyCovered { get; private set; }
    internal bool Suppressed => SkipReason != null;
    internal string? SkipReason { get; private set; }

    // A forced mode works in both directions. When AreaMap owns the drawing,
    // _NaviMap is the peer instead of the map being clipped.
    internal const uint BehindAll = MinimapLayerLink.BehindAll;
    private const uint InFrontOfHud = MinimapLayerLink.InFrontOfHud;
    internal static bool Above(uint mapLayer, ushort mapOrder, uint layer, ushort order) =>
        mapLayer != InFrontOfHud && layer != BehindAll &&
        (mapLayer == BehindAll || layer == InFrontOfHud || layer > mapLayer ||
            layer == mapLayer && order is > 0 and < ushort.MaxValue &&
            mapOrder is > 0 and < ushort.MaxValue && order > mapOrder);

    private void Reset()
    {
        Ready = FullyCovered = false;
        SkipReason = null;
        masks.Clear();
        zoomMasks = 0;
        northLock = ZoomGap = default;
    }

    internal unsafe bool CaptureRadar()
    {
        var stage = AtkStage.Instance();
        var units = stage == null ? null : stage->RaptureAtkUnitManager;
        if (units == null || units->IsEditingHudLayout || units->IsUiFading) { Reset(); return false; }
        var (layer, order) = MinimapLayerLink.Resolve(4, 0, true);
        CaptureStandalone(stage, layer, order);
        return Ready;
    }

    internal unsafe void CaptureArea(AtkStage* stage, AtkUnitBase* area, Vector2 origin, Vector2 size)
    {
        Reset();
        if (area != null && stage != null && stage->RaptureAtkUnitManager != null)
            CaptureWindows(stage, area, area->DepthLayer, area->DrawOrderIndex, origin, size, true);
    }

    internal unsafe void Capture(AtkStage* stage, AddonNaviMap* nav, Vector2 origin, Vector2 size)
    {
        Reset();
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
        var (depth, order) = MinimapLayerLink.Resolve(nav->DepthLayer, nav->DrawOrderIndex, false);
        CaptureWindows(stage, &nav->AtkUnitBase, depth, order, origin, size);
    }

    internal unsafe void CaptureStandalone(AtkStage* stage, uint mapLayer, ushort mapOrder)
    {
        Reset();
        if (stage == null || stage->RaptureAtkUnitManager == null) return;
        var view = ImGui.GetMainViewport();
        CaptureWindows(stage, null, mapLayer, mapOrder, view.Pos, view.Size);
    }

    private unsafe void CaptureWindows(AtkStage* stage, AtkUnitBase* map, uint mapLayer, ushort mapOrder,
        Vector2 origin, Vector2 size, bool large = false)
    {
        var manager = stage->RaptureAtkUnitManager;
        ref var loaded = ref manager->AllLoadedUnitsList;
        var entries = loaded.Entries;
        if (loaded.Count > entries.Length || !(size.X > 0 && size.Y > 0)) return;
        for (var i = 0; i < loaded.Count; i++)
        {
            var unit = entries[i].Value;
            if (unit == null || unit == map || !unit->IsReady || !unit->IsVisible || unit->Alpha == 0 ||
                unit->UiFlagsHideCount != 0) continue;
            var isMini = unit->Name.StartsWith("_NaviMap\0"u8);
            if (isMini && !large) continue;
            var area = unit->Name.StartsWith("AreaMap\0"u8);
            var (depth, order) = isMini
                ? MinimapLayerLink.Resolve(unit->DepthLayer, unit->DrawOrderIndex, false)
                : (unit->DepthLayer, unit->DrawOrderIndex);
            if (!Above(mapLayer, mapOrder, depth, order))
            {
                var orderUnknown = depth == mapLayer &&
                    (order is 0 or ushort.MaxValue || mapOrder is 0 or ushort.MaxValue);
                // When the relative order is missing, AreaMap wins the tie
                // on both passes, including a hovered or focused minimap.
                if (!orderUnknown || isMini || (!area && unit != manager->FocusedAddon &&
                    (stage->AtkCollisionManager == null || unit != stage->AtkCollisionManager->IntersectingAddon)))
                    continue;
            }
            var root = unit->RootNode;
            if (root == null || !PvpNativeMaps.Visible(root)) continue;
            var hotbar = HotbarSlots(unit->Name);
            if (hotbar != 0)
            {
                CaptureIcons((AddonActionBarBase*)unit, hotbar, origin);
                continue;
            }

            var window = unit->WindowNode;
            var compact = mapLayer == BehindAll && CompactHud(unit->Name);
            if (window != null || area || isMini || compact)
            {
                var body = window == null ? root : &window->AtkResNode;
                if (!PvpNativeMaps.Visible(body)) continue;
                if (Bounds(body, out var pos, out var span) &&
                    (!(compact || unit->Name.StartsWith("ChatLog"u8)) || !Canvas(span, size)))
                {
                    Cover(origin + pos, origin + pos + span);
                    continue;
                }
            }
            // Windowless HUDs and chat can have a screen-sized transparent
            // canvas. Only reserve their visible artwork, never hit rectangles.
            if (mapLayer != BehindAll || unit->Name.StartsWith("NamePlate"u8)) continue;
            var budget = 512;
            CaptureArtwork(root, origin, size, 0, ref budget);
        }
        Ready = true;
    }

    private static bool Canvas(Vector2 span, Vector2 size) => span.X >= size.X * .75f && span.Y >= size.Y * .65f;

    // ScreenX/Y and Transform already include the parent transforms. Keep
    // nonuniform scaling and rotation out of map projection, but account for
    // all four corners when locating an overlapping HUD element.
    private static unsafe bool Bounds(AtkResNode* node, out Vector2 pos, out Vector2 span)
    {
        var m = node->Transform;
        var x = new Vector2(m.M11, m.M12) * node->Width;
        var y = new Vector2(m.M21, m.M22) * node->Height;
        pos = new Vector2(node->ScreenX, node->ScreenY) + Vector2.Min(x, Vector2.Zero) + Vector2.Min(y, Vector2.Zero);
        span = Vector2.Abs(x) + Vector2.Abs(y);
        return span.X > 0 && span.Y > 0 && float.IsFinite((pos + span).LengthSquared());
    }

    private unsafe void CaptureArtwork(AtkResNode* node, Vector2 origin, Vector2 size, int depth, ref int budget)
    {
        if (--budget < 0 || depth >= 16 || !PvpNativeMaps.Visible(node)) return;
        if ((node->Type is NodeType.Image or NodeType.Text or NodeType.NineGrid or NodeType.Counter ||
            (ushort)node->Type >= 1000) && Bounds(node, out var pos, out var span) && !Canvas(span, size))
        {
            if (pos.X < size.X && pos.Y < size.Y && pos.X + span.X > 0 && pos.Y + span.Y > 0)
                Cover(origin + pos, origin + pos + span);
            if ((ushort)node->Type >= 1000) return;
        }
        var first = node->ChildNode;
        if (first == null || first->ParentNode != node) return;
        for (var child = first; child != null && budget > 0 && child->ParentNode == node; child = child->PrevSiblingNode)
            CaptureArtwork(child, origin, size, depth + 1, ref budget);
        for (var child = first->NextSiblingNode; child != null && budget > 0 && child->ParentNode == node; child = child->NextSiblingNode)
            CaptureArtwork(child, origin, size, depth + 1, ref budget);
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
        // Even a single partial scissor must not shift the camera of the
        // large map or the radar. Keep the full projection until submission.
        if (visible.Count == 1 && visible[0] == new Vector4(min, max.X, max.Y))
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
                // A radar may push a narrower clip for its nested terrain.
                // Never widen that clip when replaying the command.
                var clip = cmd.ClipRect;
                var written = false;
                foreach (var r in visible)
                {
                    var cut = new Vector4(Math.Max(r.X, clip.X), Math.Max(r.Y, clip.Y),
                        Math.Min(r.Z, clip.Z), Math.Min(r.W, clip.W));
                    if (cut.X >= cut.Z || cut.Y >= cut.W) continue;
                    if (written) draw.AddDrawCmd();
                    cmd.ClipRect = cut;
                    draw.CmdBuffer[written ? draw.CmdBuffer.Size - 1 : i] = cmd;
                    written = true;
                }
                if (!written)
                {
                    cmd.ClipRect = default;
                    draw.CmdBuffer[i] = cmd;
                }
            }
            draw.AddDrawCmd();
        }
        finally { draw.PopClipRect(); }
    }
}
