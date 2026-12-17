using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace NetView {
    sealed class Overlay : Window {
        Config cfg; State state; MonitorEngine engine;
        readonly StackPanel panel=new StackPanel();
        readonly Forms.NotifyIcon tray=new Forms.NotifyIcon();
        readonly DispatcherTimer timer=new DispatcherTimer();
        bool compact=true,compactKey,hidden,pass=true,registered,closing; IntPtr handle;
        HwndSource source; DateTime lastTick=DateTime.UtcNow;
        static readonly Brush Bg=new SolidColorBrush(Color.FromRgb(24,30,39)), Fg=new SolidColorBrush(Color.FromRgb(224,232,240)), Muted=new SolidColorBrush(Color.FromRgb(158,174,189)), Warn=new SolidColorBrush(Color.FromRgb(244,171,114));
        [DllImport("user32.dll")]static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll")]static extern int SetWindowLong(IntPtr hwnd,int index,int value);
        [DllImport("user32.dll")]static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
        [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out RECT rect);
        [DllImport("user32.dll")]static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")]static extern int GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
        [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr hwnd,int attr,out RECT rect,int size);
        [DllImport("shell32.dll")]static extern int SHQueryUserNotificationState(out int state);
        [StructLayout(LayoutKind.Sequential)]struct RECT{public int L,T,R,B;}
        public Overlay(){
            cfg=Config.Load();Title="NetView 1.3";Width=375;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
            WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;Topmost=true;ShowInTaskbar=false;ShowActivated=false;
            var border=new Border{Background=Bg,Opacity=.99,Padding=new Thickness(10,7,10,7),CornerRadius=new CornerRadius(5),Child=panel};Content=border;
            SourceInitialized+=(o,e)=>{handle=new WindowInteropHelper(this).Handle;source=HwndSource.FromHwnd(handle);source.AddHook(Hook);ApplyStyle();registered=RegisterHotKey(handle,120,0x4003,0x4E);compactKey=RegisterHotKey(handle,121,0x4003,0x4D);Place();};
            tray.Icon=System.Drawing.SystemIcons.Information;tray.Text="NetView 1.3 · 双击恢复";tray.Visible=true;
            var menu=new Forms.ContextMenuStrip();
            AddMenu(menu,"精简视图 / 展开    Ctrl+Alt+M",Compact);
            AddMenu(menu,"最小化到托盘",()=>{hidden=true;Hide();});
            AddMenu(menu,"恢复窗口",Restore);
            AddMenu(menu,"切换对比 / 自动检查记录",()=>ResultWindow("近 10 分钟采样",()=>state.Report()));
            AddMenu(menu,"本次运行 · 24 小时趋势",()=>ResultWindow("分小时趋势",()=>state.Trend()));
            AddMenu(menu,"查看活动代理链",()=>ResultWindow("Mihomo 活动连接",()=>engine.Routes()));
            AddMenu(menu,"手动下载测速 · 5 MB",()=>ResultWindow("下载测速",DownloadTest));
            AddMenu(menu,"显示设置",ViewOptions);
            AddMenu(menu,"重新采样（清空历史）",()=>Restart());AddMenu(menu,"设置 / 策略组 / 密钥",Settings);
            AddMenu(menu,"分层诊断",Diagnostics);
            AddMenu(menu,"暂时隐藏 / 显示",Toggle);AddMenu(menu,"鼠标穿透 开 / 关",()=>{pass=!pass;ApplyStyle();});
            AddMenu(menu,"退出",()=>Close());tray.ContextMenuStrip=menu;
            tray.DoubleClick+=(o,e)=>Dispatcher.BeginInvoke(new Action(Restore));
            timer.Interval=TimeSpan.FromSeconds(1);timer.Tick+=(o,e)=>Tick();
            SystemEvents.PowerModeChanged+=PowerChanged;SystemEvents.DisplaySettingsChanged+=DisplayChanged;
            SizeChanged+=(o,e)=>{if(cfg.Corner>=2)Top=SystemParameters.WorkArea.Bottom-ActualHeight-10;};Restart();timer.Start();
            Loaded+=(o,e)=>{if(String.IsNullOrEmpty(cfg.Cipher))Dispatcher.BeginInvoke(new Action(Settings));
                else if(cfg.AutoStart)try{using(var k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")){
                    if(k!=null&&k.GetValue("NetView")!=null)Startup(true);
                }}catch{tray.Text="NetView 1.3 · 请核对登录启动路径";}};
            Closing+=(o,e)=>{closing=true;timer.Stop();engine.Stop();tray.Visible=false;tray.Dispose();if(compactKey)UnregisterHotKey(handle,121);if(registered)UnregisterHotKey(handle,120);SystemEvents.PowerModeChanged-=PowerChanged;SystemEvents.DisplaySettingsChanged-=DisplayChanged;};
        }
        void AddMenu(Forms.ContextMenuStrip m,string name,Action a){m.Items.Add(name,null,(o,e)=>Dispatcher.BeginInvoke(a));}
        void ApplyStyle(){if(handle==IntPtr.Zero)return;int style=GetWindowLong(handle,-20);style|=0x08000000|0x80; if(pass)style|=0x20;else style&=~0x20;SetWindowLong(handle,-20,style);}
        IntPtr Hook(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled){if(msg==0x0312&&w.ToInt32()==121){Compact();handled=true;}if(msg==0x0312&&w.ToInt32()==120){Toggle();handled=true;}return IntPtr.Zero;}
        void Place(){Rect a=SystemParameters.WorkArea;double k=Math.Max(.8,Math.Min(1.35,cfg.Scale*.01));
            Width=375*k;((Border)Content).LayoutTransform=new ScaleTransform(k,k);Left=cfg.Corner%2==0?a.Right-Width-12:a.Left+12;Top=cfg.Corner>=2?a.Bottom-ActualHeight-10:a.Top+10;}
        void PowerChanged(object o,PowerModeChangedEventArgs e){if(e.Mode==PowerModes.Resume&&!closing)Dispatcher.BeginInvoke(new Action(Restart));}
        void DisplayChanged(object o,EventArgs e){if(!closing)Dispatcher.BeginInvoke(new Action(Place));}
        void Restart(){if(closing)return;ClearLayout();if(engine!=null)engine.Stop();state=new State();engine=new MonitorEngine(cfg,state);engine.Begin();Render();}
        void Restore(){ClearLayout();hidden=false;compact=false;Tick();}
        void Compact(){ClearLayout();compact=!compact;hidden=false;Tick();}
        void Toggle(){hidden=!hidden;Tick();}
        bool Fullscreen(){
            if(!cfg.HideFullscreen)return false;
            try{
                var h=GetForegroundWindow();if(h==IntPtr.Zero||h==handle)return false;uint pid;GetWindowThreadProcessId(h,out pid);if(pid==(uint)Process.GetCurrentProcess().Id)return false;
                int q;if(SHQueryUserNotificationState(out q)==0&&(q==3||q==4))return true;
                if(IsZoomed(h))return false;RECT r;if(DwmGetWindowAttribute(h,9,out r,Marshal.SizeOf(typeof(RECT)))!=0&&!GetWindowRect(h,out r))return false;
                var b=Forms.Screen.FromHandle(h).Bounds;var p=Forms.Screen.PrimaryScreen.Bounds;if(!b.Equals(p))return false;
                return Math.Abs(r.L-b.Left)<=3&&Math.Abs(r.T-b.Top)<=3&&Math.Abs(r.R-b.Right)<=3&&Math.Abs(r.B-b.Bottom)<=3;
            }catch{return false;}
        }
        void Tick(){var now=DateTime.UtcNow;if((now-lastTick).TotalSeconds>15)Restart();lastTick=now;if(hidden||Fullscreen()){if(IsVisible)Hide();return;}if(!IsVisible)Show();
            var pt=Forms.Cursor.Position;var q=PointFromScreen(new Point(pt.X,pt.Y));
            Opacity=cfg.Fade&&pass&&q.X>=-6&&q.Y>=-6&&q.X<=ActualWidth+6&&q.Y<=ActualHeight+6?.18:Math.Min(1,Math.Max(.45,cfg.Alpha*.01));Render();}
        readonly List<TextBlock> cache=new List<TextBlock>();
        int cursor;
        TextBlock Text(string s,Brush brush,double size=11){
            TextBlock t;
            if(cursor<cache.Count)t=cache[cursor];
            else{t=new TextBlock{FontSize=size,FontFamily=new FontFamily("Microsoft YaHei UI"),TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,2,0,2)};cache.Add(t);}
            cursor++;if(t.Text!=s)t.Text=s;if(t.Foreground!=brush)t.Foreground=brush;return t;
        }
        void ClearLayout(){panel.Children.Clear();cache.Clear();}
        void ViewOptions(){
            var w=new Window{Title="显示设置",Width=340,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterScreen,Topmost=true};
            var b=new StackPanel{Margin=new Thickness(18)};w.Content=b;
            Func<string,int,int,int,Slider> slider=(name,value,min,max)=>{
                var l=new TextBlock{Text=name+"  "+value+"%"};b.Children.Add(l);
                var sl=new Slider{Minimum=min,Maximum=max,Value=value,IsSnapToTickEnabled=true,TickFrequency=1,Margin=new Thickness(0,6,0,12)};
                sl.ValueChanged+=(o,e)=>l.Text=name+"  "+(int)sl.Value+"%";b.Children.Add(sl);return sl;};
            var scale=slider("字号及窗口缩放",cfg.Scale,80,135);var alpha=slider("不透明度",cfg.Alpha,45,100);
            var pos=new ComboBox{ItemsSource=new[]{"右上","左上","右下","左下"},SelectedIndex=cfg.Corner};b.Children.Add(pos);
            var fade=new CheckBox{Content="鼠标靠近时淡出",IsChecked=cfg.Fade,Margin=new Thickness(0,10,0,10)};b.Children.Add(fade);
            var save=new Button{Content="保存",Height=28};b.Children.Add(save);
            save.Click+=(o,e)=>{cfg.Scale=(int)scale.Value;cfg.Alpha=(int)alpha.Value;cfg.Corner=pos.SelectedIndex;cfg.Fade=fade.IsChecked==true;
                try{cfg.Save();Place();w.Close();}catch{MessageBox.Show("配置写入失败");}};w.ShowDialog();
        }
        string DownloadTest(){
            var req=(HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__down?bytes=5000000");
            req.Proxy=new WebProxy("http://127.0.0.1:"+cfg.MixedPort);req.AllowAutoRedirect=false;req.Timeout=12000;req.ReadWriteTimeout=6000;
            var sw=Stopwatch.StartNew();long count=0;
            using(var r=(HttpWebResponse)req.GetResponse()){
                if(r.StatusCode!=HttpStatusCode.OK)return "测试服务未返回 200";
                using(var stream=r.GetResponseStream()){byte[] buf=new byte[32768];while(count<5000000&&sw.Elapsed.TotalSeconds<25){
                    int n=stream.Read(buf,0,(int)Math.Min(buf.Length,5000000-count));if(n==0)break;count+=n;}}
            }
            if(count!=5000000)return "样本不完整，不估算速率";
            return String.Format("经 Mixed 入口 · 5 MB 下载平均 {0:F2} Mbps，含连接开销。规则可能直连，结果仅代表本次下载。",count*8/1e6/sw.Elapsed.TotalSeconds);
        }
        static Brush Paint(string hex){
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+hex));b.Freeze();return b;
        }
        static readonly Brush Sky=Paint("83CAFF"),Mint=Paint("66E4CB"),Amber=Paint("FFD187"),Red=Paint("FF999A"),
            SkyBg=Paint("1F3449"),MintBg=Paint("193A39"),AmberBg=Paint("473625"),RedBg=Paint("502B33"),Divider=Paint("344050");
        static Brush Ink(int n){return n==2?Red:n==1?Amber:Fg;}
        Border Speed(string label,string data,bool local){
            var brush=local?Sky:Mint;
            var parts=data.Split(new[]{'↑'},2);
            var down=parts[0].Trim().TrimStart('↓').Trim();
            var up=parts.Length>1?parts[1].Trim():"—";
            if(cache.Count>cursor){Text("■  "+label,brush);Text("↓ "+down,Fg);Text("↑ "+up,brush);return null;}
            var content=new StackPanel();
            var name=Text("■  "+label,brush,11);content.Children.Add(name);
            var num=Text("↓ "+down,Fg,19);num.FontWeight=FontWeights.Bold;
            content.Children.Add(num);content.Children.Add(Text("↑ "+up,brush,13));
            return new Border{Child=content,Background=local?SkyBg:MintBg,CornerRadius=new CornerRadius(6),
                Padding=new Thickness(10,4,6,5),Margin=new Thickness(local?0:3,0,local?3:0,4)};
        }
        void Speeds(string nic,string data,string proxy){if(cache.Count>cursor){Speed("本机 · "+nic,data,true);Speed("Clash · 经内核",proxy,false);return;}
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(Speed("本机 · "+nic,data,true));
            var b=Speed("Clash · 经内核",proxy,false);Grid.SetColumn(b,1);grid.Children.Add(b);
            panel.Children.Add(grid);
        }
        void Table(string label,Metric m){
            bool fresh=cursor>=cache.Count;var g=fresh?new Grid{Margin=new Thickness(0,1,0,1)}:null;
            if(fresh)foreach(double w in new[]{100d,87d,75d,91d})g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(w)});
            string[] vs=m==null?new[]{label,"响应 ms","波动 ms","无响应率"}:new[]{label,m.Now,m.Spread,m.Loss};
            int[] levels=m==null?new int[4]:new[]{m.Level,m.A,m.B,m.C};
            for(int i=0;i<4;i++){
                int lv=levels[i];
                var t=Text(vs[i],m==null?Muted:Ink(lv),m==null?11:13);
                if(!fresh){var cell=(Border)LogicalTreeHelper.GetParent(t);cell.Background=lv>0&&i>0?(lv==2?RedBg:AmberBg):null;
                    t.FontWeight=m!=null&&(i==1||lv>0)?FontWeights.SemiBold:FontWeights.Normal;continue;}
                if(i>0)t.TextAlignment=TextAlignment.Right;
                if(m!=null&&(i==1||lv>0))t.FontWeight=FontWeights.SemiBold;
                var c=new Border{CornerRadius=new CornerRadius(4),Child=t,Margin=new Thickness(1,0,1,0),Padding=new Thickness(4,0,6,0)};
                if(lv>0&&i>0)c.Background=lv==2?RedBg:AmberBg;
                Grid.SetColumn(c,i);g.Children.Add(c);
            }
            if(fresh)panel.Children.Add(g);
        }
        void Render(){
            if(state==null)return;
            var rows=new Dictionary<string,Metric>();var names=new List<string>{"网关","直连"};names.AddRange(cfg.Sites.Keys);
            string nic,physical,proxy,node,cli,control,delay;
            lock(state.Gate){
                foreach(var n in names){History h;rows[n]=state.Rows.TryGetValue(n,out h)?h.Read(n=="网关"):new Metric();}
                nic=state.Nic;physical=state.Physical;proxy=state.Traffic;node=state.Node;cli=state.Cli;control=state.Core;delay=state.NodeDelay;
            }
            string summary=Metric.Summary(rows);int level=rows.Values.Max(x=>x.Level);
            if(level==0&&control!="已连接"){summary="控制器  "+control;level=1;}
            if(level==0&&cli!="等待"&&cli!="身份请求成功"){summary="gh  "+cli;level=1;}
            cursor=0;bool fresh=cache.Count==0;
            Speeds(nic,physical,proxy);
            if(compact&&node!="—"&&node!="请选择策略组")summary+="  ·  "+node;
            var main=Text((level==2?"■  ":level==1?"◆  ":"●  ")+summary,level>0?Ink(level):Mint,13);main.FontWeight=FontWeights.SemiBold;if(fresh)panel.Children.Add(main);
            if(!compact){
                Table("近 10 分钟",null);
                foreach(var n in names)Table(n,rows[n]);
                if(fresh)panel.Children.Add(new Border{Height=1,Background=Divider,Margin=new Thickness(0,4,0,4)});
                var status=Text("gh  "+cli+"     控制器  "+control,Muted);if(fresh)panel.Children.Add(status);
                var nodeLine=Text(node=="请选择策略组"?"节点未选 · 托盘设置中选择策略组":"组内选择  "+node+"   "+delay,Muted);if(fresh)panel.Children.Add(nodeLine);

            }

        }
        void Startup(bool enabled){
            using(var k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true)??Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")){
                if(enabled)k.SetValue("NetView","\""+System.Reflection.Assembly.GetExecutingAssembly().Location+"\"");else k.DeleteValue("NetView",false);
            }
        }
        void Settings(){
            var dlg=new Window{Title="NetView 设置",Width=480,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterScreen,Topmost=true,ResizeMode=ResizeMode.NoResize};
            var box=new StackPanel{Margin=new Thickness(18)};dlg.Content=box;
            Func<string,string,TextBox> entry=(label,val)=>{box.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,5,0,3)});var t=new TextBox{Text=val};box.Children.Add(t);return t;};
            var mixed=entry("HTTP / Mixed 端口",cfg.MixedPort.ToString());var controller=entry("本机控制器端口",cfg.ControllerPort.ToString());
            box.Children.Add(new TextBlock{Text="API 密钥（留空保留旧密钥）",Margin=new Thickness(0,6,0,3)});
            var password=new PasswordBox();box.Children.Add(password);
            box.Children.Add(new TextBlock{Text="策略组（连接成功后可从列表选，也可输入准确名称）",Margin=new Thickness(0,6,0,3),TextWrapping=TextWrapping.Wrap});
            var groups=new ComboBox{IsEditable=true};lock(state.Gate)groups.ItemsSource=state.Groups;groups.Text=cfg.Group;box.Children.Add(groups);
            var sites=entry("检测站点（每行 名称=https://地址/）",String.Join("\r\n",cfg.Sites.Select(p=>p.Key+"="+p.Value)));
            sites.AcceptsReturn=true;sites.Height=85;sites.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            var auto=new CheckBox{Content="登录 Windows 后自动启动",IsChecked=cfg.AutoStart,Margin=new Thickness(0,9,0,4)};box.Children.Add(auto);
            var full=new CheckBox{Content="全屏程序时自动隐藏",IsChecked=cfg.HideFullscreen};box.Children.Add(full);
            var note=new TextBlock{Text="密钥使用当前 Windows 用户 DPAPI 加密。修改配置后重新采样。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,9,0,7)};box.Children.Add(note);
            var b=new Button{Content="保存并启动采集",Height=32};box.Children.Add(b);
            b.Click+=(o,e)=>{try{
                var c=new Config{Scale=cfg.Scale,Alpha=cfg.Alpha,Corner=cfg.Corner,Fade=cfg.Fade,MixedPort=Int32.Parse(mixed.Text),ControllerPort=Int32.Parse(controller.Text),Group=groups.Text.Trim(),Cipher=cfg.Cipher,AutoStart=auto.IsChecked==true,HideFullscreen=full.IsChecked==true,Sites=new Dictionary<string,string>()};
                foreach(string line in sites.Text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)){int i=line.IndexOf('=');if(i<=0)throw new Exception("站点格式错误");c.Sites.Add(line.Substring(0,i).Trim(),line.Substring(i+1).Trim());}
                if(password.Password.Length>0)c.SetSecret(password.Password);if(c.Cipher=="")throw new Exception("请输入控制器密钥");
                c.Validate();c.Save();Startup(c.AutoStart);cfg=c;password.Clear();dlg.Close();Restart();
            }catch(Exception ex){MessageBox.Show(dlg,"保存失败："+ex.Message,"NetView");}};
            dlg.ShowDialog();
        }
        string Run(string exe,string args,int timeout){
            try{var si=new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};si.EnvironmentVariables["GH_PROMPT_DISABLED"]="1";
                using(var p=Process.Start(si)){p.StandardInput.Close();var a=p.StandardOutput.ReadToEndAsync();var b=p.StandardError.ReadToEndAsync();if(!p.WaitForExit(timeout)){try{p.Kill();}catch{}return "超时";}if(!a.Wait(1000))return "输出超时";return "exit="+p.ExitCode+" "+a.Result.Trim();}
            }catch{return "工具不可用";}
        }
        void ResultWindow(string title,Func<string> work){
            var w=new Window{Title=title,Width=650,Height=470,Topmost=true,WindowStartupLocation=WindowStartupLocation.CenterScreen};
            var t=new TextBox{Text="检查中…",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(12)};w.Content=t;w.Show();
            var th=new Thread(()=>{string r;try{r=work();}catch{r="检查失败";}Dispatcher.BeginInvoke(new Action(()=>t.Text=r));});th.IsBackground=true;th.Start();
        }
        void Diagnostics(){
            var c=cfg;ResultWindow("NetView 分层诊断",()=>{
                var sb=new StringBuilder("本机代理路径 · "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"\r\n");
                sb.AppendLine("本机 DNS 仅用于对照；代理可能在远端解析域名。TCP 指本机代理端口；TLS 和首字节为沿代理请求累计时间。");
                foreach(var site in c.Sites){
                    var u=new Uri(site.Value);sb.AppendLine("\r\n"+site.Key+" ("+u.Host+")");
                    try{var task=Dns.GetHostAddressesAsync(u.Host);sb.AppendLine(task.Wait(4000)&&task.Result.Length>0?"本机 DNS 有结果":"本机 DNS 超时/无结果");}catch{sb.AppendLine("本机 DNS 失败");}
                    try{using(var tcp=new TcpClient()){var ar=tcp.BeginConnect("127.0.0.1",c.MixedPort,null,null);if(ar.AsyncWaitHandle.WaitOne(2500)){tcp.EndConnect(ar);sb.AppendLine("本机代理 TCP 正常");}else sb.AppendLine("本机代理 TCP 超时");}}catch{sb.AppendLine("本机代理 TCP 失败");}
                    // Only validated HTTPS URL; no credentials in command arguments.
                    string escaped=u.AbsoluteUri.Replace("\"","%22");
                    sb.AppendLine(Run("curl.exe","-q -s -I --max-time 10 --noproxy \"\" -x http://127.0.0.1:"+c.MixedPort+" -o NUL -w \"HTTP %{http_code} | DNS %{time_namelookup}s | TCP %{time_connect}s | TLS %{time_appconnect}s | TTFB %{time_starttransfer}s\" \""+escaped+"\"",13000));
                }sb.AppendLine("\r\nGitHub CLI（自己的网络与身份配置） "+MonitorEngine.Gh());sb.AppendLine("HTTP 403/429 表示收到受限响应，不代表 DNS/TCP 中断。");return sb.ToString();
            });
        }

    }
    static class Program {
        [STAThread]static void Main(){ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;bool first;using(var mutex=new Mutex(true,@"Local\NetView-Overlay",out first)){if(!first){MessageBox.Show("NetView 已在运行，可在系统托盘找到。");return;}var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};app.Run(new Overlay());}}
    }
}
