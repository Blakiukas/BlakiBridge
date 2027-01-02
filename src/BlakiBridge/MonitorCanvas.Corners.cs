using System.Drawing.Drawing2D;

namespace BlakiBridge;

public sealed partial class MonitorCanvas
{
    private readonly record struct OutlinePoint(int Screen, Point Pixel);
    private readonly List<OutlinePoint[]> passages = new();
    private readonly List<(OutlinePoint[] Points, Edge Side)> directPassages = new();
    private readonly HashSet<(int,int)> cornerPairs = new();
    private bool showOutline;
    internal Dictionary<string,double> Limits = new();
    internal event Action<string,double?>? CornerChanged;
    private sealed record HandleSpec(MouseBridge.CornerRange Range,int Wide,int Narrow,Edge Side);
    private readonly Dictionary<string,HandleSpec> specs=new();
    private readonly List<(HandleSpec Spec,PointF Center)> grips=new();
    private HandleSpec? activeGrip;
    private double previewFraction;
    private Point gripDown;
    private bool gripMoved;

    private bool StartGrip(Point at, int clicks)
    {
        float radius=10f*DeviceDpi/96;
        foreach(var grip in grips.OrderBy(g=>Math.Pow(at.X-g.Center.X,2)+Math.Pow(at.Y-g.Center.Y,2)))
        {
            if(Math.Pow(at.X-grip.Center.X,2)+Math.Pow(at.Y-grip.Center.Y,2)>radius*radius) break;
            if(clicks==2)
            {
                string key=grip.Spec.Range.Key;
                if(Limits.ContainsKey(key)) CornerChanged?.Invoke(key,null);
                return true;
            }
            activeGrip=grip.Spec;
            gripDown=at;
            gripMoved=false;
            previewFraction=Limits.GetValueOrDefault(activeGrip.Range.Key,activeGrip.Range.AutomaticFraction);
            Capture=true;
            return true;
        }
        return false;
    }

    private void DragGrip(Point at)
    {
        if(activeGrip is not { } grip) return;
        if(!gripMoved && Math.Abs(at.X-gripDown.X)+Math.Abs(at.Y-gripDown.Y)<4) return;
        gripMoved=true;
        var rect=_rects[grip.Wide];
        bool vertical=Transition.Vertical(grip.Side);
        var bounds=Monitors[grip.Wide].Bounds;
        double u=vertical?(at.Y-rect.Top)*(bounds.Height-1d)/rect.Height
                         :(at.X-rect.Left)*(bounds.Width-1d)/rect.Width;
        var range=grip.Range;
        previewFraction=Math.Clamp((Math.Round(u)-range.Start)/(range.End-range.Start),0,1);
        Invalidate();
    }

    private void FinishGrip(Point at)
    {
        if(activeGrip is not { } grip) return;
        DragGrip(at);
        activeGrip=null;
        Capture=false;
        if(gripMoved && at!=gripDown && previewFraction!=Limits.GetValueOrDefault(grip.Range.Key,grip.Range.AutomaticFraction))
            CornerChanged?.Invoke(grip.Range.Key,previewFraction);
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if(!Capture && activeGrip!=null){activeGrip=null;Invalidate();}
        base.OnMouseCaptureChanged(e);
    }

