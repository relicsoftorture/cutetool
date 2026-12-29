using System;
using System.Drawing;
using System.Windows.Forms;
class ThemeTest {
    static string PathName(string style) { return style == "Seaside" ? "CuteOS-Wallpaper.png" : style == "Hu Tao" ? "HuTao.png" : style+".jpg"; }
    sealed class Banner : OrbitBanner { public void Next() { OnClick(EventArgs.Empty); } }
    [STAThread] static void Main() {
        foreach (string style in new string[]{"Seaside","Hu Tao","Cappie","Phoenix"}) {
            Theme.SelectStyle(style);
            if (Theme.Style != style || Theme.Accent.GetBrightness() <= Theme.Bg.GetBrightness()) throw new Exception(style);
            using (Image wall = Image.FromFile("PUPPYTOOL/Look/"+PathName(style))) {
                if (Math.Abs((double)wall.Width / wall.Height - 16.0/9) > .01) throw new Exception("Wallpaper ratio");
            }
            using(Form window=new Form()) using(Banner banner=new Banner()) using(Bitmap shot=new Bitmap(700,174)) {
                window.ClientSize=shot.Size;
                banner.Dock=DockStyle.Fill;
                window.Controls.Add(banner);
                window.Show(); Application.DoEvents();
                for(int i=0;i<3;i++) {
                    banner.DrawToBitmap(shot,banner.ClientRectangle);
                    shot.Save(style+i+".png",System.Drawing.Imaging.ImageFormat.Png);
                    banner.Next();
                }
            }
        }
    }
}
