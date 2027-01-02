using System.Text.Json;
namespace BlakiBridge;
internal static class InputContinuityCheck
{
 internal static void Run(string output)
 {
  var checks=new List<string>();
  void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);checks.Add(name);}
  var source=new Rectangle(1515,1440,1920,480);var target=new Rectangle(0,0,5120,1440);
  var screens=new[]{source,target,new Rectangle(-2560,0,2560,1600)};
  var map=new Transition{A="LIANLI",B="Odyssey",Side=Edge.Top,StartA=0,EndA=1919,StartB=2086,EndB=3029,SizeA=source.Size,SizeB=target.Size};
  var route=new MouseBridge.Route(source,target,Edge.Top,map,false);
  foreach(var observed in new[]{new Point(2600,79),new Point(2562,105)})
  {
   var stale=new Point(observed.X,1441);
   Check(MouseBridge.MapMove(route,stale,observed)?.Y==1438,"Legacy replay reproduces Y1438 for "+observed);
   Check(!MouseBridge.InputIsContinuous(stale,observed,screens),"Rejects stale LIANLI source "+observed);
   Check(MouseBridge.InputIsContinuous(observed,observed,screens),"Rebased next input resumes "+observed);
  }
  foreach(var edge in Enum.GetValues<Edge>())foreach(var origin in new[]{new Point(-2000,-1000),new Point(0,0),new Point(1515,1440)})
  {
   var a=new Rectangle(origin,new Size(100,100));var b=new Rectangle(origin.X+300,origin.Y+300,200,200);
   var m=new Transition{A="a",B="b",Side=edge,SizeA=a.Size,SizeB=b.Size,StartA=10,EndA=90,StartB=20,EndB=180};
   var r=new MouseBridge.Route(a,b,edge,m,false);var from=new Point(a.X+50,a.Y+50);
   var to=edge switch{Edge.Left=>new Point(a.Left-10,from.Y),Edge.Right=>new Point(a.Right+10,from.Y),Edge.Top=>new Point(from.X,a.Top-10),_=>new Point(from.X,a.Bottom+10)};
   var expected=edge switch{Edge.Left=>new Point(b.Right-2,b.Top+100),Edge.Right=>new Point(b.Left+1,b.Top+100),Edge.Top=>new Point(b.Left+100,b.Bottom-2),_=>new Point(b.Left+100,b.Top+1)};
   Check(MouseBridge.InputIsContinuous(from,from,new[]{a,b}) && MouseBridge.MapMove(r,from,to)==expected,"Normal crossing "+edge+" "+origin);
   Check(!MouseBridge.InputIsContinuous(from,new Point(b.Left+100,b.Top+100),new[]{a,b}),"Reject skipped source "+edge+" "+origin);
  }
  foreach (var edge in Enum.GetValues<Edge>())
  {
   bool vertical = Transition.Vertical(edge);
   var small = new Rectangle(-300,-300,100,100);
   var wide = new Rectangle(200,200,vertical ? 100 : 300,vertical ? 300 : 100);
   var pair = new Transition { A="small", B="wide", Side=edge, SizeA=small.Size, SizeB=wide.Size,
       StartA=0, EndA=99, StartB=100, EndB=199 };
   var outward = new MouseBridge.Route(small,wide,edge,pair,false);
   var inward = new MouseBridge.Route(wide,small,Transition.Opposite(edge),pair,true);
   // Position in source pixels, measured along the seam and inward from it.
   Point P(MouseBridge.Route r,int along,int depth) => r.Edge switch {
       Edge.Top => new(r.Source.Left+along,r.Source.Top+depth), Edge.Bottom => new(r.Source.Left+along,r.Source.Bottom-1-depth),
       Edge.Left => new(r.Source.Left+depth,r.Source.Top+along), _ => new(r.Source.Right-1-depth,r.Source.Top+along) };
   foreach (int sign in new[]{-1,1})
   {
    int tip=sign<0?0:99;
    Point a=P(outward,tip-sign*2,40), b=P(outward,tip,39);
    Check(MouseBridge.SelectRoute([outward],a,b,out var hit,true)==outward && hit==P(inward,100+tip+sign*78,1),"Diagonal out "+edge+sign);
    Check(MouseBridge.SelectRoute([outward],a,b,out hit)==null,"Default side stays unchanged "+edge+sign);
    a=P(inward,100+tip+sign*80,1); b=P(inward,100+tip+sign*78,0);
    Check(MouseBridge.SelectRoute([inward],a,b,out hit,true)==inward && hit==P(outward,tip-sign,39),"Diagonal return "+edge+sign);
    MouseBridge.SelectRoute([inward],a,b,out hit);
    Check(hit is Point held && wide.Contains(held),"Default holds at seam "+edge+sign);
    MouseBridge.SelectRoute([inward],a,P(inward,100+tip+sign*82,0),out hit,true);
    Check(hit is Point away && wide.Contains(away),"Moving away stays on screen "+edge+sign);
   }
  }
  foreach (Edge side in Enum.GetValues<Edge>())
  {
   // Two narrower neighbors on one edge. Both can be diagonal candidates in the gap.
   bool vertical=Transition.Vertical(side);
   var big=new Rectangle(-240,-240,240,240);
   var routes=new List<MouseBridge.Route>();
   foreach(int start in new[]{20,156})
   {
    var neighbor=new Rectangle(500+start*3,300,vertical?60:70,vertical?70:60);
    var m=new Transition { A="big", B=start.ToString(), SizeA=big.Size, SizeB=neighbor.Size, Side=side,
        StartA=start,EndA=start+65,StartB=2,EndB=67 };
    routes.Add(new(big,neighbor,side,m,false));
   }
   void Verify(List<MouseBridge.Route> candidates,Edge border)
   {
    var guide=new CornerGuideEdge(candidates.ToArray(),border);
    for(int pixel=0;pixel<=guide.Last;pixel++)
    {
     var origin=guide.Origin(pixel);
     var windows=guide.WindowsAt(pixel);
     foreach(var candidate in candidates)
      if(guide.Spans.Any(s=>s.Route==candidate && pixel>=s.Start && pixel<=s.End)!=windows.Any(w=>w.Route==candidate))
       throw new InvalidOperationException("Span differs from hover at "+border+pixel);
     foreach(int lateral in new[]{-11,-5,-2,1,3,7,13})
     {
      const int normal=3;
      var angle=Math.Atan2(lateral,normal);
      if(windows.Any(w=>Math.Min(Math.Abs(angle-w.Low),Math.Abs(angle-w.High))<1e-9))continue;
      var (dx,dy)=guide.Direction(angle);
      var length=Math.Sqrt(lateral*lateral+normal*normal);
      var to=new Point(origin.X+(int)Math.Round(dx*length),origin.Y+(int)Math.Round(dy*length));
      // A finite hardware event reaching another source edge is a different exit point.
      int after=pixel+lateral;
      if(after<=0 || after>=guide.Last || pixel==0 || pixel==guide.Last)continue;
      var selected=MouseBridge.SelectRoute(candidates,origin,to,out var point,true);
      var direct=candidates.Any(r=>MouseBridge.MapMove(r,origin,to) is Point p && r.Target.Contains(p));
      var expected=direct || point==null || selected==null || !selected.Target.Contains(point.Value) ? null : selected;
      if(windows.FirstOrDefault(w=>angle>w.Low && angle<w.High).Route!=expected)
       throw new InvalidOperationException("Direction differs from cursor at "+border+pixel+" slope "+lateral);
     }
    }
   }
   foreach(var border in Enum.GetValues<Edge>())
   {
    Verify(routes,border);
    var r=routes[0];
    Verify([new(r.Target,r.Source,Transition.Opposite(r.Edge),r.Map,true)],border);
   }
   Check(true,"Edge coverage, shared-edge priority and direction bounds "+side);
  }
  // Replay the calibrated 1920x480 panel beneath the 5120x1440 monitor.
  MonitorModel ScreenModel(string id, Rectangle bounds, bool primary) => new() {
      DeviceName=id,Bounds=bounds,WorkingArea=bounds,Primary=primary,DpiX=96,DpiY=96,
      WidthMm=primary?1200:276,HeightMm=primary?338:69,PhysicalSizeReported=true };
  var devices=new[]{ScreenModel(map.A,source,false),ScreenModel(map.B,target,true)};
  string pairKey=GapSettings.Key(map.A,map.B);
  foreach(bool reverse in new[]{false,true})
  foreach(int side in new[]{-1,0,1})
  foreach(bool useGap in new[]{false,true})
  {
      var config=new BridgeConfig {UsePhysicalGap=useGap,CornerCrossing=side!=0,
          DiagramWidths=new(){[map.A]=276.24683f}, Gaps=new(){[pairKey]=new(){EdgeDistanceMm=30}}};
      var start=reverse
          ? new Point(side<0?2000:side>0?3100:2500,target.Bottom-2)
          : new Point(side<0?source.Left+1:side>0?source.Right-2:source.Left+900,
                      side==0?source.Top+1:source.Bottom-80);
      var delta=new Size((reverse?-1:1)*side*8,reverse?4:-4);
      var dest=reverse?source:target;
      if(!reverse && side!=0)
      {
          // The old 2:1 outward ray exceeds the 45-degree default on this panel.
          using var automatic=new MouseBridge([map],devices,config);
          automatic.ResolveMove(start,start+delta,out _,out var blocked);
          Check(blocked==null || !dest.Contains(blocked.Value),"Automatic limit rejects distant ray "+(side,useGap));
          automatic.ResolveMove(start,start+new Size(side*4,-4),out _,out var diagonal);
          Check(diagonal.HasValue && dest.Contains(diagonal.Value),"Automatic limit allows 45 degrees "+(side,useGap));
          var limited=MouseBridge.WithLimits(route,devices[0],devices[1],config.CornerLimits);
          config.CornerLimits[(side<0?limited.Before:limited.After)!.Key]=1;
      }
      using var engine=new MouseBridge([map],devices,config);
      var first=engine.ResolveMove(start,start+delta,out var active,out var intended);
      Check(active!=null && intended.HasValue && dest.Contains(intended.Value),"Real layout selects destination "+(reverse,side,useGap));
      if(!useGap){Check(first==intended,"No gap remains immediate");continue;}
      var held=first!.Value;
      Check(active!.Source.Contains(held),"Holds on source while crossing gap");
      var motion=engine.ResolveMove(held,held+new Size(0,-delta.Height),out _,out _);
      Check(motion==null || !dest.Contains(motion.Value),"Reversal cancels pending crossing");
      held=engine.ResolveMove(start,start+delta,out _,out intended)!.Value;
      int steps=0;
      while(!dest.Contains(held) && steps<1000)
      {
          // Sensor reports one axis at a time; this must not restart the gap.
          held=engine.ResolveMove(held,held+new Size(delta.Width,0),out _,out _)!.Value;
          held=engine.ResolveMove(held,held+new Size(0,delta.Height),out _,out _)!.Value;
          steps++;
      }
      var height=DisplaySizing.Resolve(devices[reverse?1:0],config.DiagramWidths,config.Measurements).Height;
      double pixels=30*active.Source.Height/height;
      Check(held==intended && Math.Abs(steps*4-pixels)<=5,"30 mm paid once with alternating input "+(reverse,side));
  }
  File.WriteAllText(output,JsonSerializer.Serialize(new{passed=true,checks}));
 }
}