    internal void SetCornerGuides(bool enabled, IReadOnlyList<Transition> maps, IReadOnlyList<MonitorModel> monitors, bool corners=false)
    {
        showOutline=enabled;
        grips.Clear();
        specs.Clear();
        if(activeGrip!=null){activeGrip=null;Capture=false;}
        passages.Clear();
        cornerPairs.Clear();
        directPassages.Clear();
        if(enabled)
        {
            var routes=MouseBridge.BuildRoutes(maps,monitors).ToArray();
            int Index(Rectangle bounds) => monitors.ToList().FindIndex(m=>m.Bounds==bounds);
            foreach(var group in routes.GroupBy(r=>r.Source))
            {
                var outgoing=group.ToArray();
                int source=Index(group.Key);
                foreach(var side in Enum.GetValues<Edge>())
                {
                    var direct=outgoing.Where(r=>r.Edge==side).ToArray();
                    int Start(MouseBridge.Route r)=>r.Reverse?r.Map.StartB:r.Map.StartA;
                    int End(MouseBridge.Route r)=>r.Reverse?r.Map.EndB:r.Map.EndA;
                    var cuts=direct.SelectMany(r=>new[]{Start(r),End(r)+1}).Distinct().Order().ToArray();
                    for(int i=1;i<cuts.Length;i++)
                    {
                        int a=cuts[i-1], b=cuts[i]-1;
                        var r=direct.FirstOrDefault(r=>Start(r)<=a && End(r)>=a);
                        if(r==null) continue;
                        var target=Index(r.Target);
                        var opposite=Transition.Opposite(side);
                        directPassages.Add(([new(source,Border(r.Source,side,a)),new(source,Border(r.Source,side,b)),
                            new(target,Border(r.Target,opposite,(int)Math.Round(r.Map.Map(a,r.Reverse)))),
                            new(target,Border(r.Target,opposite,(int)Math.Round(r.Map.Map(b,r.Reverse))))],side));
                    }
                    if(!corners) continue;
                    var edge=new CornerGuideEdge(outgoing,side);
                    foreach(var span in edge.Spans.Where(span=>span.Route.Edge==side))
                    {
                        var route=span.Route;
                        foreach(var range in new[]{route.Before,route.After})
                        {
                            if(range is not {OnSource:true}) continue;
                            if(range.End==0 ? span.Start>=range.Start : span.End<=range.Start) continue;
                            specs[range.Key]=new(range,source,Index(route.Target),side);
                        }
                    }
                    for(int i=1;i<edge.Cuts.Count;i++)
                    {
                        int a=edge.Cuts[i-1], b=edge.Cuts[i]-1;
                        // Cuts partition this edge at changes of visibility and route priority.
                        var strips=new Dictionary<(MouseBridge.Route,int),List<OutlinePoint>>();
                        foreach(int pixel in new[]{a,a+(b-a)/2,b}.Distinct())
                        {
                            var origin=edge.Origin(pixel);
                            foreach(var windows in edge.WindowsAt(pixel).GroupBy(w=>w.Route))
                            {
                                int n=0;
                                foreach(var w in windows)
                                {
                                    var key=(w.Route,n++);
                                    if(!strips.TryGetValue(key,out var points)) strips.Add(key,points=new());
                                    points.Add(new(source,origin));
                                    foreach(var limit in new[]{w.Low,w.High})
                                    {
                                        var (dx,dy)=edge.Direction(limit+((w.Low+w.High)/2-limit)*1e-7);
                                        if(MouseBridge.ProjectCorner(w.Route,origin,dx*.25,dy*.25,out var landing,out _))
                                            points.Add(new(Index(w.Route.Target),landing));
                                    }
                                }
                            }
                        }
                        foreach(var (key,points) in strips)
                        {
                            int target=Index(key.Item1.Target);
                            cornerPairs.Add((Math.Min(source,target),Math.Max(source,target)));
                            passages.Add(points.Distinct().ToArray());
                        }
                    }
                }
            }
        }
        Invalidate();
    }

    private static Point Border(Rectangle bounds,Edge side,int along) => side switch {
        Edge.Top => new(bounds.Left+along,bounds.Top), Edge.Bottom => new(bounds.Left+along,bounds.Bottom-1),
        Edge.Left => new(bounds.Left,bounds.Top+along), _ => new(bounds.Right-1,bounds.Top+along) };

    private static PointF[] Hull(IEnumerable<PointF> points)
    {
        var sorted=points.Distinct().OrderBy(p=>p.X).ThenBy(p=>p.Y).ToArray();
        if(sorted.Length<3) return sorted;
        var ring=new List<PointF>();
        void Add(PointF p,int floor)
        {
            while(ring.Count>=floor+2)
            {
                var a=ring[^2]; var b=ring[^1];
                if((b.X-a.X)*(p.Y-a.Y)>(b.Y-a.Y)*(p.X-a.X)) break;
                ring.RemoveAt(ring.Count-1);
            }
            ring.Add(p);
        }
        foreach(var p in sorted) Add(p,0);
        int last=ring.Count-1;
        for(int i=sorted.Length-2;i>=0;i--) Add(sorted[i],last);
        ring.RemoveAt(ring.Count-1);
        return ring.ToArray();
    }

