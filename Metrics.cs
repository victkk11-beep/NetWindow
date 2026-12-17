using System;
using System.Collections.Generic;
using System.Linq;
namespace NetView {
    sealed class Metric {
        public string Now="—", Spread="—", Loss="—", Reason="采样中";
        public int A,B,C,Level;
        public bool Pending=true, NoResponse, Slow,Recovered;
        public static double Median(Probe[] a){
            var v=a.Where(p=>p.Good).Select(p=>(double)p.Ms).OrderBy(x=>x).ToArray();
            return v.Length==0?-1:(v[(v.Length-1)/2]+v[v.Length/2])/2;
        }
        public static string Stats(Probe[] a){
            var x=Median(a);return (x<0?"—":Math.Round(x)+" ms")+" / "+a.Count(p=>!p.Reached)+" / "+a.Length;
        }
        public static Metric Read(Probe[] a,bool gateway,DateTime utc){
            var m=new Metric();
            if(a.Length==0)return m;
            var last=a.Last();
            if((utc-last.Time).TotalSeconds>(gateway?15:75)){m.Reason="数据过期";m.Now="过期";m.Level=m.A=1;return m;}
            m.Pending=false;
            int misses=a.Count(p=>!p.Reached);
            double pct=100.0*misses/a.Length;
            m.Loss=misses==0?"0%":pct.ToString("0.#")+"%";
            if(misses>0)m.C=1;
            var diffs=new List<double>();
            for(int i=1;i<a.Length;i++)if(a[i].Good&&a[i-1].Good)diffs.Add(Math.Abs(a[i].Ms-a[i-1].Ms));
            if(diffs.Count>0){
                var j=diffs.Average();m.Spread=Math.Round(j).ToString();
                if(diffs.Count>=3&&j>=(gateway?15:150))m.B=1;
            }
            int n=a.Reverse().TakeWhile(p=>!p.Reached).Count();
            if(n>0){
                m.NoResponse=true;m.Now="无响应";m.A=m.C=n>=3?2:1;
                m.Reason=gateway?"无回包 · 可能禁 ping":"连续 "+n+" 次无响应";
            }else if(!last.Good){m.Now=last.Detail;m.A=1;m.Reason=last.Detail+" · 已收到响应";}
            else{
                m.Now=last.Ms.ToString();long limit=gateway?50:1000;
                var history=a.Take(Math.Max(0,a.Length-3)).Where(p=>p.Good).ToArray();
                double baseline=Median(history);
                bool relative=!gateway&&history.Length>=6&&baseline>0&&a.Reverse().Take(3).All(p=>p.Good&&p.Ms>=Math.Max(baseline*2,baseline+250));
                m.Slow=relative||a.Length>=3&&a.Reverse().Take(3).All(p=>p.Good&&p.Ms>=limit);
                if(relative||last.Ms>=limit)m.A=1;
                m.Recovered=a.Length>=2&&!a[a.Length-2].Good;
                m.Reason=relative?"持续偏慢 · 基线 "+Math.Round(baseline)+" ms":m.Slow?"持续偏慢":m.A>0?"响应偏慢":m.B>0?"波动高":m.Recovered?"已恢复":m.C>0?"当前可达 · 曾无响应":"正常";
            }
            m.Level=Math.Max(m.A,Math.Max(m.B,m.C));return m;
        }
        public static string Summary(Dictionary<string,Metric> rows){
            var sites=rows.Where(x=>x.Key!="网关"&&x.Key!="直连").ToArray();
            int outages=sites.Count(x=>x.Value.NoResponse&&x.Value.A==2);
            if(outages>=2)return rows["直连"].Reason=="正常"?"多站无响应 · 查代理链路":"多站无响应 · 先查网络";
            var worst=rows.OrderByDescending(x=>x.Value.Level).ThenByDescending(x=>x.Value.A).ThenByDescending(x=>x.Value.B).ThenByDescending(x=>x.Value.Slow).First();
            if(worst.Value.Level>0)return worst.Key+"  "+worst.Value.Reason;
            if(rows.Any(x=>x.Value.Recovered))return rows.First(x=>x.Value.Recovered).Key+"  已恢复";
            return rows.Values.Any(x=>x.Pending)?"采样中":"各目标均有响应";
        }
    }
}
