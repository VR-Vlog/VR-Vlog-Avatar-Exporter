using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("VR Vlog 転送準備")]
[assembly: AssemblyProduct("VR Vlog 転送準備")]
[assembly: AssemblyCompany("VR Vlog")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
namespace VRVlog.Transfer
{
    internal sealed class Window : Form
    {
        readonly ComboBox project = new ComboBox();
        readonly Button start = new Button();
        readonly Label path, result, detail, receipt;
        readonly ProgressBar progress = new ProgressBar();
        readonly Color ink = Color.FromArgb(19, 40, 66);
        readonly Color grey = Color.FromArgb(73, 94, 117);
        readonly Color blue = Color.FromArgb(19, 91, 177);
        readonly FontFamily family = new FontFamily("Yu Gothic UI");
        string[] items = Array.Empty<string>();
        bool running;
        Font Face(float size, bool bold = false) =>
            new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
        Label Line(string text, int y, int height, float size, bool bold = false)
        {
            var label = new Label { Text = text, ForeColor = bold ? ink : grey, Font = Face(size, bold),
                Bounds = new Rectangle(32, y, 496, height), AutoEllipsis = true, UseMnemonic = false };
            Controls.Add(label);
            return label;
        }
        public Window()
        {
            SuspendLayout();
            Text = "VR Vlog 転送準備";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScroll = true;
            BackColor = Color.White;
            ClientSize = new Size(560, 524);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            var brand = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(32, 24, 114, 36),
                AccessibleName = "VR Vlog" };
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("Logo.png"))
            using (var original = Image.FromStream(input)) brand.Image = new Bitmap(original);
            Controls.Add(brand);
            var tag = Line("Windows 試験版   /   " + Bundle.Version, 34, 24, 9.5f);
            tag.Left = 168; tag.Width = 360; tag.TextAlign = ContentAlignment.MiddleRight;
            Line("アバターを転送する準備", 80, 44, 20, true);
            Line("ALCOM・VCC に登録したプロジェクトを選んでください。", 128, 30, 11);
            Line("プロジェクト名", 171, 26, 10.5f, true);
            project.Bounds = new Rectangle(33, 200, 494, 34);
            project.AccessibleName = "プロジェクト名";
            project.Font = Face(13);
            project.ForeColor = ink;
            project.TabIndex = 0;
            project.MaxDropDownItems = 8;
            project.IntegralHeight = true;
            project.DropDownWidth = 690;
            Controls.Add(project);
            path = Line("プロジェクト名を入力すると保存場所が表示されます。", 242, 41, 9.5f);
            start.Text = "転送準備を始める";
            start.Font = Face(12, true);
            start.Bounds = new Rectangle(32, 290, 496, 52);
            start.BackColor = blue; start.ForeColor = Color.White;
            start.FlatStyle = FlatStyle.Flat; start.FlatAppearance.BorderSize = 0;
            start.TabIndex = 1;
            start.Cursor = Cursors.Hand;
            start.EnabledChanged += (s, e) => start.BackColor = start.Enabled ? blue : Color.FromArgb(231, 239, 247);
            start.Click += async (s, e) => await BeginPreparation();
            Controls.Add(start);
            AcceptButton = start;
            progress.Bounds = new Rectangle(32, 365, 496, 6);
            progress.Visible = false;
            Controls.Add(progress);
            result = Line("導入・更新が必要なときだけバックアップします。", 386, 47, 11, true);
            result.TextChanged += (s, e) => result.AccessibleName = "準備状況 " + result.Text;
            detail = Line("Unity を起動して利用条件を確認し、同意の前で止まります。\n同意・QRコードの作成と転送はご自身で行います。", 431, 53, 10);
            receipt = Line("", 487, 25, 9);
            FormClosing += (s, e) => {
                if (running && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    WindowState = FormWindowState.Minimized;
                }
            };
            project.TextChanged += (s, e) => ShowPath();
            Load += (s, e) => { Reload(); project.Focus(); };
            ResumeLayout(false);
        }
        void Reload()
        {
            try
            {
                items = Project.Registered();
                var names = items.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                    .SelectMany(group => group.Count() == 1 ? new[] { group.Key } : group.AsEnumerable());
                project.Items.Clear();
                project.Items.AddRange(names.OrderBy(n => n).Cast<object>().ToArray());
            }
            catch (Exception) { path.Text = "登録情報が読めません。ALCOMかVCCで登録状況を確認してください。"; }
            ShowPath();
        }
        void ShowPath()
        {
            if (running) return;
            start.Enabled = false;
            if (items.Length == 0) { path.Text = "ALCOM か VCC にプロジェクトを登録して、ツールを開き直してください。"; return; }
            try { path.Text = Project.Match(project.Text, items); start.Enabled = true; }
            catch (Stop ex) { path.Text = ex.Message; }
        }
        async Task BeginPreparation()
        {
            if (running || !start.Enabled) return;
            string name = project.Text;
            string selected = Project.Match(name, items);
            running = true;
            project.Enabled = start.Enabled = false;
            start.Text = "準備中…";
            progress.Style = ProgressBarStyle.Marquee;
            progress.Visible = true;
            detail.Text = "Unity が開くまで数分かかることがあります。\n準備中はプロジェクトを手動で開かずにお待ちください。";
            var prep = new Preparation((state, text) => Invoke((Action)(() =>
            {
                result.Text = text;
                result.ForeColor = ink;
            })));
            receipt.Text = "今回の確認 ID   " + prep.RunId;
            await Task.Run(() => prep.Run(name, selected));
            running = false;
            bool success = prep.State == "ready_for_review";
            progress.Style = ProgressBarStyle.Continuous;
            progress.Value = success ? 100 : 0;
            result.ForeColor = success ? Color.FromArgb(0, 112, 86) : Color.FromArgb(168, 49, 44);
            start.Text = success ? "準備完了" : "もう一度確認する";
            detail.Text = prep.Backup != null ? "変更前のバックアップ\n" + prep.Backup :
                (success ? "同意と「QRコードを作る」の操作はご自身で行ってください。" : "同意・書き出し・転送は行っていません。");
            receipt.Text = prep.State + "   /   " + prep.RunId;
            if (!success) { project.Enabled = true; ShowPath(); }
        }

        [STAThread]
        static void Main()
        {
            using (var single = new Mutex(true, @"Local\VRVlogTransferLauncher", out var own))
            {
                if (!own) { MessageBox.Show("既に開いている「VR Vlog 転送準備」をお使いください。"); return; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Window());
            }
        }
    }
}
