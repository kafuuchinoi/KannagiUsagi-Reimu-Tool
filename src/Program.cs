using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ReimuTool
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
            bool created;
            using (var mutex=new Mutex(true,@"Local\KannagiUsagiReimuTool",out created))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (!created) {MessageBox.Show("工具已经打开，请在任务栏中切换到它。","灵梦一键替换");return;}
                try {using(var payload=new Payload(Assembly.GetExecutingAssembly())) Application.Run(new MainForm(payload));}
                catch (Exception ex) {MessageBox.Show(ex.Message,"无法打开工具",MessageBoxButtons.OK,MessageBoxIcon.Error);}
            }
        }
    }
    sealed class MainForm : Form
    {
        readonly Payload payload;
        readonly TextBox pathBox=new TextBox();
        readonly TextBox history=new TextBox();
        readonly Label state=new Label();
        readonly Label gameState=new Label();
        readonly CheckBox hide=new CheckBox();
        readonly Button enable=new Button(), restore=new Button(), browse=new Button(), launch=new Button(), backup=new Button();
        readonly ProgressBar progress=new ProgressBar();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
        bool working;
        string backupPath;
        string PreferenceFile {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KannagiUsagiReimuTool","game-path.txt");}}
        public MainForm(Payload payload)
        {
            this.payload=payload;
            Text="灵梦一键替换 · Kannagi Usagi";
            ClientSize=new Size(830,620);MinimumSize=Size;MaximumSize=Size;
            StartPosition=FormStartPosition.CenterScreen;MaximizeBox=false;
            Font=new Font("Microsoft YaHei UI",10);BackColor=Color.FromArgb(245,246,250);
            AutoScaleMode=AutoScaleMode.Dpi;
            var header=new Panel {Location=new Point(0,0),Size=new Size(830,116),BackColor=Color.FromArgb(33,36,56)};
            header.Controls.Add(Label("灵梦一键替换",new Point(28,23),new Size(760,39),23,Color.White,FontStyle.Bold));
            header.Controls.Add(Label("Kannagi Usagi  /  当前灵梦模型 · 小幅裙摆 · 可隐藏刀鞘",new Point(30,76),new Size(770,25),10,Color.FromArgb(206,211,230),FontStyle.Regular));
            Controls.Add(header);
            Controls.Add(Label("游戏目录",new Point(28,140),new Size(160,26),11,Color.FromArgb(40,43,57),FontStyle.Bold));
            pathBox.Location=new Point(30,176);pathBox.Size=new Size(645,30);pathBox.ReadOnly=true;pathBox.BackColor=Color.White;
            Controls.Add(pathBox);
            ButtonStyle(browse,"选择目录",new Rectangle(688,174,111,34),Color.White,Color.FromArgb(60,65,85));
            browse.Click+=delegate {
                using(var dialog=new FolderBrowserDialog {Description="选择 Kannagi Usagi 游戏根目录（包含 Chanbara 文件夹）",ShowNewFolderButton=false})
                {
                    if(Directory.Exists(pathBox.Text))dialog.SelectedPath=pathBox.Text;
                    if(dialog.ShowDialog(this)==DialogResult.OK)
                        try {SetPath(Installer.NormalizeGameRoot(dialog.SelectedPath));}catch(Exception ex){Error(ex.Message);}
                }
            };
            state.Location=new Point(30,225);state.Size=new Size(770,28);state.Font=new Font(Font.FontFamily,12,FontStyle.Bold);Controls.Add(state);
            gameState.Location=new Point(30,257);gameState.Size=new Size(770,24);gameState.ForeColor=Color.FromArgb(103,109,126);Controls.Add(gameState);
            hide.Text="隐藏左侧刀鞘";hide.Checked=true;hide.Location=new Point(31,300);hide.Size=new Size(240,28);Controls.Add(hide);
            Controls.Add(Label("裙摆已设为小幅摆动，保留自然垂落。",new Point(295,301),new Size(500,27),10,Color.FromArgb(103,109,126),FontStyle.Regular));
            ButtonStyle(enable,"一键启用灵梦",new Rectangle(30,347,242,58),Color.FromArgb(108,73,191),Color.White);
            ButtonStyle(restore,"恢复原角色",new Rectangle(294,347,242,58),Color.White,Color.FromArgb(57,62,84));
            ButtonStyle(launch,"启动游戏",new Rectangle(558,347,242,58),Color.FromArgb(39,121,111),Color.White);
            enable.Click+=async delegate {await Apply(true);};
            restore.Click+=async delegate {await Apply(false);};
            launch.Click+=delegate {
                try {
                    Installer.NormalizeGameRoot(pathBox.Text);
                    Process.Start(new ProcessStartInfo("steam://rungameid/2551500") {UseShellExecute=true});
                    Log("已请求 Steam 启动游戏。进入场景后自动生效。");
                } catch(Exception ex){Error(ex.Message);}
            };
            progress.Location=new Point(30,424);progress.Size=new Size(770,5);progress.Style=ProgressBarStyle.Marquee;progress.MarqueeAnimationSpeed=25;progress.Visible=false;Controls.Add(progress);
            history.Location=new Point(30,448);history.Size=new Size(770,109);history.Multiline=true;history.ReadOnly=true;history.ScrollBars=ScrollBars.Vertical;
            history.BorderStyle=BorderStyle.None;history.BackColor=Color.FromArgb(236,239,245);history.ForeColor=Color.FromArgb(65,73,91);Controls.Add(history);
            ButtonStyle(backup,"查看备份",new Rectangle(30,574,113,30),Color.White,Color.FromArgb(81,88,107));
            backup.Click+=delegate {
                try {
                    string p=backupPath;
                    if(String.IsNullOrEmpty(p))p=Path.Combine(Installer.NormalizeGameRoot(pathBox.Text),Installer.BinRelative.Replace('/','\\'),"ReimuToolBackups");
                    if(!Directory.Exists(p)){Log("还没有生成备份；首次启用时会自动备份。");return;}
                    Process.Start(new ProcessStartInfo(p) {UseShellExecute=true});
                }catch(Exception ex){Error(ex.Message);}
            };
            Controls.Add(Label("v"+Installer.Version+"   ·   游戏内：F6 启用 / F9 临时恢复",new Point(165,577),new Size(635,27),9,Color.FromArgb(111,117,133),FontStyle.Regular));
            Shown+=delegate {
                try {
                    string selected=File.Exists(PreferenceFile)?File.ReadAllText(PreferenceFile):null;
                    try {selected=Installer.NormalizeGameRoot(selected);}catch{selected=null;}
                    if(selected==null)foreach(var found in Installer.DetectGames()){selected=found;break;}
                    if(selected!=null)SetPath(selected);else{Log("未自动找到游戏，请点击“选择目录”。");RefreshState();}
                    Log("先退出游戏，再启用或恢复。每次修改前都会自动备份。");
                }catch(Exception ex){Log(ex.Message);RefreshState();}
            };
            timer.Interval=2000;timer.Tick+=delegate {if(!working)RefreshState();};timer.Start();
            FormClosing+=delegate(object sender,FormClosingEventArgs e){if(working){e.Cancel=true;Log("正在保存，请稍候完成。");}};
            FormClosed+=delegate{timer.Dispose();};
        }
        static Label Label(string text,Point point,Size size,float fontSize,Color color,FontStyle style)
        {return new Label {Text=text,Location=point,Size=size,ForeColor=color,Font=new Font("Microsoft YaHei UI",fontSize,style)};}
        void ButtonStyle(Button b,string text,Rectangle bounds,Color bg,Color fg)
        {
            b.Text=text;b.Bounds=bounds;b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderColor=Color.FromArgb(217,220,231);
            b.BackColor=bg;b.ForeColor=fg;b.Cursor=Cursors.Hand;b.Font=new Font(Font.FontFamily,bounds.Height>40?12:9,FontStyle.Bold);Controls.Add(b);
        }
        void SetPath(string path)
        {
            pathBox.Text=path;
            Directory.CreateDirectory(Path.GetDirectoryName(PreferenceFile));File.WriteAllText(PreferenceFile,path);
            RefreshState();
        }
        void RefreshState()
        {
            try {
                var status=new Installer(pathBox.Text,payload).Inspect();
                state.Text=status.Message;state.ForeColor=status.Enabled?Color.FromArgb(39,121,111):Color.FromArgb(80,83,105);
                gameState.Text=status.Running?"游戏正在运行，请退出游戏后应用修改。":"已准备好，可以启用或恢复。";
                enable.Enabled=!status.Running&&!working;restore.Enabled=!status.Running&&!working;launch.Enabled=!working;
            }catch {
                state.Text="请选择游戏目录";state.ForeColor=Color.FromArgb(106,110,127);gameState.Text="可从 Steam → 管理 → 浏览本地文件，找到游戏位置。";
                enable.Enabled=false;restore.Enabled=false;launch.Enabled=false;
            }
        }
        async Task Apply(bool activate)
        {
            working=true;progress.Visible=true;enable.Enabled=restore.Enabled=browse.Enabled=launch.Enabled=hide.Enabled=backup.Enabled=false;
            try {
                string path=pathBox.Text;bool hideSheath=hide.Checked;
                var engine=new Installer(path,payload);
                string result=await Task.Run(()=>activate?engine.Enable(hideSheath,Log):engine.Restore(Log));
                backupPath=engine.LastBackup;Log(result);
            }catch(UnauthorizedAccessException){Error("无法写入游戏目录。请确认目录可写；如果游戏安装在受保护目录，可右键本工具，以管理员身份运行。");}
            catch(Exception ex){Error(ex.Message);}
            finally{working=false;progress.Visible=false;browse.Enabled=hide.Enabled=backup.Enabled=true;RefreshState();}
        }
        void Log(string message)
        {
            if(InvokeRequired){BeginInvoke(new Action<string>(Log),message);return;}
            history.AppendText(DateTime.Now.ToString("HH:mm:ss")+"  "+message+Environment.NewLine);
        }
        void Error(string message){Log(message);MessageBox.Show(this,message,"提示",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
}
