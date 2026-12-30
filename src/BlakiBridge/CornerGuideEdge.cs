namespace BlakiBridge;

// Coordinates here are source-monitor pixels. Normal points out of the hovered edge.
internal sealed class CornerGuideEdge
{
    internal readonly record struct Window(MouseBridge.Route Route, double Low, double High);
    internal readonly record struct Span(MouseBridge.Route Route, int Start, int End);
    private readonly record struct Vertex(double Along, double Normal);
    internal IReadOnlyList<int> Cuts { get; }
    private readonly MouseBridge.Route[] routes;
    private readonly List<Vertex> vertices = new();
    internal readonly List<Span> Spans = new();
    internal readonly Edge Side;
    internal readonly Rectangle Source;
    internal int Last => (Transition.Vertical(Side) ? Source.Height : Source.Width) - 1;

    internal CornerGuideEdge(MouseBridge.Route[] routes, Edge side)
    {
        this.routes = routes;
        Side = side;
        Source = routes[0].Source;
        var xs = new HashSet<double>();
        var ys = new HashSet<double>();
        var cuts = new SortedSet<int> { 0, Last + 1 };
        void Split(double value)
        {
            if (!double.IsFinite(value) || value < -1 || value > Last+1) return;
            int lower = (int)Math.Floor(value);
            cuts.Add(Math.Clamp(lower,0,Last+1));
            cuts.Add(Math.Clamp(lower+1,0,Last+1));
        }
        foreach (var r in routes)
        {
            bool vertical = Transition.Vertical(r.Edge);
            var m = r.Map;
            int a = r.Reverse ? m.StartB : m.StartA, b = r.Reverse ? m.EndB : m.EndA;
            int c = r.Reverse ? m.StartA : m.StartB, d = r.Reverse ? m.EndA : m.EndB;
            double ratio = (b-a)/(double)(d-c);
            int targetLast = (vertical ? r.Target.Height : r.Target.Width)-1;
            double near = a-c*ratio, far = a+(targetLast-c)*ratio;
            double depth = ((vertical ? r.Target.Width : r.Target.Height)-1)*ratio;
            var origin = r.Edge switch {
                Edge.Right => new Point(Source.Width-1,0), Edge.Bottom => new Point(0,Source.Height-1), _ => Point.Empty };
            double sign = r.Edge is Edge.Left or Edge.Top ? -1 : 1;
            foreach (var u in new[]{near,far,0d,(vertical ? Source.Height : Source.Width)-1d})
            foreach (var n in new[]{0d,depth})
            {
                xs.Add(origin.X+(vertical ? n*sign : u));
                ys.Add(origin.Y+(vertical ? u : n*sign));
            }
            if (side == r.Edge) { Split(a); Split(b); }
        }
        // Rays through vertices and border intersections partition the angles into
        // intervals with a constant first hit, including partly occluded neighbors.
        foreach (double x in xs)
        foreach (double y in ys)
        {
            var v = side switch {
                Edge.Left => new Vertex(y,-x), Edge.Right => new Vertex(y,x-Source.Width+1),
                Edge.Top => new Vertex(x,-y), _ => new Vertex(x,y-Source.Height+1) };
            if (v.Normal >= 0) vertices.Add(v);
        }
        Split(0); Split(Last);
        for(int i=0;i<vertices.Count;i++)
        {
            var a=vertices[i];
            if(a.Normal==0) Split(a.Along);
            for(int j=0;j<i;j++)
            {
                var b=vertices[j];
                if(a.Normal!=b.Normal) Split(a.Along-a.Normal*(b.Along-a.Along)/(b.Normal-a.Normal));
            }
        }
        var points=cuts.ToArray();
        Cuts=points;
        var spans=new Dictionary<MouseBridge.Route,List<Span>>();
        for(int i=1;i<points.Length;i++)
        {
            int start=points[i-1], end=points[i]-1;
            foreach(var route in WindowsAt(start+(end-start)/2).Select(w=>w.Route).Distinct())
            {
                if(!spans.TryGetValue(route,out var runs)) spans.Add(route,runs=new());
                if(runs.Count>0 && runs[^1].End==start-1) runs[^1]=runs[^1] with {End=end};
                else runs.Add(new(route,start,end));
            }
        }
        foreach(var runs in spans.Values) Spans.AddRange(runs);
    }

    internal Point Origin(int along) => Side switch {
        Edge.Left => new(Source.Left,Source.Top+along), Edge.Right => new(Source.Right-1,Source.Top+along),
        Edge.Top => new(Source.Left+along,Source.Top), _ => new(Source.Left+along,Source.Bottom-1) };

    internal (double X,double Y) Direction(double angle)
    {
        double u=Math.Sin(angle), n=Math.Cos(angle);
        return Side switch { Edge.Left => (-n,u), Edge.Right => (n,u), Edge.Top => (u,-n), _ => (u,n) };
    }

    internal List<Window> WindowsAt(int along)
    {
        var windows=new List<Window>();
        var origin=Origin(along);
        var angles=new SortedSet<double>{-Math.PI/2,0,Math.PI/2};
        foreach(var v in vertices) angles.Add(Math.Atan2(v.Along-along,v.Normal));
        double low=angles.Min;
        foreach(double high in angles)
        {
            if(high-low<1e-12) continue;
            var (dx,dy)=Direction((low+high)/2);
            MouseBridge.Route? winner=null;
            double first=double.PositiveInfinity;
            foreach(var r in routes)
            {
                bool direct=r.Edge switch {
                    Edge.Left => origin.X==Source.Left && dx<0, Edge.Right => origin.X==Source.Right-1 && dx>0,
                    Edge.Top => origin.Y==Source.Top && dy<0, _ => origin.Y==Source.Bottom-1 && dy>0 };
                int u=Transition.Vertical(r.Edge)?origin.Y-Source.Top:origin.X-Source.Left;
                if(direct && u>=(r.Reverse?r.Map.StartB:r.Map.StartA) && u<=(r.Reverse?r.Map.EndB:r.Map.EndA))
                { winner=null; break; }
                // A sub-pixel step probes departure at this edge, independent of mouse speed.
                if(MouseBridge.ProjectCorner(r,origin,dx*.25,dy*.25,out _,out double travel) && travel<first)
                { first=travel;winner=r; }
            }
            if(winner!=null)
            {
                if(windows.Count>0 && windows[^1].Route==winner && windows[^1].High==low)
                    windows[^1]=windows[^1] with {High=high};
                else windows.Add(new(winner,low,high));
            }
            low=high;
        }
        return windows;
    }
}

