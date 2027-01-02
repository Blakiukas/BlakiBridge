using System.Runtime.InteropServices;

namespace BlakiBridge;

internal sealed class MouseBridge : IDisposable
{
    internal sealed record Route(Rectangle Source, Rectangle Target, Edge Edge, Transition Map, bool Reverse)
    {
        internal CornerRange? Before { get; init; }
        internal CornerRange? After { get; init; }
    }

    internal sealed record CornerRange(string Key, bool OnSource, double Start, int End, double Limit, double AutomaticFraction)
    {
        internal bool Allows(double coordinate) => End>Start ? coordinate<=Limit+1e-7 : coordinate>=Limit-1e-7;
    }

    internal static Route WithLimits(Route route, MonitorModel source, MonitorModel target,
        IReadOnlyDictionary<string,double>? limits)
    {
        bool vertical=Transition.Vertical(route.Edge);
        var m=route.Map;
        int a=route.Reverse?m.StartB:m.StartA, b=route.Reverse?m.EndB:m.EndA;
        int c=route.Reverse?m.StartA:m.StartB, d=route.Reverse?m.EndA:m.EndB;
        double scale=(d-c)/(double)(b-a);
        int last=(vertical?source.Bounds.Height:source.Bounds.Width)-1;
        int other=(vertical?target.Bounds.Height:target.Bounds.Width)-1;
        static string Id(MonitorModel display)=>string.IsNullOrWhiteSpace(display.DeviceIdentity)
            ? display.DeviceName : display.DeviceIdentity;
        // Both directions use the same physical endpoint on the exposed screen.
        CornerRange? Range(bool high)
        {
            int edge=high?last:0, opposite=high?other:0;
            double projected=a+(opposite-c)/scale;
            bool onSource=high ? projected<edge : projected>edge;
            double start=onSource?projected:c+(edge-a)*scale;
            int end=onSource?edge:opposite;
            if(Math.Abs(end-start)<0.5) return null;
            var wide=onSource?source:target;
            var narrow=onSource?target:source;
            var side=onSource?route.Edge:Transition.Opposite(route.Edge);
            string key=$"{Id(wide)}|{Id(narrow)}|{side}|{high}";
            // A 45-degree ray advances by one pixel along the seam per pixel of depth.
            // Convert the narrow screen's depth to the calibrated wide-screen scale.
            int depth=(vertical?narrow.Bounds.Width:narrow.Bounds.Height)-1;
            double reach=onSource ? depth/scale : depth*scale;
            double automatic=Math.Min(1,reach/Math.Abs(end-start));
            // The canvas needs the entire draggable span even when the current limit is shorter.
            double fraction=limits==null ? 1 : Math.Clamp(limits.GetValueOrDefault(key,automatic),0,1);
            return new(key,onSource,start,end,start+(end-start)*fraction,automatic);
        }
        return route with { Before=Range(false),After=Range(true) };
    }
    private readonly List<Route> routes = [];
    private readonly Hook callback;
    private IntPtr handle;
    private Point previous;
    private bool warping;
    private readonly Rectangle desktop;
    private bool restricted;
    [StructLayout(LayoutKind.Sequential)]
    private struct ClipBounds { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClipCursor(out ClipBounds bounds);

    internal static Rectangle? ReadClip() => GetClipCursor(out var bounds)
        ? Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom) : null;

