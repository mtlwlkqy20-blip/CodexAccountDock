using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexAccountDock
{
    internal static class AppUpdates
    {
        internal const string Repository="https://github.com/mtlwlkqy20-blip/CodexAccountDock";
        private const string Endpoint="https://api.github.com/repos/mtlwlkqy20-blip/CodexAccountDock/releases/latest";
        internal static readonly Version Current=typeof(AppUpdates).Assembly.GetName().Version;
        private static UpdateWindow window;
        internal static string Edition {
            get {
#if NO_DESKTOP_PET
                return "Standard";
#else
                return "Pet";
#endif
            }
        }
        internal sealed class Release
        {
            internal Version Version;
            internal string Notes,Url,Sha,Name;
            internal long Bytes;
        }
        private static string Preference {get{return Path.Combine(PortablePaths.Data,"check-updates.txt");}}
        internal static bool Automatic {
            get {try{return File.ReadAllText(Preference).Trim()=="1";}catch{return false;}}
            set {Directory.CreateDirectory(PortablePaths.Data);File.WriteAllText(Preference,value?"1":"0");}
        }
        internal static string RecoveryText(long reset,string lastRead)
        {
            if(reset<=0)return "恢复时间待查询";
            if(reset>DateTimeOffset.UtcNow.ToUnixTimeSeconds())return Palette.CompactCountdown(reset)+"后恢复";
            DateTimeOffset read;
            if(DateTimeOffset.TryParse(lastRead,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out read) && read.ToUnixTimeSeconds()>=reset)
                return "周期时间待官方更新";
            return "已到恢复时间 · 请刷新";
        }
        internal static Release Parse(string json,string edition)
        {
            var root=JsonUtil.Serializer.DeserializeObject(json) as Dictionary<string,object>;
            if(root==null || JsonUtil.Value(root,"draft") as bool? == true || JsonUtil.Value(root,"prerelease") as bool? == true)throw new InvalidDataException("未找到正式发布版本");
            string tag=JsonUtil.Text(root,"tag_name");Version version;
            if(!tag.StartsWith("v",StringComparison.Ordinal) || !Version.TryParse(tag.Substring(1),out version))throw new InvalidDataException("版本号无法识别");
            string name="CodexAccountDock-"+tag+"-"+edition+"-Setup.exe";
            var assets=JsonUtil.Value(root,"assets") as System.Collections.IEnumerable;
            if(assets==null)throw new InvalidDataException("发行版缺少下载文件");
            var matches=assets.Cast<object>().Select(JsonUtil.Dict).Where(a=>a!=null && JsonUtil.Text(a,"name")==name).ToArray();
            if(matches.Length!=1)throw new InvalidDataException("发行版未提供当前版本类型的安装包");
            var asset=matches[0];string url=JsonUtil.Text(asset,"browser_download_url"),digest=JsonUtil.Text(asset,"digest");
            string expected=Repository+"/releases/download/"+tag+"/"+name;
            long bytes=JsonUtil.Long(asset,"size",0);
            if(url!=expected || bytes<=0 || bytes>1200L*1024*1024 || !System.Text.RegularExpressions.Regex.IsMatch(digest,"^sha256:[a-fA-F0-9]{64}$"))throw new InvalidDataException("安装包地址或校验信息无效");
            return new Release {Version=version,Name=name,Url=url,Bytes=bytes,Sha=digest.Substring(7),Notes=JsonUtil.Text(root,"body")};
        }
        internal static async Task<Release> Check(CancellationToken token)
        {return Parse(await PublicFeedTransport.FetchJsonAsync(Endpoint,token),Edition);}
        private static string ReadableNotes(string text)
        {
            text=System.Text.RegularExpressions.Regex.Replace(text??"","!\\[[^\\]]*\\]\\([^)]+\\)","");
            text=System.Text.RegularExpressions.Regex.Replace(text,"\\[([^\\]]+)\\]\\([^)]+\\)","$1");
            text=System.Text.RegularExpressions.Regex.Replace(text,"(?m)^#{1,6}\\s+","");
            return text.Replace("**","").Replace("`","").Trim();
        }
        internal static async void CheckAutomatically(NotifyIcon tray)
        {
            if(!Automatic)return;
            try {var release=await Check(CancellationToken.None);if(release.Version>Current && tray.Visible)tray.ShowBalloonTip(12000,"发现账号助手新版本",release.Version+" · 在外观菜单或托盘打开软件更新查看详情。",ToolTipIcon.Info);}catch { }
        }
        internal static void Show(Form owner)
        {
            if(window==null || window.IsDisposed)window=new UpdateWindow(owner as AccountPopup);
            SidePanels.Activate(owner,window);
        }
        internal static void RenderPreview()
        {
            Application.EnableVisualStyles();
            using(var form=new UpdateWindow()) {
                form.Show();Application.DoEvents();
                string folder=Path.Combine(PortablePaths.Root,"test-output");Directory.CreateDirectory(folder);
                for(int page=0;page<3;page++) {
                    form.SelectPage(page);form.Refresh();Application.DoEvents();
                    using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));image.Save(Path.Combine(folder,"software-settings-"+page+".png"));}
                }
                form.Close();
            }
        }
        private static bool Allowed(Uri uri)
        {return uri!=null && uri.Scheme=="https" && string.IsNullOrEmpty(uri.UserInfo) && uri.IsDefaultPort && new[]{"github.com","release-assets.githubusercontent.com","objects.githubusercontent.com"}.Contains(uri.DnsSafeHost,StringComparer.OrdinalIgnoreCase);}
        private static async Task<bool> Verify(string path,Release release)
        {
            return await Task.Run(delegate {
                if(!File.Exists(path) || new FileInfo(path).Length!=release.Bytes)return false;
                using(var stream=File.OpenRead(path))using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").Equals(release.Sha,StringComparison.OrdinalIgnoreCase);
            });
        }
        private static async Task<string> Download(Release release,Action<long> progress,CancellationToken token,string folder=null)
        {
            ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
            if(folder==null)folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccountDock","Updates");
            Directory.CreateDirectory(folder);
            string ready=Path.Combine(folder,release.Name),part=ready+".part";
            if(await Verify(ready,release))return ready;
            if(File.Exists(part) && new FileInfo(part).Length>release.Bytes)File.Delete(part);
            long offset=File.Exists(part)?new FileInfo(part).Length:0;
            if(offset<release.Bytes) {
                string route;var proxy=PublicFeedTransport.FindUsableProxy(new Uri(release.Url),out route);
                using(var handler=new HttpClientHandler {AllowAutoRedirect=false,UseProxy=proxy!=null,Proxy=proxy})
                using(var client=new HttpClient(handler) {Timeout=Timeout.InfiniteTimeSpan})
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                    deadline.CancelAfter(TimeSpan.FromMinutes(20));
                    Uri uri=new Uri(release.Url);
                    for(int redirect=0;redirect<6;redirect++) {
                        if(!Allowed(uri))throw new InvalidDataException("更新下载跳转地址无效");
                        using(var request=new HttpRequestMessage(HttpMethod.Get,uri)) {
                            request.Headers.UserAgent.ParseAdd("CodexAccountDock-Updater/1.0");
                            if(offset>0)request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(offset,null);
                            using(var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token))
                            using(var abort=deadline.Token.Register(delegate {response.Dispose();})) {
                                if((int)response.StatusCode>=300 && (int)response.StatusCode<400) {
                                    if(response.Headers.Location==null)throw new InvalidDataException("下载跳转缺少地址");
                                    uri=new Uri(uri,response.Headers.Location);continue;
                                }
                                response.EnsureSuccessStatusCode();
                                if(response.StatusCode==HttpStatusCode.PartialContent) {
                                    if(response.Content.Headers.ContentRange==null || response.Content.Headers.ContentRange.From!=offset)throw new InvalidDataException("断点续传位置不一致");
                                } else offset=0;
                                using(var input=await response.Content.ReadAsStreamAsync())
                                using(var output=new FileStream(part,offset==0?FileMode.Create:FileMode.Append,FileAccess.Write,FileShare.None,65536,true)) {
                                    byte[] buffer=new byte[65536];long total=offset;int count;DateTime last=DateTime.MinValue;
                                    while((count=await input.ReadAsync(buffer,0,buffer.Length,deadline.Token))>0) {
                                        total+=count;if(total>release.Bytes)throw new InvalidDataException("下载文件超过发布大小");
                                        await output.WriteAsync(buffer,0,count,deadline.Token);
                                        if((DateTime.UtcNow-last).TotalMilliseconds>150){progress(total);last=DateTime.UtcNow;}
                                    }
                                    progress(total);
                                }
                                break;
                            }
                        }
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if(!await Verify(part,release)){if(File.Exists(part))File.Delete(part);throw new InvalidDataException("安装包完整性校验失败，请重新下载");}
            if(File.Exists(ready))File.Delete(ready);
            File.Move(part,ready);return ready;
        }
        private sealed class UpdateProgress:Control
        {
            private int value;
            internal int Value {get{return value;}set{this.value=Math.Max(0,Math.Min(1000,value));Invalidate();}}
            internal UpdateProgress(){DoubleBuffered=true;}
            protected override void OnPaint(PaintEventArgs e)
            {
                PlanVisualPainting.PaintBackdrop(this,e.Graphics);
                var box=new Rectangle(0,3,Math.Max(1,Width-1),Math.Max(1,Height-6));
                e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using(var shape=GraphicsExtensions.CreateRoundedPath(box,4))using(var brush=new SolidBrush(Color.FromArgb(80,ThemeVisual.Current.PanelBottom)))e.Graphics.FillPath(brush,shape);
                if(value>0)using(var shape=GraphicsExtensions.CreateRoundedPath(new Rectangle(0,3,Math.Max(1,box.Width*value/1000),box.Height),4))using(var brush=new SolidBrush(ThemeVisual.Current.Accent))e.Graphics.FillPath(brush,shape);
            }
        }
        private sealed class SettingsLabel:Label
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                float size=Font.SizeInPoints*e.Graphics.DpiY/72f;
                AppTypography.Draw(e.Graphics,Text,size,FontStyle.Bold,ClientRectangle,ForeColor,StringAlignment.Near,true,"华文楷体");
            }
        }
        private sealed class SettingsReading:LibraryGlass
        {
            internal SettingsReading(){Font=new Font("华文楷体",13,FontStyle.Bold);}
            private readonly List<string> lines=new List<string>();
            private string cachedText;private int cachedWidth;
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;PlanVisualPainting.PaintBackdrop(this,g);
                ReferenceGlass.DrawOverview(g,new Rectangle(2,2,Width-5,Height-5));
                int width=Math.Max(1,Width-52);
                float pixels=Font.SizeInPoints*g.DpiY/72f;
                if(cachedText!=Text || cachedWidth!=width) {
                    lines.Clear();
                    using(var cn=new Font("华文楷体",pixels,FontStyle.Bold,GraphicsUnit.Pixel))
                    using(var latin=new Font(AppTypography.LatinFamily,pixels,FontStyle.Bold,GraphicsUnit.Pixel))
                    using(var format=(StringFormat)StringFormat.GenericTypographic.Clone()) {
                        foreach(string paragraph in (Text??"").Replace("\r","").Split('\n')) {
                            string line="";
                            foreach(char character in paragraph) {
                                string next=line+character;float measured=0;
                                foreach(var run in AppTypography.Runs(next))measured+=g.MeasureString(run.Value,run.Key?cn:latin,2000,format).Width;
                                if(measured>width && line.Length>0){lines.Add(line);line=character.ToString();}else line=next;
                            }
                            lines.Add(line);
                        }
                    }
                    cachedText=Text;cachedWidth=width;
                }
                int pitch=(int)Math.Ceiling(pixels*1.7f);maximum=Math.Max(0,lines.Count*pitch+44-Height);scroll=Math.Min(scroll,maximum);
                var state=g.Save();g.SetClip(new Rectangle(24,20,width,Math.Max(1,Height-40)));
                for(int i=0;i<lines.Count;i++) {
                    float y=20+i*pitch-scroll;if(y+pitch<20 || y>Height-20)continue;
                    AppTypography.Draw(g,lines[i],pixels,FontStyle.Bold,new RectangleF(24,y,width,pitch),Color.White,StringAlignment.Near,false,"华文楷体");
                }
                g.Restore(state);Bar(g);
            }
            protected override void OnTextChanged(EventArgs e){scroll=0;Invalidate();base.OnTextChanged(e);}
        }
        private sealed class SettingToggle:Control
        {
            internal string Title,Detail;
            internal bool Checked;
            internal SettingToggle(){DoubleBuffered=true;Cursor=Cursors.Hand;TabStop=true;AccessibleRole=AccessibleRole.CheckButton;}
            protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.KeyCode==Keys.Space){OnClick(EventArgs.Empty);e.Handled=true;}}
            protected override void OnPaint(PaintEventArgs e)
            {
                PlanVisualPainting.PaintBackdrop(this,e.Graphics);
                ReferenceGlass.DrawOverview(e.Graphics,new Rectangle(2,2,Width-5,Height-5));
                var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                AppTypography.Draw(g,Title,19,FontStyle.Bold,new Rectangle(24,16,Math.Max(1,Width-125),30),Color.White,StringAlignment.Near,true,"华文楷体");
                AppTypography.Draw(g,Detail,15,FontStyle.Bold,new Rectangle(24,51,Math.Max(1,Width-125),27),Color.FromArgb(225,Color.White),StringAlignment.Near,true,"华文楷体");
                var track=new Rectangle(Width-76,Height/2-14,54,28);
                Color active=ThemeVisual.Blend(ThemeVisual.Current.ButtonBottom,ThemeVisual.Current.Accent,.27f);
                using(var path=GraphicsExtensions.CreateRoundedPath(track,14))using(var fill=new SolidBrush(Checked?active:Color.FromArgb(150,ThemeVisual.Current.PanelBottom)))using(var edge=new Pen(Color.FromArgb(140,ThemeVisual.Current.Rim),1)){g.FillPath(fill,path);g.DrawPath(edge,path);}
                using(var fill=new SolidBrush(Color.FromArgb(Enabled?255:140,Color.White)))g.FillEllipse(fill,track.X+(Checked?29:3),track.Y+3,22,22);
                if(Focused)ControlPaint.DrawFocusRectangle(g,new Rectangle(6,6,Width-12,Height-12));
            }
        }
        private sealed class UpdateWindow:DockedGlassWindow,IPlanBackdropLayer
        {
            private readonly SettingsLabel version=new SettingsLabel(),status=new SettingsLabel();
            private readonly SettingsReading notes=new SettingsReading();
            private readonly UpdateProgress progress=new UpdateProgress();
            private readonly Button check,download,install;
            private Release release;private string ready;private CancellationTokenSource operation;private bool busy;
            private static Font SettingsFont(float points){return new Font("华文楷体",points,FontStyle.Bold);}
            private static Button MakeButton(string text){return new PlanGlassButton {ChineseFontFamily="华文楷体",Text=text,Radius=16,Font=SettingsFont(13),Margin=new Padding(5,7,5,7)};}
            private readonly Panel content=new Panel {Dock=DockStyle.Fill,BackColor=Color.Transparent};
            private readonly List<Control> pages=new List<Control>();
            private readonly List<PlanGlassButton> tabs=new List<PlanGlassButton>();
            private readonly AccountPopup owner;
            private readonly SettingsLabel saved=new SettingsLabel {Dock=DockStyle.Fill,Text="设置自动保存",TextAlign=ContentAlignment.MiddleLeft};
            private static Color HeadingInk {get{return Color.White;}}
            public void PaintPlanBackdropLayer(Graphics graphics,Rectangle bounds)
            {
                if(content.Parent!=null) {
                    Point point=PlanVisualPainting.RootOrigin(content,this);
                    ReferenceGlass.DrawOverview(graphics,new Rectangle(20,28,Width-40,Math.Max(1,point.Y-30)),false,true);
                    ReferenceGlass.DrawOverview(graphics,new Rectangle(20,point.Y+8,Width-40,Math.Max(1,content.Height-8)),false,true);
                }
                ReferenceGlass.DrawOverview(graphics,new Rectangle(20,Height-62,Width-40,36),false,true);
            }
            protected override void OnPaintBackground(PaintEventArgs e){PlanVisualPainting.PaintBackdrop(this,e.Graphics);}
            private static SettingsLabel Caption(string text,int size)
            {return new SettingsLabel {Text=text,Font=SettingsFont(size),ForeColor=HeadingInk,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,BackColor=Color.Transparent};}
            private static TableLayoutPanel Page(params int[] heights)
            {
                var panel=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=heights.Length,BackColor=Color.Transparent,Padding=new Padding(6,16,6,0)};
                foreach(int height in heights)panel.RowStyles.Add(new RowStyle(height==0?SizeType.Percent:SizeType.Absolute,height==0?100:height));
                return panel;
            }
            private Control Toggle(string title,string detail,bool value,Action<bool> changed,bool enabled)
            {
                var toggle=new SettingToggle {Dock=DockStyle.Fill,Title=title,Detail=detail,Checked=value,Enabled=enabled,Margin=new Padding(0,5,0,5)};
                toggle.Click+=delegate {try{changed(!toggle.Checked);toggle.Checked=!toggle.Checked;saved.Text="设置已保存";}catch(Exception ex){saved.Text="保存失败 · "+ex.Message;}toggle.Invalidate();};
                return toggle;
            }
            internal UpdateWindow(AccountPopup host=null)
            {
                owner=host;Text="软件设置";Size=new Size(620,780);MinimumSize=new Size(460,660);Padding=new Padding(26);
                var layout=Page(64,56,0,48);
                var heading=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,BackColor=Color.Transparent};
                heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,48));
                heading.Controls.Add(Caption("软件设置",24),0,0);
                var close=MakeButton("×");close.Dock=DockStyle.Fill;close.Click+=delegate {Close();};heading.Controls.Add(close,1,0);
                layout.Controls.Add(heading,0,0);
                var navigation=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=3,BackColor=Color.Transparent};
                int index=0;
                foreach(string title in new[]{"启动与常规","外观与背景","更新与维护"}) {
                    navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
                    int pageIndex=index;var tab=new PlanGlassButton {ChineseFontFamily="华文楷体",Text=title,Radius=18,Font=SettingsFont(13),Dock=DockStyle.Fill,Margin=new Padding(5,5,5,5)};
                    tab.Click+=delegate {SelectPage(pageIndex);};tabs.Add(tab);navigation.Controls.Add(tab,index++,0);
                }
                layout.Controls.Add(navigation,0,1);layout.Controls.Add(content,0,2);
                var general=Page(44,104,104,76,190,0);
                general.Controls.Add(Caption("启动与更新提醒",17),0,0);
                general.Controls.Add(Toggle("登录 Windows 时启动","启动后驻留系统托盘",owner!=null && owner.SettingsContext!=null && owner.SettingsContext.StartWithWindows,delegate(bool value){owner.SettingsContext.SetStartup(value);if(owner.SettingsContext.StartWithWindows!=value)throw new IOException("开机启动设置未生效");},owner!=null && owner.SettingsContext!=null),0,1);
                general.Controls.Add(Toggle("自动检查新版本","只检查与提醒，下载由你开始",Automatic,delegate(bool value){Automatic=value;},true),0,2);
                var openUpdates=MakeButton("查看版本与更新内容  ›");openUpdates.Dock=DockStyle.Fill;openUpdates.Click+=delegate {SelectPage(2);};general.Controls.Add(openUpdates,0,3);
                general.Controls.Add(new SettingsReading {Text="当前版本  "+Current.ToString(3)+" · "+Edition+"\r\n\r\n快捷唤出  Ctrl + Alt + D\r\n关闭主窗口后可从系统托盘找回。",Dock=DockStyle.Fill},0,4);
                var appearance=Page(40,64,64,64,64,64,0);
                appearance.Controls.Add(Caption("主题与玻璃外观",17),0,0);
                string[] commands={"theme","background","glass","default","video"};string[] labels={"主题典藏 · 山河与四季  ›","更换背景 · 图片或视频  ›","背景亮度与玻璃不透明度  ›","恢复默认白龙背景","播放 / 暂停动态背景"};
                for(int i=0;i<commands.Length;i++) {
                    string command=commands[i];var button=MakeButton(labels[i]);button.Dock=DockStyle.Fill;button.Enabled=owner!=null;
                    button.Click+=delegate {try{owner.OpenAppearanceSetting(command);RefreshGlass();saved.Text="外观已更新";}catch(Exception ex){saved.Text=ex.Message;}};
                    appearance.Controls.Add(button,0,i+1);
                }
                appearance.Controls.Add(Toggle("四季微动","背景中的轻微动态效果",ThemeSelection.Motion,delegate(bool value){ThemeSelection.Motion=value;if(owner!=null)owner.Invalidate(true);},true),0,6);
                var updates=Page(40,46,24,0,54,54,50);
                updates.Controls.Add(Caption("软件更新",17),0,0);
                version.Text="当前 "+Current.ToString(3)+" · "+Edition;version.Dock=DockStyle.Fill;version.Font=SettingsFont(13);version.ForeColor=HeadingInk;version.TextAlign=ContentAlignment.MiddleLeft;
                updates.Controls.Add(version,0,1);progress.Dock=DockStyle.Fill;updates.Controls.Add(progress,0,2);
                notes.Font=SettingsFont(13);notes.Dock=DockStyle.Fill;notes.Text="更新内容\r\n\r\n点击检查更新，读取 GitHub 最新正式版。\r\n\r\n下载时显示进度，支持暂停与继续。校验完成后，可以打开安装器更新当前目录。";updates.Controls.Add(notes,0,3);
                status.Dock=DockStyle.Fill;status.Font=SettingsFont(11);status.ForeColor=HeadingInk;status.Text="尚未检查";status.TextAlign=ContentAlignment.MiddleLeft;updates.Controls.Add(status,0,4);
                check=MakeButton("检查更新");download=MakeButton("下载更新");install=MakeButton("安装更新并退出");
                var actions=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,BackColor=Color.Transparent};actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));check.Dock=download.Dock=DockStyle.Fill;actions.Controls.Add(check,0,0);actions.Controls.Add(download,1,0);updates.Controls.Add(actions,0,5);
                var finish=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,BackColor=Color.Transparent};finish.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));finish.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));install.Dock=DockStyle.Fill;
                var github=MakeButton("GitHub 发行页 ↗");github.Dock=DockStyle.Fill;github.Click+=delegate {Process.Start(new ProcessStartInfo(Repository+"/releases/latest"){UseShellExecute=true});};finish.Controls.Add(install,0,0);finish.Controls.Add(github,1,0);updates.Controls.Add(finish,0,6);
                foreach(var page in new[]{general,appearance,updates}){pages.Add(page);content.Controls.Add(page);}
                saved.Font=SettingsFont(11);saved.ForeColor=HeadingInk;layout.Controls.Add(saved,0,3);Controls.Add(layout);SelectPage(0);
                download.Enabled=install.Enabled=false;
                check.Click+=async delegate {await CheckNow();};download.Click+=async delegate {if(busy){if(operation!=null)operation.Cancel();return;}await DownloadNow();};install.Click+=async delegate {await InstallNow();};
                FormClosing+=delegate {if(operation!=null)operation.Cancel();};
            }
            internal void SelectPage(int index)
            {
                for(int i=0;i<pages.Count;i++){pages[i].Visible=i==index;tabs[i].Active=i==index;tabs[i].Invalidate();}
                pages[index].BringToFront();
            }
            private async Task CheckNow()
            {
                if(busy)return;busy=true;check.Enabled=download.Enabled=install.Enabled=false;
                operation=new CancellationTokenSource();status.Text="正在读取 GitHub 发行信息…";
                try {release=await Check(operation.Token);if(IsDisposed)return;ready=null;notes.Text=ReadableNotes(release.Notes);version.Text="当前 "+Current.ToString(3)+"    最新 "+release.Version+" · "+Edition;status.Text=release.Version>Current?"发现更新 · 点击下载获取对应安装包":"当前已是最新版本";download.Enabled=release.Version>Current;progress.Value=0;}
                catch(Exception ex){if(!IsDisposed)status.Text="检查未完成 · "+ex.Message;}
                finally {busy=false;if(!IsDisposed)check.Enabled=true;operation.Dispose();operation=null;}
            }
            private async Task DownloadNow()
            {
                if(release==null)return;busy=true;check.Enabled=false;download.Text="暂停下载";operation=new CancellationTokenSource();
                try {ready=await Download(release,delegate(long bytes){if(IsDisposed)return;progress.Value=(int)(bytes*1000/release.Bytes);status.Text="正在下载 "+(bytes/1000000d).ToString("0.0")+" / "+(release.Bytes/1000000d).ToString("0.0")+" MB";},operation.Token);if(!IsDisposed){status.Text="下载完成 · SHA256 校验通过";install.Enabled=true;}}
                catch(OperationCanceledException){if(!IsDisposed)status.Text="下载已暂停，可继续下载";}
                catch(Exception ex){if(!IsDisposed)status.Text=operation.IsCancellationRequested?"下载已暂停，可继续下载":"下载未完成 · "+ex.Message;}
                finally {busy=false;if(!IsDisposed){check.Enabled=true;download.Text=ready==null?"继续下载":"重新校验下载";}operation.Dispose();operation=null;}
            }
            private async Task InstallNow()
            {
                if(busy || ready==null || release==null)return;
                if(!await Verify(ready,release)){status.Text="安装文件校验失败，请重新下载";install.Enabled=false;return;}
                if(MessageBox.Show(this,"将退出账号助手并打开安装器。\r\n安装目录："+PortablePaths.Root+"\r\n请在安装器中确认更新，账号数据将保留。","安装更新",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
                try {Process.Start(new ProcessStartInfo(ready,"--update-target \""+PortablePaths.Root.TrimEnd('\\')+"\""){UseShellExecute=true});Application.Exit();}
                catch(Exception ex){status.Text="安装器未能启动 · "+ex.Message;}
            }
        }
        internal static int SelfTest()
        {
            try {
                string name="CodexAccountDock-v9.0.0-"+Edition+"-Setup.exe";
                string json="{\"tag_name\":\"v9.0.0\",\"assets\":[{\"name\":\""+name+"\",\"size\":123,\"digest\":\"sha256:"+new string('a',64)+"\",\"browser_download_url\":\""+Repository+"/releases/download/v9.0.0/"+name+"\"}]}";
                if(Parse(json,Edition).Version!=new Version(9,0,0))throw new Exception("Version parsing");
                bool rejected=false;try{Parse(json.Replace("sha256:","md5:"),Edition);}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Missing checksum accepted");
                rejected=false;try{Parse(json.Replace("github.com/mtlwlkqy20-blip","evil.example/mtlwlkqy20-blip"),Edition);}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Foreign download accepted");
                if(Allowed(new Uri("https://evil.example/a")) || Allowed(new Uri("http://github.com/a")))throw new Exception("Redirect validation");
                long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if(RecoveryText(now-60,DateTimeOffset.UtcNow.ToString("o"))!="周期时间待官方更新" || RecoveryText(0,"")!="恢复时间待查询" || RecoveryText(now-60,"")!="已到恢复时间 · 请刷新")throw new Exception("Recovery display");
                Console.WriteLine("UPDATE_TEST_OK version edition exact_url sha256_required redirect_allowlist recovery_fresh_and_stale no_network no_install");return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
        }
        internal static int LiveTest()
        {
            try {
                var release=Check(CancellationToken.None).GetAwaiter().GetResult();
                string folder=Path.Combine(PortablePaths.Root,"qa-download");
                string file=Download(release,delegate(long bytes){},CancellationToken.None,folder).GetAwaiter().GetResult();
                string resumeFolder=Path.Combine(folder,"resume-test");Directory.CreateDirectory(resumeFolder);
                string resumeFile=Path.Combine(resumeFolder,release.Name);
                if(File.Exists(resumeFile))File.Delete(resumeFile);
                using(var input=File.OpenRead(file))using(var partial=File.Create(resumeFile+".part")) {
                    byte[] buffer=new byte[1024*1024];int count=input.Read(buffer,0,buffer.Length);partial.Write(buffer,0,count);
                }
                Download(release,delegate(long bytes){},CancellationToken.None,resumeFolder).GetAwaiter().GetResult();
                Console.WriteLine("UPDATE_DOWNLOAD_OK version="+release.Version+" edition="+Edition+" bytes="+release.Bytes+" sha256_verified no_install");return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException().Message);return 1;}
        }
    }
}
