using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace LocalEditSetup {
    internal static class Program {
        [STAThread] private static int Main(string[] args) {
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if((args.Length==2||args.Length==3)&&args[0]=="--self-test") {
                string log=Path.GetFullPath(args[1]);
                try {
                    string report=Test();
                    if(args.Length==3){Check(Files.FillFp8(args[2]),"Installed FP8 checkpoint was not recognized.");report+=Environment.NewLine+"PASS: existing FLUX.1 Fill FP8 header verified without writing the weights.";}
                    File.WriteAllText(log,report,Files.Utf8);return 0;
                }
                catch(Exception e){File.WriteAllText(log,e.ToString(),Files.Utf8);return 1;}
            }
            if(args.Length==2&&args[0]=="--preview") {
                using(var wizard=new Wizard()) {
                    wizard.ShowInTaskbar=false;
                    wizard.StartPosition=FormStartPosition.Manual;
                    wizard.Location=new Point(SystemInformation.VirtualScreen.Left-wizard.Width-80,SystemInformation.VirtualScreen.Top);
                    wizard.Show();wizard.Update();Application.DoEvents();
                    using(var bmp=new Bitmap(wizard.Width,wizard.Height)) {
                        wizard.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
                        bmp.Save(args[1],ImageFormat.Png);
                    }
                    wizard.Close();
                }
                return 0;
            }
            if(args.Length==2&&args[0]=="--network-test") {
                string report=Path.GetFullPath(args[1]);
                try {File.WriteAllText(report,TestTransport(),Files.Utf8);return 0;}
                catch(Exception e) {File.WriteAllText(report,e.ToString(),Files.Utf8);return 1;}
            }
            using(var wizard=new Wizard()) Application.Run(wizard);
            return 0;
        }
        private static void Check(bool value,string issue) {if(!value)throw new InvalidOperationException(issue);}
        private static string TestTransport() {
            var catalog=Files.Parse<Catalog>(Files.Text("catalog.json"));
            var folder=Path.Combine(Path.GetTempPath(),"LocalEditExeNetFixture-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            using(var net=new Transport()) {
                var legacy=catalog.legacy;
                var source=Path.Combine(folder,legacy.name);
                net.Fetch(legacy,source,i=>{},CancellationToken.None);
                Check(Files.Exact(source,legacy.size,legacy.sha,CancellationToken.None),"Downloaded CCX did not match.");
                var resume=Path.Combine(folder,"resume.ccx");
                File.WriteAllBytes(resume+".local-edit.part",File.ReadAllBytes(source).Take(4096).ToArray());
                net.Fetch(legacy,resume,i=>{},CancellationToken.None);
                Check(Files.Exact(resume,legacy.size,legacy.sha,CancellationToken.None),"Incomplete download did not recover.");
                Check((string)Files.Manifest(resume)["id"]=="com.local.photoshop.flux2-klein-edit","Legacy CCX manifest changed.");
            }
            return "PASS: pinned HTTPS download, SHA-256, resume from a partial file, and legacy manifest. No installation.";
        }
        private static string Test() {
            var engine=new Engine((s,i)=>{},a=>null,b=>{});
            using(var wizard=new Wizard()) {
                Check(wizard.ChosenIds().SequenceEqual(new[]{"qwen"}),"Wrong initial model.");
            }
            var catalog=engine.Catalog;
            Check(catalog.models.Select(m=>m.id).SequenceEqual(new[]{"qwen","fill","flux3","flux2"}),"Wrong mode list.");
            Check(catalog.models[3].panel=="Flux2 Klein","Legacy moved into Local Edit.");
            Check(catalog.models[0].files.Length==3&&catalog.models[1].files.Length==4&&catalog.models[2].files.Length==3,"Unexpected models in package.");
            var loaders=Files.Parse<Dictionary<string,object>>("{\"CLIPLoader\":{\"input\":{\"required\":{\"type\":[\"COMBO\",{\"options\":[\"flux3\"]}],\"clip_name\":[[\"clip\"]]}}}}");
            Check(Engine.LoaderOptions(loaders,"CLIPLoader","type").SequenceEqual(new[]{"flux3"}),"Current list encoding not recognized.");
            Check(Engine.LoaderOptions(loaders,"CLIPLoader","clip_name").SequenceEqual(new[]{"clip"}),"Legacy list encoding not recognized.");
            var folder=Path.Combine(Path.GetTempPath(),"LocalEditExeFixture-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var embed=Files.Parse<Asset>(Files.Text("local-edit.json"));
            string ccx=Path.Combine(folder,embed.name);
            Files.WriteResource(ccx,"LocalEdit.ccx",false);
            Check(Files.Exact(ccx,embed.size,embed.sha,CancellationToken.None),"Embedded CCX hash mismatch.");
            var mf=Files.Manifest(ccx);
            Check((string)mf["id"]=="com.local.photoshop.flux-local-edit"&&(string)mf["version"]=="0.6.1","Wrong embedded manifest.");
            var engineFixture=Path.Combine(folder,"engine","ComfyUI_windows_portable");
            var fakeMain=Path.Combine(engineFixture,"ComfyUI");
            var fakeBin=Path.Combine(engineFixture,"python_embeded");
            Directory.CreateDirectory(fakeMain);Directory.CreateDirectory(fakeBin);
            File.WriteAllText(Path.Combine(fakeMain,"main.py"),"# only fixture");
            File.WriteAllText(Path.Combine(fakeBin,"python.exe"),"not an executable");
            Check(Runtime.Resolve(engineFixture).Portable,"Portable layout not recognized.");
            var plan=engine.Plan(new Selection{Models=catalog.models.Where(m=>m.id=="fill"||m.id=="flux2").ToArray(),
                                              Existing=true,Folder=fakeMain},CancellationToken.None);
            Check(plan.Weights.Length==7&&plan.Needed>0&&plan.Runtime.Main==fakeMain,"Existing engine / optional plan failed.");
            var item=new Asset{name="fixture.safetensors",folder="vae"};
            string source=Path.Combine(folder,"input");
            File.WriteAllText(source,"load me");
            item.size=new FileInfo(source).Length;
            using(var r=File.OpenRead(source))item.sha=Files.Hash(r,CancellationToken.None);
            string dest=Files.WeightPath(fakeMain,item);
            Files.CopyOnce(source,dest,item.size,item.sha,CancellationToken.None);
            try{Files.CopyOnce(source,dest,item.size,item.sha,CancellationToken.None);throw new InvalidOperationException("Overwrote a weight.");}
            catch(IOException){}
            Check(Files.Exact(dest,item.size,item.sha,CancellationToken.None),"Existing weight was changed.");
            return "PASS: visible Qwen default; four modes; legacy panel; embedded CCX SHA and manifest; ComfyUI folder reuse; no-overwrite; loader schemas."+Environment.NewLine+
                "Fixture only: "+folder;
        }
    }
}