    internal bool PassRestrictedInput(Rectangle? clip,Point raw)
    {
        bool locked=clip==null || !clip.Value.Contains(desktop);
        if(!locked && !restricted) return false;
        restricted=locked;
        RestoreGapCursor();
        expected=null;
        pendingGap=null;
        remainderX=remainderY=gapProgress=0;
        previous=raw;
        // Rebase on the first free event so releasing a lock cannot trigger a warp.
        return true;
    }
    private Point? expected;
    private readonly IReadOnlyList<MonitorModel> displays;
    private readonly BridgeConfig settings;
    private readonly Dictionary<string, SizeF> speedSizes;
    private readonly bool windowsPointerPrecision;
    private double remainderX, remainderY, gapProgress;
    private Route? pendingGap;
    private CursorRedraw.GapVisibility? gapVisibility;
    private void RestoreGapCursor() { gapVisibility?.Dispose(); gapVisibility = null; }
    private readonly CrossingTraceWindow traceWindow = new();
    private long traceSequence;
    public MouseBridge(IEnumerable<Transition> maps, IReadOnlyList<MonitorModel> monitors, BridgeConfig? config = null)
    {
        displays = monitors; settings = config ?? new BridgeConfig();
        speedSizes = monitors.ToDictionary(m => m.DeviceName, m => DisplaySizing.Resolve(m, settings.DiagramWidths, settings.Measurements));
        var mouseSettings = new int[3];
        windowsPointerPrecision = SystemParametersInfo(3, 0, mouseSettings, 0) && mouseSettings[2] != 0;
        callback = OnMouse;
        desktop=monitors.Select(m=>m.Bounds).Aggregate(Rectangle.Union);
        routes.AddRange(BuildRoutes(maps, monitors, settings.CornerLimits));
        if (routes.Count == 0) throw new InvalidOperationException("Click a screen and finish its alignment first.");
    }

    internal static IEnumerable<Route> BuildRoutes(IEnumerable<Transition> maps, IReadOnlyList<MonitorModel> monitors, IReadOnlyDictionary<string,double>? limits=null)
    {
        foreach (var map in maps)
        {
            var a = monitors.FirstOrDefault(m => m.DeviceName == map.A);
            var b = monitors.FirstOrDefault(m => m.DeviceName == map.B);
            if (!map.Valid || a is null || b is null || a.Bounds.Size != map.SizeA || b.Bounds.Size != map.SizeB)
                throw new InvalidOperationException("Display setup changed. Align your screens again.");
            var forward=new Route(a.Bounds,b.Bounds,map.Side,map,false);
            var backward=new Route(b.Bounds,a.Bounds,Transition.Opposite(map.Side),map,true);
            yield return WithLimits(forward,a,b,limits);
            yield return WithLimits(backward,b,a,limits);
        }
    }
    internal static double SpeedFactor(int pixels, decimal millimeters, int referencePixels, decimal referenceMillimeters)
        => (pixels / (double)millimeters) / (referencePixels / (double)referenceMillimeters);
    internal static double DesktopSpeedFactor(double densityRatio, uint dpi, uint referenceDpi, bool pointerPrecision)
        => densityRatio * (pointerPrecision ? Math.Max(1u, referenceDpi) / (double)Math.Max(1u, dpi) : 1);
    internal static Point ScaleMove(Point from, Point to, double x, double y, ref double rx, ref double ry)
    {
        double dx = (to.X - from.X) * x + rx, dy = (to.Y - from.Y) * y + ry;
        int ix = (int)Math.Round(dx), iy = (int)Math.Round(dy); rx = dx - ix; ry = dy - iy;
        return new Point(from.X + ix, from.Y + iy);
    }
    private Point gapLanding, gapAnchor;
    private Edge exitEdge;

    private static int Outward(Edge edge, Point from, Point to) => edge switch {
        Edge.Left => from.X-to.X, Edge.Right => to.X-from.X,
        Edge.Top => from.Y-to.Y, _ => to.Y-from.Y
    };

    // Use the calibrated pair's normal for its measured distance, even when the
    // diagonal leaves the source through a perpendicular edge.
    internal Point? ResolveMove(Point from, Point to, out Route? route, out Point? mapped)
    {
        if (pendingGap is { } pending)
        {
            if (pending.Source.Contains(from) && settings.UsePhysicalGap &&
                Outward(exitEdge,from,to)>=0 && Outward(pending.Edge,from,to)>=0)
            {
                route=pending; mapped=gapLanding;
                return AdvanceGap(pending,Outward(pending.Edge,from,to));
            }
            pendingGap=null; gapProgress=0;
        }
        route=SelectRoute(routes,from,to,out mapped,settings.CornerCrossing);
        if (route==null || mapped is not Point target) return null;
        return Compensate(route,target,to,from);
    }

