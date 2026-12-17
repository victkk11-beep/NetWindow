using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NetView {
    public sealed class Config {
        public int Scale=100,Alpha=97,Corner=0; public bool Fade=true;
        public int MixedPort = 7897, ControllerPort = 9097;
        public string Group = "", Cipher = "";
        public bool AutoStart = true, HideFullscreen = true;
        public Dictionary<string,string> Sites = new Dictionary<string,string> {
            {"GitHub","https://github.com/"},{"ChatGPT","https://chatgpt.com/"},{"YouTube","https://www.youtube.com/"}
        };
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NetView");
        public static string FileName = Path.Combine(Dir,"settings.json");
        public static Config Load() {
            try { var c = new JavaScriptSerializer().Deserialize<Config>(File.ReadAllText(FileName)); c.Validate(); return c; }
            catch { return new Config(); }
        }
        public void Validate() {
            if(MixedPort<1 || MixedPort>65535 || ControllerPort<1 || ControllerPort>65535 || MixedPort==ControllerPort) throw new ArgumentException("端口无效");
            if(Sites==null || Sites.Count<1 || Sites.Count>12) throw new ArgumentException("站点数量 1–12");
            foreach(var p in Sites) { Uri u; if(String.IsNullOrWhiteSpace(p.Key)||p.Key=="网关"||p.Key=="直连"||p.Key.Length>20 || !Uri.TryCreate(p.Value,UriKind.Absolute,out u) || u.Scheme!="https" || !String.IsNullOrEmpty(u.UserInfo) || u.IsLoopback) throw new ArgumentException("站点须为 HTTPS 地址"); }
        }
        public void Save() {
            Validate(); Directory.CreateDirectory(Dir);
            string temp=FileName+".tmp";
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(this),Encoding.UTF8);
            if(File.Exists(FileName)) File.Replace(temp,FileName,null); else File.Move(temp,FileName);
        }
        public void SetSecret(string s) { Cipher=Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s),null,DataProtectionScope.CurrentUser)); }
        public string Secret() { if(String.IsNullOrEmpty(Cipher))return ""; return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Cipher),null,DataProtectionScope.CurrentUser)); }
    }
    sealed class Probe {
        public DateTime Time=DateTime.UtcNow;
        public long Ms;
        public bool Reached, Good;
        public string Detail="";
        public static Probe Http(string url,int port) {
            var p=new Probe(); var sw=Stopwatch.StartNew(); HttpWebResponse res=null;
            try {
                var req=(HttpWebRequest)WebRequest.Create(url);
                req.Proxy=port>0?new WebProxy("http://127.0.0.1:"+port):null;
                req.Method="HEAD"; req.Timeout=6500; req.ReadWriteTimeout=6500;
                req.AllowAutoRedirect=false; req.KeepAlive=false; req.UserAgent="NetView/1.1";
                try{res=(HttpWebResponse)req.GetResponse();}
                catch(WebException e){res=e.Response as HttpWebResponse;if(res==null){p.Detail=e.Status.ToString();return p;}}
                int code=(int)res.StatusCode; p.Reached=true; p.Good=code>=200&&code<400;
                p.Detail="HTTP "+code;
            } catch(Exception e){p.Detail=e.GetType().Name;}
            finally{p.Ms=sw.ElapsedMilliseconds;p.Time=DateTime.UtcNow;if(res!=null)res.Dispose();}
            return p;
        }
        public static Probe PingGateway(string address) {
            var p=new Probe();
            try {using(var ping=new Ping()){var r=ping.Send(address,1000);p.Good=p.Reached=r.Status==IPStatus.Success;p.Ms=r.RoundtripTime;p.Detail=r.Status.ToString();}}
            catch(Exception e){p.Detail=e.GetType().Name;}return p;
        }
    }
    sealed class History {
        readonly Queue<Probe> q=new Queue<Probe>();
        public void Add(Probe p){q.Enqueue(p);Trim();}
        void Trim(){while(q.Count>0 && (DateTime.UtcNow-q.Peek().Time).TotalMinutes>10)q.Dequeue();while(q.Count>600)q.Dequeue();}
        public Probe[] Samples(){Trim();return q.ToArray();}
        public Metric Read(bool gateway){Trim();return Metric.Read(q.ToArray(),gateway,DateTime.UtcNow);}
    }
    sealed class State {
        public readonly object Gate=new object();
        public string Nic="等待", Physical="—", Core="未连接", Node="—", NodeDelay="—", Traffic="—", Cli="等待", CoreVersion="—";
        public string[] Groups=new string[0];
        public string Gateway="";
        public Dictionary<string,History> Rows=new Dictionary<string,History>();
                public string Selected="",Prev="",Auto="暂无异常记录";
        public DateTime SwitchTime;
        public Dictionary<string,Probe[]> Before=new Dictionary<string,Probe[]>();
        public void Select(string name){
            if(String.IsNullOrEmpty(name)||name==Selected)return;
            Epoch++;Prev=Selected;Selected=name;SwitchTime=DateTime.UtcNow;Before.Clear();
            foreach(var k in Rows.Keys.Where(x=>x!="直连"&&x!="网关").ToArray()){
                if(Prev!="")Before[k]=Rows[k].Samples();
                Rows.Remove(k);
            }
        }
        public string Report(){
            lock(Gate){
                var b=new StringBuilder("近 10 分钟 · 相邻采样期对比，不能单独证明节点是原因\r\n");
                b.AppendLine("当前选择 "+(Selected==""?"未选择策略组":Selected));
                if(Prev!="")b.AppendLine(SwitchTime.ToLocalTime().ToString("HH:mm:ss")+"   "+Prev+" → "+Selected);
                b.AppendLine("成功请求中位数 / 无响应次数 / 总样本数");
                foreach(var k in Rows.Keys.Union(Before.Keys)){
                    History h;Probe[] old;var cur=Rows.TryGetValue(k,out h)?h.Samples():new Probe[0];
                    b.AppendLine("\r\n"+k+"   "+Metric.Stats(cur));
                    if(Before.TryGetValue(k,out old)){
                        b.AppendLine("切换前   "+Metric.Stats(old));
                        double x=Metric.Median(old),y=Metric.Median(cur);
                        if(x>0&&y>=0&&old.Count(p=>p.Good)>=5&&cur.Count(p=>p.Good)>=5)
                            b.AppendLine("响应耗时变化 "+((y-x)/x).ToString("+0%;-0%;0%"));
                        else b.AppendLine("前后各需 5 次成功样本才比较");
                    }
                }
                return b.AppendLine("\r\n最近一次自动检查  "+Auto).ToString();
            }
        }
        public int Epoch;
        public void Reset(){lock(Gate){Epoch++; Prev="";Before.Clear();Rows.Clear();Cli="等待";}}
        readonly Dictionary<DateTime,Dictionary<string,List<Probe>>> hours=new Dictionary<DateTime,Dictionary<string,List<Probe>>>();
        public string Trend(){lock(Gate){
            var sb=new StringBuilder("按小时 · 各节点合计 · 成功中位数 / 无响应次数 / 样本数\r\n");
            foreach(var hour in hours.OrderByDescending(x=>x.Key)){
                sb.AppendLine(hour.Key.ToLocalTime().ToString("MM-dd HH:00"));
                foreach(var r in hour.Value)sb.AppendLine(r.Key+"   "+Metric.Stats(r.Value.ToArray()));
            }return sb.ToString();}}
        public void Add(string name,Probe p,int epoch){lock(Gate){if(epoch!=Epoch)return;
            var hour=p.Time.Date.AddHours(p.Time.Hour);
            if(!hours.ContainsKey(hour)){
                foreach(var key in hours.Keys.Where(k=>k<=hour.AddHours(-24)).ToArray())hours.Remove(key);
                hours[hour]=new Dictionary<string,List<Probe>>();
            }
            if(!hours[hour].ContainsKey(name))hours[hour][name]=new List<Probe>();
            hours[hour][name].Add(p);if(!Rows.ContainsKey(name))Rows[name]=new History();Rows[name].Add(p);}}
    }
    sealed class MonitorEngine {
        readonly Config cfg; readonly State s; readonly CancellationTokenSource cts=new CancellationTokenSource();
        readonly List<Thread> threads=new List<Thread>();
        volatile HttpWebRequest streaming; string secret;
        public MonitorEngine(Config config,State state){cfg=config;s=state;try{secret=cfg.Secret();}catch{secret="";}}
        void Start(Action action){var t=new Thread(()=>{try{action();}catch{}});t.IsBackground=true;threads.Add(t);t.Start();}
        bool Wait(int ms){return cts.Token.WaitHandle.WaitOne(ms);}
        public void Begin(){
            Start(PhysicalLoop);Start(GatewayLoop);Start(CoreLoop);Start(TrafficLoop);Start(CliLoop);
            SiteLoop("直连","https://www.baidu.com/",0);
            foreach(var site in cfg.Sites){var p=site;SiteLoop(p.Key,p.Value,cfg.MixedPort);}
        }
        public void Stop(){cts.Cancel();var r=streaming;if(r!=null)try{r.Abort();}catch{}}
        public static string FormatRate(double n){return n>=1048576?(n/1048576).ToString("0.00")+" MiB/s":(n/1024).ToString("0.0")+" KiB/s";}
        static NetworkInterface Pick(){
            var found=NetworkInterface.GetAllNetworkInterfaces().Where(x=>x.OperationalStatus==OperationalStatus.Up &&
                (x.NetworkInterfaceType==NetworkInterfaceType.Wireless80211||x.NetworkInterfaceType==NetworkInterfaceType.Ethernet) &&
                x.GetIPProperties().GatewayAddresses.Any(g=>g.Address.AddressFamily==AddressFamily.InterNetwork&&!g.Address.Equals(IPAddress.Any)));
            return found.OrderByDescending(x=>x.Name=="WLAN").ThenByDescending(x=>x.NetworkInterfaceType==NetworkInterfaceType.Wireless80211).FirstOrDefault();
        }
        void PhysicalLoop(){
            long rx=0,tx=0;string previous="";var watch=Stopwatch.StartNew();double old=0;
            while(!cts.IsCancellationRequested){
                try{
                    var n=Pick();if(n==null)throw new Exception();
                    string g=n.GetIPProperties().GatewayAddresses.First(x=>x.Address.AddressFamily==AddressFamily.InterNetwork&&!x.Address.Equals(IPAddress.Any)).Address.ToString();
                    var v=n.GetIPStatistics();double now=watch.Elapsed.TotalSeconds; string key=n.Id+"|"+g;
                    lock(s.Gate){
                        if(previous!=key||now-old>10){s.Reset();s.Physical="采样中";}
                        else if(v.BytesReceived>=rx&&v.BytesSent>=tx&&now>old){s.Physical="↓ "+FormatRate((v.BytesReceived-rx)/(now-old))+"   ↑ "+FormatRate((v.BytesSent-tx)/(now-old));}
                        else s.Physical="采样中";
                        s.Nic=n.Name;s.Gateway=g;
                    }
                    rx=v.BytesReceived;tx=v.BytesSent;previous=key;old=now;
                }catch{lock(s.Gate){if(previous!="")s.Reset();previous="";s.Nic="无可用接口";s.Gateway="";s.Physical="—";}}
                if(Wait(1000))break;
            }
        }
        void GatewayLoop(){while(!cts.IsCancellationRequested){string g;int epoch;lock(s.Gate){g=s.Gateway;epoch=s.Epoch;}if(g!="")s.Add("网关",Probe.PingGateway(g),epoch);if(Wait(3000))break;}}
        bool WaitEpoch(int ms,int epoch){
            for(int i=0;i<ms;i+=1000){if(Wait(1000))return true;lock(s.Gate){if(s.Epoch!=epoch)return false;}}
            return false;
        }
        async void SiteLoop(string name,string url,int port){
            try{while(!cts.IsCancellationRequested){
                int epoch;lock(s.Gate)epoch=s.Epoch;
                var p=await System.Threading.Tasks.Task.Run(()=>Probe.Http(url,port)).ConfigureAwait(false);
                if(cts.IsCancellationRequested)return;
                s.Add(name,p,epoch);if(port>0&&!p.Reached)Check(name,epoch);
                for(int i=0;i<(p.Good?30:15);i++){
                    await System.Threading.Tasks.Task.Delay(1000,cts.Token).ConfigureAwait(false);
                    lock(s.Gate)if(epoch!=s.Epoch)break;
                }
            }}catch(OperationCanceledException){}catch(Exception){lock(s.Gate)s.Auto=name+" 采集异常，需重新采样";}
        }
        HttpWebRequest Request(string endpoint){
            var r=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+cfg.ControllerPort+endpoint);
            r.Proxy=null;r.AllowAutoRedirect=false;r.Timeout=5000;r.ReadWriteTimeout=5000;
            if(secret!="")r.Headers[HttpRequestHeader.Authorization]="Bearer "+secret;return r;
        }
        Dictionary<string,object> Json(string endpoint){
            using(var res=Request(endpoint).GetResponse())using(var rd=new StreamReader(res.GetResponseStream()))
                return new JavaScriptSerializer(){MaxJsonLength=8000000}.Deserialize<Dictionary<string,object>>(rd.ReadToEnd());
        }
        static string Get(Dictionary<string,object> d,string k){object o;return d.TryGetValue(k,out o)&&o!=null?o.ToString():"";}
        void CoreLoop(){
            while(!cts.IsCancellationRequested){
                try{
                    var version=Json("/version");var raw=Json("/proxies");var proxies=(Dictionary<string,object>)raw["proxies"];
                    var groups=new List<string>();string selected="";
                    foreach(var pair in proxies){
                        var v=pair.Value as Dictionary<string,object>;if(v==null)continue;var now=Get(v,"now");
                        if(now!=""){groups.Add(pair.Key);if(pair.Key==cfg.Group)selected=now;}
                    }
                    groups.Sort();
                    if(selected!=""){var chain=new HashSet<string>();while(chain.Add(selected)&&proxies.ContainsKey(selected)){var v=proxies[selected] as Dictionary<string,object>;if(v==null||Get(v,"now")=="")break;selected=Get(v,"now");}}
                    string delay="—";object node;
                    if(proxies.TryGetValue(selected,out node)){
                        var dict=node as Dictionary<string,object>;object hist;
                        if(dict!=null&&dict.TryGetValue("history",out hist)){
                            var seq=hist as System.Collections.IEnumerable;
                            if(seq!=null)foreach(var item in seq){
                                var h=item as Dictionary<string,object>;if(h==null)continue;
                                int d;DateTime stamp;
                                if(Int32.TryParse(Get(h,"delay"),out d)&&d>0&&DateTime.TryParse(Get(h,"time"),out stamp))
                                    delay=d+" ms @ "+stamp.ToLocalTime().ToString("HH:mm");
                                else delay="无有效测速";
                            }
                        }
                    }
                    lock(s.Gate){s.Select(selected);s.Groups=groups.ToArray();s.Core="已连接";s.CoreVersion=Get(version,"version");s.Node=selected==""?"请选择策略组":selected;s.NodeDelay=delay;}
                }catch(WebException e){lock(s.Gate){var res=e.Response as HttpWebResponse;s.Core=res!=null?"HTTP "+(int)res.StatusCode:"不可用";if(res!=null)res.Dispose();s.Node="—";s.NodeDelay="—";s.Groups=new string[0];}}
                catch{lock(s.Gate){s.Core="数据异常";s.Node="—";s.NodeDelay="—";}}
                if(Wait(5000))break;
            }
        }
        void TrafficLoop(){
            while(!cts.IsCancellationRequested){
                try{
                    var req=Request("/traffic");streaming=req;if(cts.IsCancellationRequested){req.Abort();break;}
                    using(var response=req.GetResponse())using(var r=new StreamReader(response.GetResponseStream())){
                        while(!cts.IsCancellationRequested){var line=r.ReadLine();if(line==null)break;var d=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(line);double up=Convert.ToDouble(d["up"],CultureInfo.InvariantCulture),down=Convert.ToDouble(d["down"],CultureInfo.InvariantCulture);
                            if(up<0||down<0)throw new Exception(); lock(s.Gate)s.Traffic="↓ "+FormatRate(down)+"   ↑ "+FormatRate(up);}
                    }
                }catch{}finally{streaming=null;lock(s.Gate)s.Traffic="—";}
                if(Wait(3000))break;
            }
        }
                public string Routes(){
            var data=Json("/connections");object raw;
            if(!data.TryGetValue("connections",out raw)||raw==null)return "暂无连接";
            var lines=new HashSet<string>();
            foreach(var item in (System.Collections.IEnumerable)raw){
                var row=item as Dictionary<string,object>;if(row==null||!row.ContainsKey("metadata")||!row.ContainsKey("chains"))continue;
                var meta=row["metadata"] as Dictionary<string,object>;if(meta==null)continue;
                var host=Get(meta,"host");
                foreach(var site in cfg.Sites){
                    if(!String.Equals(host,new Uri(site.Value).Host,StringComparison.OrdinalIgnoreCase))continue;
                    var chain=row["chains"] as System.Collections.IEnumerable;if(chain==null)continue;
                    lines.Add(site.Key+"   "+String.Join(" → ",chain.Cast<object>().Select(x=>x.ToString()).Reverse()));
                }
            }
            return lines.Count==0?"当前未观察到配置域名的活动连接。访问对应网站后重试。":"当前活动连接 · 同域名可能来自多个程序\r\n"+String.Join("\r\n",lines);
        }
        DateTime lastCheck;
        void Check(string name,int epoch){
            lock(s.Gate){
                History h;if(epoch!=s.Epoch||!s.Rows.TryGetValue(name,out h)||h.Read(false).A!=2||(DateTime.UtcNow-lastCheck).TotalSeconds<90)return;
                lastCheck=DateTime.UtcNow;
            }
            string tcp="失败";
            try{using(var t=new TcpClient()){if(t.ConnectAsync("127.0.0.1",cfg.MixedPort).Wait(2000))tcp="正常";}}catch{}
            var p=Probe.Http(cfg.Sites[name],cfg.MixedPort);
            lock(s.Gate)if(epoch==s.Epoch)s.Auto=DateTime.Now.ToString("HH:mm:ss")+" "+name+" · 代理 TCP "+tcp+" · HTTPS "+p.Detail;
        }
        public static string Gh(){
            try{
                var si=new ProcessStartInfo("gh.exe","api --hostname github.com user --silent"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
                si.EnvironmentVariables["GH_PROMPT_DISABLED"]="1";si.EnvironmentVariables["GH_NO_UPDATE_NOTIFIER"]="1";
                using(var p=Process.Start(si)){p.StandardInput.Close();var a=p.StandardOutput.ReadToEndAsync();var b=p.StandardError.ReadToEndAsync();if(!p.WaitForExit(12000)){try{p.Kill();}catch{}return "超时";}
                    return p.ExitCode==0?"身份请求成功":"身份/连接待查";}
            }catch(System.ComponentModel.Win32Exception){return "未找到 gh";}catch{return "不可用";}
        }
        void CliLoop(){while(!cts.IsCancellationRequested){int epoch;lock(s.Gate)epoch=s.Epoch;string status=Gh();lock(s.Gate){if(epoch==s.Epoch)s.Cli=status;}if(WaitEpoch(300000,epoch))break;}}
    }
}
