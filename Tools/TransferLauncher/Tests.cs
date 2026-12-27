using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace VRVlog.Transfer
{
    // Compiled only into the test harness. The distributed application accepts no arguments.
    internal static class Tests
    {
        static int count;
        static void Ok(bool value, string name)
        {
            if (!value) throw new Exception(name);
            Console.WriteLine("PASS " + name); count++;
        }
        static void Stops(string code, Action test)
        {
            try { test(); } catch (Stop s) { Ok(s.Code == code, "stopped: " + code); return; }
            throw new Exception("Expected " + code);
        }
        static string NewRun() => Guid.NewGuid().ToString("N");
        static string Fixture(string root, string old, bool deps)
        {
            var folder = Path.Combine(root, "sample 日本語 " + NewRun().Substring(0, 6));
            foreach (var sub in new[] {"Packages","Assets","ProjectSettings","Library","Temp"})
                Directory.CreateDirectory(Path.Combine(folder, sub));
            var editor = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Unity", "Hub", "Editor");
            string version = Directory.EnumerateDirectories(editor, "2022.3.*").Select(v => Path.GetFileName(v)).First();
            File.WriteAllText(Path.Combine(folder,"ProjectSettings","ProjectVersion.txt"),"m_EditorVersion: " + version + "\n");
            var packages = Path.Combine(folder, "Packages");
            File.WriteAllText(Path.Combine(packages,"manifest.json"),"{\"dependencies\":{}}");
            var locked = new Map();
            var direct = new Map();
            void Add(string p, string v)
            {
                locked[p] = new Map { ["version"] = v, ["dependencies"] = new Map() };
                direct[p] = new Map { ["version"] = v };
                Directory.CreateDirectory(Path.Combine(packages,p));
                File.WriteAllText(Path.Combine(packages,p,"package.json"), Data.Json(new { name = p, version = v }));
            }
            Add("com.vrchat.avatars", "3.10.7");
            if (deps)
            {
                Add(Package.ToonId,"2.4.1");
                Add(Package.NdmfId,"1.15.3");
                Add(Package.OptimizerId,"1.9.25");
            }
            if (old != null) Add(Package.ExporterId, old);
            File.WriteAllText(Path.Combine(packages,"vpm-manifest.json"),Data.Json(new { dependencies = direct, locked }));
            return folder;
        }

        static void Test(string root)
        {
            string a = Fixture(root,null,true);
            var dirs = new[] {a};
            Ok(Project.Match(Path.GetFileName(a),dirs)==a,"unique name with spaces");
            Stops("not_found",()=>Project.Match("sample",dirs));
            Stops("duplicate",()=>Project.Match(Path.GetFileName(a),new[]{a,Path.Combine(root,"other",Path.GetFileName(a))}));
            string marker = Path.Combine(a,"Temp","UnityLockfile");
            File.WriteAllText(marker,"");
            Stops("open",()=>new Project(a));
            File.Delete(marker);
            var p = new Project(a);
            Ok(Package.Plan(p).Single().Id == Package.ExporterId,"only missing exporter");
            var snapshot = File.ReadAllText(p.Manifest);
            File.AppendAllText(p.Manifest," ");
            Stops("changed",()=>p.CheckUnchanged());
            File.WriteAllText(p.Manifest,snapshot);
            string backup = null;
            bool started = false;
            Installer.InstallAndStart(p, NewRun(), x=>{}, ()=>started=true, b=>backup=b);
            Ok(started && File.Exists(backup),"backup before install");
            using(var zip=ZipFile.OpenRead(backup))
            using(var r=new StreamReader(zip.GetEntry("Packages/vpm-manifest.json").Open()))
                Ok(r.ReadToEnd()==snapshot,"backup contains original manifest");
            var installed = new Project(a);
            Ok(Package.Plan(installed).Count==0 && !Directory.Exists(Path.Combine(p.Packages,"com.vrvlog.prepare-once")),"no extra marker");
            started = false;
            Installer.InstallAndStart(installed,NewRun(),x=>{throw new Exception("unexpected writes");},()=>started=true,b=>{throw new Exception();});
            Ok(started && File.ReadAllText(installed.Manifest)==installed.Snapshot,"second run does not reinstall");
            File.AppendAllText(Path.Combine(p.Packages,Package.ExporterId,"package.json"), " ");
            Stops("modified",()=>Package.Exporter.VerifyInstalled(installed));
            string b1 = Fixture(root, "2.3.1", true);
            var old = new Project(b1);
            Stops("simulation",()=>Installer.InstallAndStart(old,NewRun(),x=>{},()=>{ throw new Stop("simulation","test");},b=>{}));
            Ok(new Project(b1).Installed(Package.ExporterId)=="2.3.1" && File.ReadAllText(old.Manifest)==old.Snapshot,"rollback after launch failure");
            Installer.InstallAndStart(new Project(b1),NewRun(),x=>{},()=>{},b=>{});
            Ok(new Project(b1).Installed(Package.ExporterId)==Bundle.Version,"update older managed exporter");
            Ok(Package.Plan(new Project(Fixture(root,"3.0.0",true))).Single().Id==Package.ExporterId,"upgrade from 3.0.0");
            Stops("unsupported",()=>Package.Plan(new Project(Fixture(root,"99.0.0",true))));
            var mismatch = new Project(Fixture(root,"2.3.1",true));
            File.WriteAllText(Path.Combine(mismatch.Packages,Package.ExporterId,"package.json"),"{}");
            Stops("conflict",()=>Package.Plan(mismatch));
            var noDeps = new Project(Fixture(root,null,false));
            Ok(Package.Plan(noDeps).Count==4,"missing lilToon, NDMF and AAO");
            Installer.InstallAndStart(noDeps,NewRun(),x=>{},()=>{},b=>{});
            Ok(Package.Plan(new Project(noDeps.Root)).Count==0,"pinned dependencies installed");
            var run = NewRun(); var now = DateTime.UtcNow;
            var report = new Map { ["run"]=run, ["version"]=Bundle.Version, ["schema"]=1, ["source"]="startup",
                ["checkedUtc"]=now.ToString("o"), ["status"]="ready_for_review", ["fields"]=12,
                ["formOpen"]=true, ["defaults"]=true, ["authorOK"]=true, ["nameOK"]=true };
            string Check() => Preparation.CheckReport(report,run,now.AddSeconds(-4),now);
            Ok(Check()=="ready_for_review","complete current report");
            Ok(Preparation.CheckReport(report, NewRun(), now, now)==null,"old run ignored");
            Ok(Preparation.CheckReport(report,run,now.AddSeconds(1),now.AddSeconds(2))=="invalid","stale timestamp");
            foreach (var key in new[]{"version","source","fields","schema","formOpen","defaults","nameOK","authorOK"})
            {
                var value = report[key]; report[key]=false;
                Ok(Check()=="invalid","reject mismatched " + key); report[key]=value;
            }
            report["status"]="review_terms";
            Ok(Check()=="review_terms","non-default terms stop");
            Console.WriteLine(count + " checks passed");
        }
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                if (args.Length!=1) return 2;
                var root=Path.Combine(Path.GetFullPath(args[0]), "fixtures-"+NewRun());
                Directory.CreateDirectory(root);
                try { Test(root); }
                finally
                {
                    Data.Local(root);
                    if (Path.GetDirectoryName(root)==Path.GetFullPath(args[0]) && Path.GetFileName(root).StartsWith("fixtures-"))
                    {
                        Installer.Files(root).Count();
                        Directory.Delete(root,true);
                    }
                }
                return 0;
            }
            catch(Exception ex) { Console.WriteLine(ex); return 1; }
        }
    }
}