    internal Point Compensate(Route route, Point target, Point proposed, Point? from=null)
    {
        var gap = settings.Gaps.GetValueOrDefault(GapSettings.Key(route.Map.A, route.Map.B));
        if (!settings.UsePhysicalGap || gap is not { HasDistance: true } || !route.Target.Contains(target)) { pendingGap = null; gapProgress = 0; return target; }
        var s=route.Source;
        gapAnchor=new Point(Math.Clamp(proposed.X,s.Left+1,s.Right-2),Math.Clamp(proposed.Y,s.Top+1,s.Bottom-2));
        gapLanding=target;
        exitEdge=route.Edge;
        double pixels=Math.Max(0,Outward(route.Edge,gapAnchor,proposed));
        if (from is Point originPoint && !route.Target.Contains(MapMove(route,originPoint,proposed) ?? originPoint))
        {
            // Leave through whichever source boundary the ray reaches first.
            double earliest=1;
            foreach(var edge in Enum.GetValues<Edge>())
            {
                int step=Outward(edge,originPoint,proposed);
                if(step<=0) continue;
                int inside=edge switch {Edge.Left=>originPoint.X-s.Left, Edge.Right=>s.Right-1-originPoint.X,
                    Edge.Top=>originPoint.Y-s.Top, _=>s.Bottom-1-originPoint.Y};
                double fraction=inside/(double)step;
                if(fraction<=earliest){earliest=fraction;exitEdge=edge;}
            }
            pixels=Math.Max(0,Outward(route.Edge,originPoint,proposed))*(1-earliest);
        }
        if(pendingGap!=route){pendingGap=route;gapProgress=0;}
        return AdvanceGap(route,pixels);
    }