    private void PaintCornerGuides(Graphics g)
    {
        if(!showOutline || _rects.Count==0) return;
        using var path=new GraphicsPath(FillMode.Winding);
        int margin=Math.Max(2,(int)Math.Ceiling(2*DeviceDpi/96f));
        Rectangle Exterior(int screen) => Rectangle.Inflate(CaseBounds[screen],margin,margin);
        foreach(int index in CaseBounds.Keys) path.AddRectangle(Exterior(index));
        PointF Diagram(OutlinePoint p)
        {
            var r=Exterior(p.Screen); var bounds=Monitors[p.Screen].Bounds;
            return new(r.Left+(p.Pixel.X-bounds.Left)*(float)r.Width/Math.Max(1,bounds.Width-1),
                r.Top+(p.Pixel.Y-bounds.Top)*(float)r.Height/Math.Max(1,bounds.Height-1));
        }
        foreach(var (points,side) in directPassages)
        {
            bool sideways=Transition.Vertical(side);
            var a=Diagram(points[0]); var b=Diagram(points[1]);
            var c=Diagram(points[2]); var d=Diagram(points[3]);
            float Along(PointF p)=>sideways?p.Y:p.X;
            float Normal(PointF p)=>sideways?p.X:p.Y;
            void Strip(float n1,float n2,float lo,float hi)
            {
                if(n1==n2 || hi<=lo) return;
                float start=Math.Min(n1,n2), end=Math.Max(n1,n2);
                path.AddRectangle(sideways ? RectangleF.FromLTRB(start,lo,end,hi) : RectangleF.FromLTRB(lo,start,hi,end));
            }
            var source=Exterior(points[0].Screen); var target=Exterior(points[2].Screen);
            float overlapStart=sideways?Math.Max(source.Top,target.Top):Math.Max(source.Left,target.Left);
            float overlapEnd=sideways?Math.Min(source.Bottom,target.Bottom):Math.Min(source.Right,target.Right);
            // A direct opening crosses the bezel gap at right angles. A fully covered
            // smaller display uses its complete outer edge, including its two bezels.
            float lo=Math.Max(overlapStart,Math.Min(Along(a),Along(c)));
            float hi=Math.Min(overlapEnd,Math.Max(Along(b),Along(d)));
            if(hi>lo)
            {
                Strip(Normal(a),Normal(c),lo,hi);
                // Calibration can be offset from the drawn bezel after a drag. Join the
                // calibrated endpoints to the straight opening for this same pair.
                int first=points[0].Screen,last=points[2].Screen;
                if(cornerPairs.Contains((Math.Min(first,last),Math.Max(first,last))))
                {
                    PointF At(float n,float u)=>sideways?new(n,u):new(u,n);
                    var opening=Hull([a,b,c,d,At(Normal(a),lo),At(Normal(a),hi),
                        At(Normal(c),lo),At(Normal(c),hi)]);
                    if(opening.Length>=3) path.AddPolygon(opening);
                }
            }
            else
            {
                float middle=(Normal(a)+Normal(c))/2;
                Strip(Normal(a),middle,Along(a),Along(b));
                Strip(middle,Normal(c),Along(c),Along(d));
                Strip(middle-.5f,middle+.5f,Math.Min(Along(a),Along(c)),Math.Max(Along(b),Along(d)));
            }
        }
        grips.Clear();
        var ranges=new List<(HandleSpec Grip,double Limit)>();
        foreach(var grip in specs.Values)
        {
            var range=grip.Range;
            double fraction=activeGrip==grip?previewFraction:Limits.GetValueOrDefault(range.Key,range.AutomaticFraction);
            double limit=range.Start+Math.Clamp(fraction,0,1)*(range.End-range.Start);
            ranges.Add((grip,limit));
            var wide=Exterior(grip.Wide);
            bool vertical=Transition.Vertical(grip.Side);
            float n=grip.Side switch {Edge.Top=>wide.Top,Edge.Bottom=>wide.Bottom,Edge.Left=>wide.Left,_=>wide.Right};
            var lit=_rects[grip.Wide];
            var native=Monitors[grip.Wide].Bounds;
            float u=vertical?lit.Top+(float)limit*lit.Height/(native.Height-1)
                            :lit.Left+(float)limit*lit.Width/(native.Width-1);
            var tip=vertical?new PointF(n,u):new PointF(u,n);
            grips.Add((grip,tip));
        }
        foreach(var patch in passages)
        {
            if(patch.Any(p=>!_rects.ContainsKey(p.Screen))) continue;
            var projected=patch.Select(Diagram).ToArray();
            bool hidden=false;
            foreach(var (grip,limit) in ranges)
            {
                if(limit==grip.Range.End || !patch.Any(p=>p.Screen==grip.Narrow)) continue;
                bool vertical=Transition.Vertical(grip.Side);
                var bounds=Monitors[grip.Wide].Bounds;
                var rect=_rects[grip.Wide];
                for(int i=0;i<patch.Length;i++)
                {
                    var p=patch[i];
                    if(p.Screen!=grip.Wide) continue;
                    int along=vertical?p.Pixel.Y-bounds.Top:p.Pixel.X-bounds.Left;
                    if(grip.Range.End==0 ? along>=limit : along<=limit) continue;
                    if(limit==grip.Range.Start){hidden=true;break;}
                    if(vertical) projected[i].Y=rect.Top+(float)limit*rect.Height/(bounds.Height-1);
                    else projected[i].X=rect.Left+(float)limit*rect.Width/(bounds.Width-1);
                }
            }
            if(hidden) continue;
            var hull=Hull(projected);
            if(hull.Length>=3) path.AddPolygon(hull);
        }
        // Clip the interior of the combined footprint so shared edges disappear.
        var state=g.Save();
        using var area=new Region(path);
        // Absorb subpixel seams where separately rounded route polygons meet.
        using var seam=new Pen(Color.Black,1.5f){LineJoin=LineJoin.Round};
        using var rims=(GraphicsPath)path.Clone();
        rims.Widen(seam);
        area.Union(rims);
        g.ExcludeClip(area);
        using var pen=new Pen(Color.FromArgb(0,205,255),4f*DeviceDpi/96f+1.5f){LineJoin=LineJoin.Bevel};
        g.DrawPath(pen,path);
        g.Restore(state);
        float radius=5f*DeviceDpi/96;
        using var fill=new SolidBrush(pen.Color);
        using var rim=new Pen(AppTheme.Background,Math.Max(1,radius/3));
        foreach(var (grip,center) in grips)
        {
            var dot=new RectangleF(center.X-radius,center.Y-radius,2*radius,2*radius);
            g.FillEllipse(grip==activeGrip?Brushes.White:fill,dot);
            g.DrawEllipse(rim,dot);
        }
    }
}




