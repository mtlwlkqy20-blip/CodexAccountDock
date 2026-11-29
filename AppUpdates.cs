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
        private static Font SettingsFont(float points)
        {return new Font("华文楷体",points*96f/72f,FontStyle.Bold,GraphicsUnit.Pixel);}

        private static float SettingsScale(Control control)
        {var window=control.FindForm() as UpdateWindow;return window==null?1f:window.LayoutScale;}

        private static int ScalePixels(int pixels,float scale)
        {return (int)Math.Round(pixels*scale);}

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
        {return Parse(await PublicFeedTransport.FetchJsonAsync(Endpoint,token,true),Edition);}
        private static string ReadableNotes(string text)
        {
            text=System.Text.RegularExpressions.Regex.Replace(text??"","!\\[[^\\]]*\\]\\([^)]+\\)","");
            text=System.Text.RegularExpressions.Regex.Replace(text,"\\[([^\\]]+)\\]\\([^)]+\\)","$1");
            text=System.Text.RegularExpressions.Regex.Replace(text,"(?m)^#{1,6}\\s+","");
            text=text.Replace("**","").Replace("`","").Trim();
            return System.Text.RegularExpressions.Regex.Replace(text,@"(?:\r?\n[ \t]*){3,}","\r\n\r\n");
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
            protected override void OnPaintBackground(PaintEventArgs e)
            {
                PlanVisualPainting.PaintBackdrop(this,e.Graphics);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var box=new Rectangle(0,3,Math.Max(1,Width-1),Math.Max(1,Height-6));
                e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using(var shape=GraphicsExtensions.CreateRoundedPath(box,4))using(var brush=new SolidBrush(Color.FromArgb(80,ThemeVisual.Current.PanelBottom)))e.Graphics.FillPath(brush,shape);
                if(value>0)using(var shape=GraphicsExtensions.CreateRoundedPath(new Rectangle(0,3,Math.Max(1,box.Width*value/1000),box.Height),4))using(var brush=new SolidBrush(ThemeVisual.Current.Accent))e.Graphics.FillPath(brush,shape);
            }
        }
        private sealed class SettingsLabel:Label
        {
            internal SettingsLabel(){DoubleBuffered=true;SetStyle(ControlStyles.SupportsTransparentBackColor,false);}
            protected override void OnPaintBackground(PaintEventArgs e){PlanVisualPainting.PaintBackdrop(this,e.Graphics);}
            protected override void OnPaint(PaintEventArgs e)
            {
                float size=Font.Size;
                AppTypography.Draw(e.Graphics,Text,size,FontStyle.Bold,ClientRectangle,ForeColor,StringAlignment.Near,true,"华文楷体");
            }
        }
        private sealed class SettingsGrid:TableLayoutPanel
        {
            internal SettingsGrid(){DoubleBuffered=true;SetStyle(ControlStyles.SupportsTransparentBackColor,false);}
            protected override void OnPaintBackground(PaintEventArgs e){PlanVisualPainting.PaintBackdrop(this,e.Graphics);}
        }
        private sealed class SettingsPane:Panel
        {
            internal SettingsPane(){DoubleBuffered=true;AutoScroll=true;SetStyle(ControlStyles.SupportsTransparentBackColor,false);}
            protected override void OnPaintBackground(PaintEventArgs e){PlanVisualPainting.PaintBackdrop(this,e.Graphics);}
            protected override void OnScroll(ScrollEventArgs e){base.OnScroll(e);Invalidate(true);}
        }
        private sealed class SettingsReading:LibraryGlass
        {
            internal SettingsReading(){Font=SettingsFont(13);}
            private readonly List<string> lines=new List<string>();
            private string cachedText;private int cachedWidth;private float cachedPixels;
            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var g=e.Graphics;PlanVisualPainting.PaintBackdrop(this,g);
                if(Width>5 && Height>5)ReferenceGlass.DrawOverview(g,new Rectangle(2,2,Width-5,Height-5),false,true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                float scale=SettingsScale(this);
                int left=ScalePixels(24,scale),top=ScalePixels(14,scale);
                int width=Math.Max(1,Width-ScalePixels(52,scale));
                float pixels=Font.Size;
                if(cachedText!=Text || cachedWidth!=width || cachedPixels!=pixels) {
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
                    cachedText=Text;cachedWidth=width;cachedPixels=pixels;
                }
                int pitch=(int)Math.Ceiling(pixels*1.7f);maximum=Math.Max(0,lines.Count*pitch+2*top-Height);scroll=Math.Min(scroll,maximum);
                var state=g.Save();g.SetClip(new Rectangle(left,top,width,Math.Max(1,Height-2*top)),System.Drawing.Drawing2D.CombineMode.Intersect);
                for(int i=0;i<lines.Count;i++) {
                    float y=top+i*pitch-scroll;if(y+pitch<top || y>Height-top)continue;
                    AppTypography.Draw(g,lines[i],pixels,FontStyle.Bold,new RectangleF(left,y,width,pitch),Color.White,StringAlignment.Near,false,"华文楷体");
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
            protected override void OnPaintBackground(PaintEventArgs e)
            {
                PlanVisualPainting.PaintBackdrop(this,e.Graphics);
                if(Width>5 && Height>5)ReferenceGlass.DrawOverview(e.Graphics,new Rectangle(2,2,Width-5,Height-5),false,true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float scale=SettingsScale(this);
                int left=ScalePixels(22,scale),textWidth=Math.Max(1,Width-ScalePixels(123,scale));
                AppTypography.Draw(g,Title,19*scale,FontStyle.Bold,new Rectangle(left,ScalePixels(12,scale),textWidth,ScalePixels(28,scale)),Color.White,StringAlignment.Near,true,"华文楷体");
                AppTypography.Draw(g,Detail,15*scale,FontStyle.Bold,new Rectangle(left,ScalePixels(42,scale),textWidth,ScalePixels(23,scale)),Color.FromArgb(225,Color.White),StringAlignment.Near,true,"华文楷体");
                var track=new Rectangle(Width-ScalePixels(76,scale),Height/2-ScalePixels(14,scale),ScalePixels(54,scale),ScalePixels(28,scale));
                Color active=ThemeVisual.Blend(ThemeVisual.Current.ButtonBottom,ThemeVisual.Current.Accent,.27f);
                using(var path=GraphicsExtensions.CreateRoundedPath(track,track.Height/2))using(var fill=new SolidBrush(Checked?active:Color.FromArgb(150,ThemeVisual.Current.PanelBottom)))using(var edge=new Pen(Color.FromArgb(140,ThemeVisual.Current.Rim),1)){g.FillPath(fill,path);g.DrawPath(edge,path);}
                int inset=ScalePixels(3,scale),knob=track.Height-2*inset;
                using(var fill=new SolidBrush(Color.FromArgb(Enabled?255:140,Color.White)))g.FillEllipse(fill,Checked?track.Right-inset-knob:track.Left+inset,track.Y+inset,knob,knob);
                if(Focused)ControlPaint.DrawFocusRectangle(g,new Rectangle(6,6,Width-12,Height-12));
            }
        }
        internal sealed class UpdateWindow:DockedGlassWindow,IPlanBackdropFrame
        {
            internal static readonly Size PreferredWindowSize=new Size(640,688);
            private readonly SettingsLabel version=new SettingsLabel(),status=new SettingsLabel();
            private readonly SettingsReading notes=new SettingsReading();
            private readonly UpdateProgress progress=new UpdateProgress();
            private readonly Button check,download,install;
            private Release release;private string ready;private CancellationTokenSource operation;private bool busy;
            private static Button MakeButton(string text){return new PlanGlassButton {ChineseFontFamily="华文楷体",Text=text,Radius=16,Font=SettingsFont(13),Margin=new Padding(5,7,5,7)};}
            private readonly Panel content=new SettingsPane {Dock=DockStyle.Fill};
            private Bitmap backdrop;
            private string backdropKey;
            private Control settingsLayout;
            private readonly List<Action<float>> rescale=new List<Action<float>>();
            private readonly Dictionary<Control,Font> scaledFonts=new Dictionary<Control,Font>();
            internal float LayoutScale {get;private set;}
            private readonly List<Control> pages=new List<Control>();
            private readonly List<PlanGlassButton> tabs=new List<PlanGlassButton>();
            private readonly AccountPopup owner;
            private string notice="设置自动保存";
            private static Color HeadingInk {get{return Color.White;}}
            private void SetNotice(string text)
            {
                notice=text;
                backdropKey=null;
                Invalidate(true);
            }
            public void PaintBackdropFrame(Graphics graphics,Point origin)
            {
                Size size=ClientSize;
                if(size.Width<1 || size.Height<1)return;
                Point point=PlanVisualPainting.RootOrigin(content,this);
                string key=size+"|"+point.Y+"|"+content.Height+"|"+ThemeSelection.Current+"|"+
                    AppearanceOptions.Brightness+"|"+AppearanceOptions.GlassAlpha(145)+"|"+DynamicBackground.FrameVersion;
                if(backdrop==null || backdropKey!=key)
                {
                    if(backdrop!=null)backdrop.Dispose();
                    backdrop=new Bitmap(size.Width,size.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    using(Graphics frame=Graphics.FromImage(backdrop))
                    {
                        frame.Clear(ThemeVisual.Current.PanelBottom);
                        GlassBackdrop.DrawReferenceBackground(frame,new Rectangle(Point.Empty,size),false);
                        frame.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        if(content.Parent!=null && size.Width>40)
                        {
                            int inset=ScalePixels(17,LayoutScale),textInset=2*inset;
                            int footerY=size.Height-ScalePixels(51,LayoutScale);
                            if(size.Width>2*inset && size.Height>2*inset)
                                ReferenceGlass.DrawOverview(frame,new Rectangle(inset,inset,size.Width-2*inset-1,size.Height-2*inset-1),false,true);
                            using(var divider=new Pen(Color.FromArgb(106,ThemeVisual.Current.Rim)))
                            {
                                frame.DrawLine(divider,textInset,point.Y+2,size.Width-textInset-1,point.Y+2);
                                frame.DrawLine(divider,textInset,footerY,size.Width-textInset-1,footerY);
                            }
                            AppTypography.Draw(frame,notice,15*LayoutScale,FontStyle.Bold,new Rectangle(textInset,footerY+3,size.Width-2*textInset,ScalePixels(25,LayoutScale)),Color.White,StringAlignment.Near,true,"华文楷体");
                        }
                    }
                    backdropKey=key;
                }
                graphics.DrawImageUnscaled(backdrop,-origin.X,-origin.Y);
            }
            protected override void OnPaintBackground(PaintEventArgs e){PaintBackdropFrame(e.Graphics,Point.Empty);}
            internal override void RefreshGlass(){backdropKey=null;base.RefreshGlass();}
            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                if(disposing)
                {
                    if(backdrop!=null){backdrop.Dispose();backdrop=null;}
                    foreach(Font font in scaledFonts.Values)font.Dispose();
                    scaledFonts.Clear();
                }
            }
            private static SettingsLabel Caption(string text,int size)
            {return new SettingsLabel {Text=text,Font=SettingsFont(size),ForeColor=HeadingInk,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};}
            private static TableLayoutPanel Page(params int[] heights)
            {
                var panel=new SettingsGrid {Dock=DockStyle.Fill,ColumnCount=1,RowCount=heights.Length,Padding=new Padding(6,10,6,0)};
                foreach(int height in heights)panel.RowStyles.Add(new RowStyle(height==0?SizeType.Percent:SizeType.Absolute,height==0?100:height));
                return panel;
            }
            private Control Toggle(string title,string detail,bool value,Action<bool> changed,bool enabled)
            {
                var toggle=new SettingToggle {Dock=DockStyle.Fill,Title=title,Detail=detail,Checked=value,Enabled=enabled,Margin=new Padding(0,5,0,5)};
                toggle.Click+=delegate {try{changed(!toggle.Checked);toggle.Checked=!toggle.Checked;SetNotice("设置已保存");}catch(Exception ex){SetNotice("保存失败 · "+ex.Message);}toggle.Invalidate();};
                return toggle;
            }
            internal UpdateWindow(AccountPopup host=null)
            {
                owner=host;Text="软件设置";AutoScaleMode=AutoScaleMode.None;LayoutScale=1;
                Size=PreferredWindowSize;MinimumSize=new Size(460,620);Padding=new Padding(24,18,24,18);
                var layout=Page(55,50,0,35);
                var heading=new SettingsGrid {Dock=DockStyle.Fill,ColumnCount=2};
                heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,48));
                heading.Controls.Add(Caption("软件设置",24),0,0);
                var close=MakeButton("×");close.Dock=DockStyle.Fill;close.Click+=delegate {Close();};heading.Controls.Add(close,1,0);
                layout.Controls.Add(heading,0,0);
                var navigation=new SettingsGrid {Dock=DockStyle.Fill,ColumnCount=3};
                int index=0;
                foreach(string title in new[]{"启动与常规","外观与背景","更新与维护"}) {
                    navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
                    int pageIndex=index;var tab=new PlanGlassButton {ChineseFontFamily="华文楷体",Text=title,Radius=18,Font=SettingsFont(13),Dock=DockStyle.Fill,Margin=new Padding(5,5,5,5)};
                    tab.Click+=delegate {SelectPage(pageIndex);};tabs.Add(tab);navigation.Controls.Add(tab,index++,0);
                }
                layout.Controls.Add(navigation,0,1);layout.Controls.Add(content,0,2);
                var general=Page(38,88,88,58,134,22,36,110,56,0);
                general.Controls.Add(Caption("启动与更新提醒",17),0,0);
                general.Controls.Add(Toggle("登录 Windows 时启动","启动后驻留系统托盘",owner!=null && owner.SettingsContext!=null && owner.SettingsContext.StartWithWindows,delegate(bool value){owner.SettingsContext.SetStartup(value);if(owner.SettingsContext.StartWithWindows!=value)throw new IOException("开机启动设置未生效");},owner!=null && owner.SettingsContext!=null),0,1);
                general.Controls.Add(Toggle("自动检查新版本","只检查与提醒，下载由你开始",Automatic,delegate(bool value){Automatic=value;},true),0,2);
                var openUpdates=MakeButton("查看版本与更新内容  ›");openUpdates.Dock=DockStyle.Fill;openUpdates.Click+=delegate {SelectPage(2);};
                general.Controls.Add(openUpdates,0,3);
                general.Controls.Add(new SettingsReading {Text="当前版本  "+Current.ToString(3)+" · "+Edition+"\r\n快捷唤出  Ctrl + Alt + D\r\n关闭主窗口后可从系统托盘找回。",Dock=DockStyle.Fill},0,4);
                general.Controls.Add(Caption("本机文件与备份",17),0,6);
                general.Controls.Add(new SettingsReading {Text="账号、项目绑定和错峰计划保存在 data 文件夹。\r\n升级前可备份这个文件夹，换电脑后需重新登录。",Dock=DockStyle.Fill},0,7);
                general.Controls.Add(SettingsColumns(FolderAction("打开数据目录  ↗",PortablePaths.Data),FolderAction("打开程序目录  ↗",PortablePaths.Root)),0,8);
                var appearance=BuildAppearancePage();
                var updates=Page(38,32,29,12,32,0,62,62);
                updates.Controls.Add(Caption("软件更新",17),0,0);
                version.Text="当前版本  "+Current.ToString(3)+" · "+Edition;
                version.Dock=DockStyle.Fill;version.Font=SettingsFont(13);version.ForeColor=HeadingInk;
                updates.Controls.Add(version,0,1);
                status.Dock=DockStyle.Fill;status.Font=SettingsFont(12);status.ForeColor=HeadingInk;status.Text="尚未检查新版本";
                updates.Controls.Add(status,0,2);
                progress.Dock=DockStyle.Fill;progress.Visible=false;updates.Controls.Add(progress,0,3);
                updates.Controls.Add(Caption("版本说明",14),0,4);
                notes.Font=SettingsFont(13);notes.Dock=DockStyle.Fill;
                notes.Text="点击「检查更新」查看最新正式版的更新内容。\r\n有新版本时，可在这里下载安装。";
                updates.Controls.Add(notes,0,5);
                check=MakeButton("检查更新");download=MakeButton("下载更新");install=MakeButton("安装更新");
                ((PlanGlassButton)check).Active=true;
                var github=MakeButton("GitHub 发行页 ↗");
                foreach(Button action in new[]{check,download,github,install})action.Margin=new Padding(8,7,8,7);
                github.Click+=delegate {Process.Start(new ProcessStartInfo(Repository+"/releases/latest"){UseShellExecute=true});};
                updates.Controls.Add(SettingsColumns(check,download),0,6);
                updates.Controls.Add(SettingsColumns(github,install),0,7);
                foreach(var page in new[]{general,appearance,updates})
                {
                    page.Dock=DockStyle.Top;
                    pages.Add(page);
                    content.Controls.Add(page);
                }
                content.ClientSizeChanged+=delegate {FitPages();};
                settingsLayout=layout;
                RegisterLayout(this);
                RegisterChildren(layout);
                Controls.Add(layout);ApplyResponsiveLayout();SelectPage(0);
                download.Enabled=install.Enabled=false;
                check.Click+=async delegate {await CheckNow();};download.Click+=async delegate {if(busy){if(operation!=null)operation.Cancel();return;}await DownloadNow();};install.Click+=async delegate {await InstallNow();};
                FormClosing+=delegate {if(operation!=null)operation.Cancel();};
            }
            private static TableLayoutPanel SettingsColumns(params Control[] controls)
            {
                var row=new SettingsGrid {Dock=DockStyle.Fill,ColumnCount=controls.Length,RowCount=1,Margin=Padding.Empty};
                for(int i=0;i<controls.Length;i++)
                {
                    row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/controls.Length));
                    controls[i].Dock=DockStyle.Fill;
                    row.Controls.Add(controls[i],i,0);
                }
                return row;
            }
            private Button AppearanceAction(string caption,string command)
            {
                var button=MakeButton(caption);
                button.Enabled=owner!=null;
                button.Margin=new Padding(5,4,5,4);
                button.Click+=delegate {try{owner.OpenAppearanceSetting(command);RefreshGlass();}catch(Exception ex){SetNotice(ex.Message);}};
                return button;
            }
            private Button FolderAction(string caption,string path)
            {
                var button=MakeButton(caption);
                button.Click+=delegate {
                    try { Directory.CreateDirectory(path);Process.Start("explorer.exe", "\""+path+"\""); }
                    catch(Exception ex){SetNotice("无法打开目录 · "+ex.Message);}
                };
                return button;
            }
            private TableLayoutPanel BuildAppearancePage()
            {
                var page=Page(35,45,45,76,36,0);
                page.Controls.Add(Caption("背景与显示",17),0,0);
                page.Controls.Add(SettingsColumns(AppearanceAction("更换图片或视频  ›","background"),AppearanceAction("亮度与透明度  ›","glass")),0,1);
                page.Controls.Add(SettingsColumns(AppearanceAction("恢复白龙背景","default"),AppearanceAction("播放 / 暂停视频","video")),0,2);
                page.Controls.Add(Toggle("四季微动","背景中的轻微动态效果",ThemeSelection.Motion,delegate(bool value){ThemeSelection.Motion=value;if(owner!=null)owner.Invalidate(true);},true),0,3);
                page.Controls.Add(Caption("主题典藏",17),0,4);
                var choices=ThemeArt.Ids.Concat(new[]{"custom"}).ToArray();
                var gallery=new SettingsGrid {Dock=DockStyle.Fill,ColumnCount=3,RowCount=2};
                for(int i=0;i<3;i++)gallery.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
                for(int i=0;i<2;i++)gallery.RowStyles.Add(new RowStyle(SizeType.Percent,50));
                for(int i=0;i<choices.Length;i++)
                {
                    string id=choices[i];
                    var tile=new ThemeSelection.ThemeTile(id,true){Dock=DockStyle.Fill,Margin=new Padding(3,3,3,3)};
                    tile.Click+=delegate
                    {
                        if(id==ThemeSelection.Current)return;
                        if(owner!=null && !owner.ApplyTheme(id))return;
                        if(owner==null)ThemeSelection.Select(id,false);
                        RefreshGlass();
                        SetNotice("已应用 · "+ThemeSelection.Name);
                    };
                    gallery.Controls.Add(tile,i%3,i/3);
                }
                page.Controls.Add(gallery,0,5);
                return page;
            }
            internal void SelectPage(int index)
            {
                for(int i=0;i<pages.Count;i++){pages[i].Visible=i==index;tabs[i].Active=i==index;tabs[i].Invalidate();}
                pages[index].BringToFront();
                FitPages();
                content.AutoScrollPosition=Point.Empty;
                content.Invalidate(true);
            }
            private void FitPages()
            {
                for(int i=0;i<pages.Count;i++)
                {
                    int height=Math.Max(ScalePixels(i==0?640:430,LayoutScale),content.ClientSize.Height);
                    if(pages[i].Height!=height)pages[i].Height=height;
                }
            }
            private void RegisterChildren(Control control)
            {
                RegisterLayout(control);
                foreach(Control child in control.Controls)RegisterChildren(child);
            }
            private static Padding ScaledPadding(Padding padding,float scale)
            {
                return new Padding(ScalePixels(padding.Left,scale),ScalePixels(padding.Top,scale),
                    ScalePixels(padding.Right,scale),ScalePixels(padding.Bottom,scale));
            }
            private void RegisterLayout(Control control)
            {
                Padding padding=control.Padding,margin=control.Margin;
                rescale.Add(scale=>{control.Padding=ScaledPadding(padding,scale);control.Margin=ScaledPadding(margin,scale);});
                var table=control as SettingsGrid;
                if(table!=null)
                {
                    foreach(RowStyle row in table.RowStyles)if(row.SizeType==SizeType.Absolute)
                    {float height=row.Height;rescale.Add(scale=>row.Height=(float)Math.Round(height*scale));}
                    foreach(ColumnStyle column in table.ColumnStyles)if(column.SizeType==SizeType.Absolute)
                    {float width=column.Width;rescale.Add(scale=>column.Width=(float)Math.Round(width*scale));}
                }
                if(control is SettingsLabel || control is SettingsReading || control is PlanGlassButton)
                {
                    Font original=control.Font;
                    scaledFonts.Add(control,original);
                    float pixels=original.Size;
                    rescale.Add(scale=>{
                        var font=new Font("华文楷体",pixels*scale,FontStyle.Bold,GraphicsUnit.Pixel);
                        control.Font=font;
                        scaledFonts[control].Dispose();
                        scaledFonts[control]=font;
                    });
                }
                var tile=control as ThemeSelection.ThemeTile;
                if(tile!=null)rescale.Add(scale=>tile.CompactScale=scale);
            }
            protected override void OnClientSizeChanged(EventArgs e)
            {
                base.OnClientSizeChanged(e);
                ApplyResponsiveLayout();
            }
            private void ApplyResponsiveLayout()
            {
                if(settingsLayout==null || Disposing || IsDisposed)return;
                // Scale the whole layout from available pixels. Cap the scale by
                // the space needed for the longest page before resorting to scrolling.
                float fit=Math.Min(ClientSize.Width/640f,ClientSize.Height/835f);
                float next=Math.Max(.8f,Math.Min(2f,(float)Math.Floor(fit*20f)/20f));
                if(Math.Abs(next-LayoutScale)<.01f)return;
                LayoutScale=next;
                SuspendLayout();settingsLayout.SuspendLayout();
                try {foreach(Action<float> apply in rescale)apply(next);}
                finally {settingsLayout.ResumeLayout(true);ResumeLayout(true);}
                FitPages();backdropKey=null;Invalidate(true);
            }
            private async Task CheckNow()
            {
                if(busy)return;busy=true;check.Enabled=download.Enabled=install.Enabled=false;
                operation=new CancellationTokenSource();status.Text="正在检查 GitHub 正式版…";
                try {release=await Check(operation.Token);if(IsDisposed)return;ready=null;notes.Text=ReadableNotes(release.Notes);version.Text="当前 "+Current.ToString(3)+" · "+Edition+"      最新正式版 "+release.Version.ToString(3);status.Text=release.Version>Current?"发现新版本，可以下载更新":release.Version==Current?"已是最新正式版":"当前版本高于最新正式版";download.Enabled=release.Version>Current;progress.Value=0;progress.Visible=false;}
                catch(Exception ex){if(!IsDisposed)status.Text="检查未完成 · "+ex.Message;}
                finally {busy=false;if(!IsDisposed)check.Enabled=true;operation.Dispose();operation=null;}
            }
            private async Task DownloadNow()
            {
                if(release==null)return;busy=true;check.Enabled=false;download.Text="暂停下载";progress.Visible=true;operation=new CancellationTokenSource();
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
