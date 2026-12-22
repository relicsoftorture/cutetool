using System;
using System.IO;
using System.Collections.Generic;
class KovaakTest {
    static void Check(bool ok){ if(!ok)throw new Exception("KovaaK fixture failed"); }
    [STAThread] static void Main(){
        string d=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        try {
            string steam=Path.Combine(d,"Steam"),alt=Path.Combine(d,"Games Library"),cfg=Path.Combine(d,"Settings");
            string root=Path.Combine(alt,@"steamapps\common\FPSAimTrainer\FPSAimTrainer");
            Directory.CreateDirectory(Path.Combine(steam,"steamapps"));
            Directory.CreateDirectory(Path.Combine(root,"Content"));
            Directory.CreateDirectory(Path.Combine(root,"Binaries"));
            File.WriteAllText(Path.Combine(steam,@"steamapps\libraryfolders.vdf"),"\"path\"  \""+alt.Replace("\\","\\\\")+"\"");
            Check(KovaakImport.Find(new[]{steam})[0]==root);
            Check(KovaakImport.Find(new[]{alt})[0]==root);
            var cat=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(@"PUPPYTOOL\manifest.json"));
            var data=KovaakImport.Assets(File.OpenRead("south.zip"),cat);
            Check(data.Count==146);
            var orbit=File.ReadAllBytes(@"PUPPYTOOL\Orbit.json");
            var theme=KovaakImport.Plan(root,cfg,new Dictionary<string,byte[]>(),"Keep","Keep",orbit);
            Check(theme.Count==1);
            string p=Path.Combine(root,@"Saved\SaveGames\Themes\Orbit.json");
            string b=Path.Combine(d,"first");
            Check(KovaakImport.Apply(theme,b)==1 && File.Exists(p));
            Check(KovaakImport.Undo(b,theme)==0 && !File.Exists(p));
            var keep=KovaakImport.Plan(root,cfg,data,"Keep","Keep",orbit);
            Check(keep.Count==141);
            var full=KovaakImport.Plan(root,cfg,data,"Quality","Plague",orbit);
            Directory.CreateDirectory(cfg);
            string engine=Path.Combine(cfg,"Engine.ini");
            File.WriteAllText(engine,"before");
            b=Path.Combine(d,"second");
            Check(KovaakImport.Apply(full,b)==143);
            File.WriteAllText(p,"changed");
            Check(KovaakImport.Undo(b,full)==1 && File.ReadAllText(engine)=="before" && File.ReadAllText(p)=="changed");
            Console.WriteLine("Steam discovery, pinned archive, install and undo OK");
        } finally {if(Directory.Exists(d))Directory.Delete(d,true);}
    }
}
