using System;
using System.Collections.Generic;
namespace NetView {
 class TestMetrics {
  static Probe P(long t){return new Probe{Ms=Math.Abs(t),Good=t>=0,Reached=t>=0};}
  static Metric R(params Probe[] a){return Metric.Read(a,false,DateTime.UtcNow);}
  static void Check(bool b,string text){if(!b)throw new Exception(text);Console.WriteLine("PASS "+text);}
  static void Main(){
   Check(R().Pending,"cold start");
   Check(R(P(200)).Spread=="—","one sample");
   Check(R(P(120),P(180),P(100)).Spread=="70","variation");
   Check(R(P(100),P(-1),P(200)).Spread=="—","no gap bridging");
   Check(R(P(100),P(-1)).Loss=="50%","failure fraction");
   Check(R(P(-1),P(-1)).Level==1,"transient");
   var x=R(P(-1),P(-1),P(-1));Check(x.Level==2,"persistent");
   Check(R(P(-1),P(200)).Recovered,"recovery");
   var forbidden=R(new Probe{Reached=true,Detail="HTTP 403"});
   Check(forbidden.Loss=="0%"&&forbidden.Now=="HTTP 403","403 is response");
   Check(R(P(1100),P(1500),P(1400)).Slow,"sustained slow response");
   Check(R(new Probe{Time=DateTime.UtcNow.AddMinutes(-2)}).Pending,"stale");
   var d=new Dictionary<string,Metric>{{"网关",R(P(1))},{"直连",R(P(120))},{"a",x},{"b",x}};
   Check(Metric.Summary(d).Contains("代理"),"proxy triage");
   d["直连"]=x;Check(Metric.Summary(d).Contains("先查网络"),"network triage");
   var s=new State();s.Add("a",P(99),0);s.Reset();s.Add("a",P(60),0);
   Check(s.Rows.Count==0,"late result dropped");
   s.Add("a",new Probe{Time=DateTime.UtcNow.AddMinutes(-11)},1);
   Check(s.Rows["a"].Read(false).Pending,"expiry");
   Check(Metric.Median(new[]{P(90),P(120),P(-1)})==105,"median excludes failures");
   Check(R(P(100),P(100),P(100),P(100),P(100),P(100),P(400),P(420),P(410)).Slow,"relative slowdown");
   Check(!R(P(100),P(100),P(100),P(100),P(100),P(100),P(110),P(120),P(410)).Slow,"single spike");
   var u=new State();u.Select("A");u.Add("网关",P(1),u.Epoch);
   for(int i=0;i<5;i++)u.Add("GitHub",P(400),u.Epoch);
   u.Select("A");Check(u.Rows.ContainsKey("GitHub")&&u.Epoch==1,"same route");
   u.Select("B");Check(u.Rows.ContainsKey("网关")&&!u.Rows.ContainsKey("GitHub"),"retain controls");
   u.Add("GitHub",P(200),u.Epoch);Check(u.Report().Contains("各需"),"small sample");
   for(int i=0;i<4;i++)u.Add("GitHub",P(200),u.Epoch);
   Check(u.Report().Contains("-50%"),"switch comparison");
   Check(u.Trend().Contains("300 ms"),"hour aggregate");
   u.Reset();Check(u.Before.Count==0,"network separation");
  }
 }
}