    private Point AdvanceGap(Route route,double pixels)
    {
        var size=speedSizes[route.Reverse?route.Map.B:route.Map.A];
        bool vertical=Transition.Vertical(route.Edge);
        double mmPerPixel=vertical ? size.Width/(double)route.Source.Width : size.Height/(double)route.Source.Height;
        gapProgress+=pixels*mmPerPixel;
        var distance=settings.Gaps[GapSettings.Key(route.Map.A,route.Map.B)].EdgeDistanceMm!.Value;
        if(gapProgress+1e-9<(double)distance)return gapAnchor;
        pendingGap=null; gapProgress=0;
        return gapLanding;
    }
    internal bool IsRunning=>handle!=IntPtr.Zero;
    internal event Action<MouseBridge,Exception>? Faulted;
    internal void Fail(Exception error)
    {
        BridgeTrace.Write("mouse_hook_exception",new{error=error.ToString()});BridgeTrace.ObserveFault("mouse_hook_exception");
        warping=false;Dispose();Faulted?.Invoke(this,error);
    }
    public void Start()
    {
        if (!CursorRestoreGuard.Ensure()) throw new InvalidOperationException("Cursor recovery protection could not start.");
        GetCursorPos(out previous);
        handle = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
        if (handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        BridgeTrace.Write("crossing_trace_ready", new { mode = "automatic_fault_only", crossingMethod = "erase_move_restore_cursor", safetySamples = 1024, safetyMs = 15000, routes, stopwatchFrequency = System.Diagnostics.Stopwatch.Frequency });
        var referenceMonitor = displays.FirstOrDefault(m => m.Primary) ?? displays[0];
        var referenceSize = speedSizes[referenceMonitor.DeviceName];
        BridgeTrace.Write("speed_reference", new { referenceMonitor.DeviceName, windowsPointerPrecision, factors = displays.Select(m => new { m.DeviceName, m.DpiX, factor = DesktopSpeedFactor(SpeedFactor(m.Bounds.Width, (decimal)speedSizes[m.DeviceName].Width, referenceMonitor.Bounds.Width, (decimal)referenceSize.Width), m.DpiX, referenceMonitor.DpiX, windowsPointerPrecision) }) });
    }
    // Do not turn input missed over an elevated window into a fictitious edge crossing.
    internal static bool InputIsContinuous(Point cached, Point observed, IEnumerable<Rectangle> screens)
        => screens.Any(screen => screen.Contains(cached) && screen.Contains(observed));
    internal static Point? MapMove(Route route, Point from, Point to)
    {
        var s = route.Source;
        if (!s.Contains(from)) return null;
        bool crossing = route.Edge switch
        {
            Edge.Left => to.X <= s.Left && to.X < from.X,
            Edge.Right => to.X >= s.Right - 1 && to.X > from.X,
            Edge.Top => to.Y <= s.Top && to.Y < from.Y,
            _ => to.Y >= s.Bottom - 1 && to.Y > from.Y
        };
        if (!crossing) return null;
        bool vertical = Transition.Vertical(route.Edge);
        double boundary = route.Edge switch { Edge.Left => s.Left, Edge.Right => s.Right - 1, Edge.Top => s.Top, _ => s.Bottom - 1 };
        double fraction = vertical ? (boundary - from.X) / (to.X - from.X) : (boundary - from.Y) / (to.Y - from.Y);
        double along = vertical ? from.Y + fraction * (to.Y - from.Y) - s.Top : from.X + fraction * (to.X - from.X) - s.Left;
        int start = route.Reverse ? route.Map.StartB : route.Map.StartA;
        int end = route.Reverse ? route.Map.EndB : route.Map.EndA;
        if (along < start || along > end)
            return new Point(Math.Clamp(to.X, s.Left, s.Right - 1), Math.Clamp(to.Y, s.Top, s.Bottom - 1));
        int mapped = (int)Math.Round(route.Map.Map(along, route.Reverse));
        var t = route.Target;
        return route.Edge switch
        {
            Edge.Left => new Point(t.Right - 2, t.Top + mapped),
            Edge.Right => new Point(t.Left + 1, t.Top + mapped),
            Edge.Top => new Point(t.Left + mapped, t.Bottom - 2),
            _ => new Point(t.Left + mapped, t.Top + 1)
        };
    }
    // Project a diagonal ray through the empty corner between two calibrated edges.
    // "along" runs parallel to the seam; depth grows from the seam into the target.
    private static bool CornerEntry(Route route, Point from, Point to, out Point landing, out double travel)
    {
        landing = default;
        travel = 0;
        var s = route.Source;
        if (!s.Contains(from) || (s.Contains(to) && to.X != s.Left && to.X != s.Right-1 &&
            to.Y != s.Top && to.Y != s.Bottom-1)) return false;
        return ProjectCorner(route, from, to.X-from.X, to.Y-from.Y, out landing, out travel);
    }

    internal static bool ProjectCorner(Route route, Point from, double dx, double dy, out Point landing, out double travel)
    {
        landing = default;
        travel = 0;
        var s = route.Source;
        var t = route.Target;
        bool vertical = Transition.Vertical(route.Edge);
        bool forward = route.Edge is Edge.Right or Edge.Bottom;
        int along = vertical ? from.Y-s.Top : from.X-s.Left;
        double lateral = vertical ? dy : dx;
        double normal = (vertical ? dx : dy) * (forward ? 1 : -1);
        if (normal <= 0 || lateral == 0) return false;
        int remaining = route.Edge switch { Edge.Left => from.X-s.Left, Edge.Right => s.Right-1-from.X,
            Edge.Top => from.Y-s.Top, _ => s.Bottom-1-from.Y };
        int sourceLast = (vertical ? s.Height : s.Width)-1;
        int targetLast = (vertical ? t.Height : t.Width)-1;
        double seamTime = remaining / (double)normal;
        double seam = along + lateral * seamTime;
        var map = route.Map;
        int start = route.Reverse ? map.StartB : map.StartA, end = route.Reverse ? map.EndB : map.EndA;
        int targetStart = route.Reverse ? map.StartA : map.StartB, targetEnd = route.Reverse ? map.EndA : map.EndB;
        double scale = (targetEnd-targetStart)/(double)(end-start);
        double position = targetStart + (seam-start)*scale;
        double depth = 0;
        travel = seamTime;
        if (seam < 0 || seam > sourceLast)
        {
            var range=seam<0?route.Before:route.After;
            if(range is { OnSource:false } && !range.Allows(position)) return false;
            // Leaving the narrow screen through its side toward the wider neighbor.
            int side = lateral < 0 ? 0 : sourceLast;
            if ((side-along)/(double)lateral > 1 || position < 0 || position > targetLast) return false;
        }
        else
        {
            // Leaving the wider screen outside the narrow screen's footprint.
            if (seamTime > 1) return false;
            bool before = position < 0;
            if (before ? lateral <= 0 : position <= targetLast || lateral >= 0)
                return false;
            var range=before?route.Before:route.After;
            if(range is { OnSource:true } && !range.Allows(seam)) return false;
            double side = before ? 0 : targetLast;
            double extraTime = (side-position)/(scale*lateral);
            depth = extraTime*normal*scale;
            if (depth > (vertical ? t.Width : t.Height)-1) return false;
            travel += extraTime;
            position = side;
        }
        int offset = (int)Math.Round(position);
        int inset = Math.Max(1,(int)Math.Round(depth));
        var entry = route.Edge switch {
            Edge.Left => new Point(t.Right-1-inset,t.Top+offset), Edge.Right => new Point(t.Left+inset,t.Top+offset),
            Edge.Top => new Point(t.Left+offset,t.Bottom-1-inset), _ => new Point(t.Left+offset,t.Top+inset)
        };
        landing = new Point(Math.Clamp(entry.X,t.Left+1,t.Right-2), Math.Clamp(entry.Y,t.Top+1,t.Bottom-2));
        return true;
    }

    internal static Route? SelectRoute(List<Route> routes, Point from, Point to, out Point? point, bool crossCorners = false)
    {
        Route? fallback = null;
        point = null;
        foreach (var route in routes)
        {
            if (MapMove(route, from, to) is not Point candidate) continue;
            if (route.Target.Contains(candidate))
            {
                point = candidate;
                return route;
            }
            if (fallback == null) { fallback = route; point = candidate; }
        }
        if (crossCorners)
        {
            double nearest = double.PositiveInfinity;
            foreach (var route in routes)
            {
                if (!CornerEntry(route, from, to, out var entry, out double travel) || travel >= nearest) continue;
                nearest = travel;
                point = entry;
                fallback = route;
            }
        }
        return fallback;
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message == (IntPtr)0x200 && warping && BridgeTrace.Detailed && traceWindow.Active && BridgeTrace.TakeDetailedSample())
        {
            try {
                var nested = Marshal.PtrToStructure<MouseData>(data);
                traceWindow.Add(new { sequence = ++traceSequence, timestamp = System.Diagnostics.Stopwatch.GetTimestamp(), decision = "pass_during_warp", raw = nested.Position, flags = nested.Flags, eventTime = nested.Time });
            } catch { }
        }
        if (code >= 0 && message == (IntPtr)0x200 && !warping)
        {
            try
            {
                var item = Marshal.PtrToStructure<MouseData>(data);
                var position = item.Position;
                if(PassRestrictedInput(ReadClip(),position))
                    return CallNextHookEx(handle,code,message,data);
                if(!BridgeTrace.Detailed && traceWindow.Active)traceWindow.Finish("automatic_diagnostics_complete",previous);
                bool tracing = BridgeTrace.Detailed && traceWindow.Begin(routes, previous, position, Environment.TickCount64) && BridgeTrace.TakeDetailedSample();
                long stamp = tracing ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var before = previous; var expectedBefore = expected;
                Route? selectedRoute = null; Point? mappedPoint = null;
                void Trace(string decision, Point? corrected = null, bool? moved = null)
                {
                    if (!tracing) return;
                    try
                    {
                    Point? observed = GetCursorPos(out var cursor) ? cursor : null;
                    traceWindow.Add(new {
                        sequence = ++traceSequence, timestamp = stamp, eventTime = item.Time, flags = item.Flags,
                        before, raw = item.Position, scaled = position, expectedBefore,
                        mappedPoint, corrected, observed, decision, moved,
                        route = selectedRoute is null ? null : new { selectedRoute.Map.A, selectedRoute.Map.B, selectedRoute.Edge, selectedRoute.Reverse },
                        gapProgress, settings.UsePhysicalGap, settings.OptimizeMouseSpeed,
                        elapsedMicroseconds = System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMicroseconds
                    });
                    var effective = decision == "suppress_absolute_input" ? before : moved == true && corrected.HasValue ? corrected.Value : item.Position;
                    var outcome = traceWindow.Outcome(effective, Environment.TickCount64);
                    if (outcome is not null) traceWindow.Finish(outcome, effective);
                    }
                    catch { /* Diagnostics must never disable or change mouse processing. */ }
                }
                if ((item.Flags & 1) != 0 && item.Extra == AbsoluteMouseInput.Tag)
                { Trace("pass_own_absolute_input"); expected = null; previous = position; return CallNextHookEx(handle, code, message, data); }
                if (expected == position) { Trace("pass_expected"); expected = null; previous = position; return CallNextHookEx(handle, code, message, data); }
                if ((item.Flags & 1) != 0) { RestoreGapCursor(); pendingGap = null; gapProgress = 0; Trace("pass_injected"); previous = position; return CallNextHookEx(handle, code, message, data); }
                var raw = position;
                bool observedValid=GetCursorPos(out var observed);
                if (!observedValid || !InputIsContinuous(previous, observed, displays.Select(display => display.Bounds)))
                {
                    RestoreGapCursor(); pendingGap = null; gapProgress = 0;
                    remainderX = remainderY = 0; expected = null;
                    BridgeTrace.Write("input_source_rebased", new { cached = previous, observed, raw });
                    Trace("pass_discontinuous_source");
                    previous = observedValid && !displays.Any(m=>m.Bounds.Contains(raw)) ? observed : raw;
                    return CallNextHookEx(handle, code, message, data);
                }
                var current = displays.FirstOrDefault(m => m.Bounds.Contains(previous));
                if (settings.OptimizeMouseSpeed && current is not null)
                {
                    var primary = displays.FirstOrDefault(m => m.Primary) ?? displays[0];
                    var size = speedSizes[current.DeviceName]; var reference = speedSizes[primary.DeviceName];
                    // Precision mode already scales Windows movement by monitor DPI.
                    // Remove only that extra scaling before matching physical density.
                    double manual = settings.MouseSpeedFactor(current.DeviceName);
                    if (current.DeviceName == primary.DeviceName && manual == 1) { remainderX = 0; remainderY = 0; }
                    else position = ScaleMove(previous, position,
                        manual * DesktopSpeedFactor(SpeedFactor(current.Bounds.Width, (decimal)size.Width, primary.Bounds.Width, (decimal)reference.Width), current.DpiX, primary.DpiX, windowsPointerPrecision),
                        manual * DesktopSpeedFactor(SpeedFactor(current.Bounds.Height, (decimal)size.Height, primary.Bounds.Height, (decimal)reference.Height), current.DpiY, primary.DpiY, windowsPointerPrecision), ref remainderX, ref remainderY);
                }
                Point? destinationPoint=ResolveMove(previous,position,out selectedRoute,out mappedPoint);
                if(destinationPoint is Point arrived && selectedRoute?.Target.Contains(arrived)==true)
                    remainderX=remainderY=0;
                if (destinationPoint is null && raw != position && current is not null)
                    destinationPoint = new Point(Math.Clamp(position.X, current.Bounds.Left, current.Bounds.Right - 1), Math.Clamp(position.Y, current.Bounds.Top, current.Bounds.Bottom - 1));
                if (destinationPoint is Point final)
                {
                    warping = true;
                    if (pendingGap is not null) gapVisibility ??= CursorRedraw.HideForGap();
                    bool moved = gapVisibility is null && selectedRoute is not null && selectedRoute.Target.Contains(final)
                        ? CursorRedraw.Move(final) : SetCursorPos(final.X, final.Y);
                    if (pendingGap is null || !moved) RestoreGapCursor();
                    if (!moved) { pendingGap = null; gapProgress = 0; BridgeTrace.ObserveFault("cursor_move_failed"); }
                    warping = false;
                    Trace(moved ? "suppress_and_warp" : "warp_failed_pass", final, moved);
                    if (moved) { previous = final; expected = final; return (IntPtr)1; }
                }
                else { if (pendingGap is null) RestoreGapCursor(); Trace("pass_unmapped"); }
                previous = displays.Any(m=>m.Bounds.Contains(raw)) ? raw : observed;
            }
            catch (Exception ex) { Fail(ex); }
        }
        return CallNextHookEx(handle, code, message, data);
    }
    public void Dispose() { RestoreGapCursor(); pendingGap = null; gapProgress = 0; traceWindow.Finish("engine_stopped_incomplete", previous); if (handle != IntPtr.Zero) { UnhookWindowsHookEx(handle); handle = IntPtr.Zero; } }
    private delegate IntPtr Hook(int code, IntPtr message, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct MouseData { public Point Position; public uint Mouse, Flags, Time; public UIntPtr Extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, Hook callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, [Out] int[] values, uint flags);
}

