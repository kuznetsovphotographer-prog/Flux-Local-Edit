using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Principal;
using System.Threading;

namespace LocalEditSetup {
    internal sealed class Runtime {
        public string Main { get; private set; }
        public string Models { get {return Path.Combine(Main,"models");} }
        public string Python { get; private set; }
        public bool Portable { get; private set; }
        public string Launcher {
            get {string w=Path.Combine(Path.GetDirectoryName(Python),"pythonw.exe"); return File.Exists(w)?w:Python;}
        }
        public static Runtime Resolve(string root) {
            string full=Engine.FixedPath(root);
            string main=File.Exists(Path.Combine(full,"main.py"))?full:Path.Combine(full,"ComfyUI");
            if (!File.Exists(Path.Combine(main,"main.py")))
                throw new IOException("В выбранной папке нет main.py. Выбери папку ComfyUI или ComfyUI_windows_portable.");
            string embedded=Path.Combine(Path.GetDirectoryName(main),"python_embeded","python.exe");
            bool portable=File.Exists(embedded);
            string python=portable?embedded:Path.Combine(main,"venv","Scripts","python.exe");
            if (!File.Exists(python)) throw new IOException("В выбранной папке нет Python от ComfyUI Portable или venv.");
            return new Runtime {Main=main,Python=python,Portable=portable};
        }
    }
    internal sealed class Selection {
        public Model[] Models;
        public bool Existing, WeightsOnly;
        public string Folder, SharedModels;
    }
    internal sealed class SavedConfig {
        public string Root="", SharedModels="";
    }
    internal sealed class PlannedWeight {
        public Asset Asset;
        public string Destination;
        public bool Existing;
    }
    internal sealed class InstallPlan {
        public Runtime Runtime;
        public string Target, Models;
        public PlannedWeight[] Weights;
        public long Needed {get {return Weights.Where(x=>!x.Existing).Sum(x=>x.Asset.size);}}
    }

    internal sealed class Engine {
        internal static readonly string Data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LocalEdit");
        internal static readonly string DefaultFolder=Path.Combine(Data,"engine");
        internal const string SetupName="LocalEditSetup.exe";
        internal static readonly string LogPath=Path.Combine(Data,"setup-exe.log");
        private static readonly string Downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        private static readonly object LogLock=new object();
        internal readonly Catalog Catalog=Files.Parse<Catalog>(Files.Text("catalog.json"));
        private readonly Asset local=Files.Parse<Asset>(Files.Text("local-edit.json"));
        private readonly Action<string,int> status;
        private readonly Action<bool> canCancel;
        private readonly Func<Asset,string> import;

        public Engine(Action<string,int> status, Func<Asset,string> import, Action<bool> canCancel) {
            this.status=status; this.import=import; this.canCancel=canCancel;
        }
        internal static string FixedPath(string path) {
            if (String.IsNullOrWhiteSpace(path) || !System.Text.RegularExpressions.Regex.IsMatch(path,@"\A[A-Za-z]:[\\/]"))
                throw new ArgumentException("Выбери папку на локальном диске.");
            return Path.GetFullPath(path);
        }
        internal static string GiB(long size) {return (size/(1024f*1024f*1024f)).ToString("0.##")+" ГиБ";}
        internal static void Log(string message) {
            lock (LogLock) {
                Directory.CreateDirectory(Data);
                File.AppendAllText(LogPath,DateTime.Now.ToString("HH:mm:ss")+"  "+message+Environment.NewLine,Files.Utf8);
            }
        }
        private void Report(string message,int progress) { Log(message);status(message,progress); }
        internal static SavedConfig DetectExisting(string data) {
            try {
                var path=Path.Combine(data,"comfyui.json");
                var config=Files.Parse<Dictionary<string,object>>(File.ReadAllText(path));
                var saved=new SavedConfig{Root=Runtime.Resolve((string)config["root"]).Main};
                if (Object.Equals(Member(config,"useModelOverlay"),true)) {
                    try {
                        string library=Member(config,"modelRoot") as string;
                        if(String.IsNullOrWhiteSpace(library)) {
                            var overlay=Files.Parse<Dictionary<string,object>>(File.ReadAllText(Path.Combine(data,"setup-extra-model-paths.json")));
                            library=Member(Member(overlay,"local_edit"),"base_path") as string;
                        }
                        saved.SharedModels=FixedPath(library);
                    } catch(Exception) {}
                }
                return saved;
            } catch(Exception) {
                try {
                    var runtime=Runtime.Resolve(Path.Combine(data,"engine","ComfyUI_windows_portable"));
                    if(runtime.Portable)return new SavedConfig{Root=runtime.Main};
                } catch(Exception) {}
                return new SavedConfig();
            }
        }
        internal static string SavedRoot() {return DetectExisting(Data).Root;}
        internal static string InferredSharedRoot(string comfy) {
            try {
                string root=Runtime.Resolve(comfy).Main;
                string packages=Path.GetDirectoryName(root.TrimEnd('\\'));
                if(!String.Equals(Path.GetFileName(packages),"Packages",StringComparison.OrdinalIgnoreCase))return "";
                string rootModels=Path.Combine(Path.GetDirectoryName(packages),"Models");
                return Directory.Exists(Path.Combine(rootModels,"DiffusionModels"))&&
                    Directory.Exists(Path.Combine(rootModels,"TextEncoders"))?rootModels:"";
            } catch(Exception) {return "";}
        }
        private static void Free(string path,long bytes) {
            var d=new DriveInfo(Path.GetPathRoot(path));
            if (!d.IsReady || d.AvailableFreeSpace<bytes)
                throw new IOException("На "+d.Name+" нужно не менее "+GiB(bytes)+" свободного места.");
        }
        internal InstallPlan Plan(Selection selected,CancellationToken cancel,HashSet<string> visible=null) {
            if(selected.WeightsOnly&&(!selected.Existing||selected.Models.Length!=1||!Program.IsLocalModel(selected.Models[0].id)))
                throw new ArgumentException("Докачка поддерживает одну модель Local Edit и уже установленный ComfyUI.");
            if (selected.Models.Length==0) throw new ArgumentException("Отметь хотя бы одну модель.");
            string root=FixedPath(selected.Folder);
            if (!selected.Existing && root.TrimEnd('\\')==Path.GetPathRoot(root).TrimEnd('\\'))
                throw new ArgumentException("Выбери отдельную папку для ComfyUI, не весь диск.");
            var target=selected.Existing?root:Path.Combine(root,"ComfyUI_windows_portable");
            Runtime runtime=null;
            if (selected.Existing || Directory.Exists(target)) runtime=Runtime.Resolve(target);
            var modelRoot=String.IsNullOrWhiteSpace(selected.SharedModels)
                ? (runtime==null?Path.Combine(target,"ComfyUI","models"):runtime.Models)
                : FixedPath(selected.SharedModels);
            var seen=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var entries=new List<PlannedWeight>();
            foreach (var asset in selected.Models.SelectMany(x=>x.files)) {
                cancel.ThrowIfCancellationRequested();
                string path=Files.WeightPath(modelRoot,asset);
                if (seen.ContainsKey(path)) {
                    if (seen[path]!=asset.sha) throw new IOException("Две модели требуют разные файлы с одинаковым именем.");
                    continue;
                }
                seen[path]=asset.sha;
                if(visible!=null&&visible.Contains(asset.folder+"/"+asset.name)) {
                    entries.Add(new PlannedWeight{Asset=asset,Destination=path,Existing=true});
                    continue;
                }
                bool exists=File.Exists(path);
                if (exists) {
                    Report("Проверяю существующий "+asset.name,-1);
                    if (!(asset.convert?Files.FillFp8(path):Files.Exact(path,asset.size,asset.sha,cancel)))
                        throw new IOException("Существующий файл отличается и не был изменён: "+path);
                }
                entries.Add(new PlannedWeight{Asset=asset,Destination=path,Existing=exists});
            }
            return new InstallPlan{Runtime=runtime,Target=target,Models=modelRoot,Weights=entries.ToArray()};
        }
        internal void Install(Selection selection,CancellationToken cancel) {
            using (var identity=WindowsIdentity.GetCurrent()) {
                if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new IOException("Запусти EXE обычным двойным щелчком, не от администратора. Права запросит Adobe отдельно.");
            }
            using (var lockInstall=new Mutex(false,@"Local\LocalEdit-Windows-Setup"))
            using (var transport=new Transport()) {
                bool held=false;
                try {try{held=lockInstall.WaitOne(0);}catch(AbandonedMutexException){held=true;}
                    if(!held)throw new IOException("Уже открыт другой установщик Local Edit.");
                    DoInstall(selection,transport,cancel);
                } finally {if(held)lockInstall.ReleaseMutex();}
            }
        }
        private void DoInstall(Selection choice,Transport net,CancellationToken cancel) {
            Report(choice.WeightsOnly?"Проверяю Windows и NVIDIA":"Проверяю Windows, NVIDIA и Photoshop",-1);
            if (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")!="AMD64")
                throw new IOException("Нужна 64-разрядная Windows на процессоре x64.");
            using(var query=new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
            using(var gpus=query.Get()) {
                if(!gpus.Cast<ManagementBaseObject>().Any(g=>System.Text.RegularExpressions.Regex.IsMatch((string)g["Name"]??"","NVIDIA.*RTX",System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                    throw new IOException("Windows не видит NVIDIA RTX. Проверь драйвер NVIDIA.");
            }
            bool wantLocal=!choice.WeightsOnly&&choice.Models.Any(x=>x.id!="flux2");
            bool wantLegacy=!choice.WeightsOnly&&choice.Models.Any(x=>x.id=="flux2");
            bool addLocal=wantLocal&&!Installed(local),addLegacy=wantLegacy&&!Installed(Catalog.legacy);
            string agent=addLocal||addLegacy?AdobeAgent():null;
            if ((addLocal||addLegacy)&&!File.Exists(agent))
                throw new IOException("Не найден установщик Adobe. Сначала установи Creative Cloud Desktop и Photoshop 25.0 или новее.");
            if (addLocal||addLegacy) AssertPhotoshopClosed();
            bool listening=Listening(cancel);
            HashSet<string> visible=null;
            if (listening) {
                CheckComfyIdentity(net,cancel);
                var saved=DetectExisting(Data);
                if(choice.WeightsOnly&&choice.Existing&&String.Equals(Runtime.Resolve(choice.Folder).Main,saved.Root,StringComparison.OrdinalIgnoreCase)&&
                   String.Equals(choice.SharedModels,saved.SharedModels,StringComparison.OrdinalIgnoreCase)) {
                    var info=Files.Parse<Dictionary<string,object>>(net.LocalJson("/object_info",cancel));
                    visible=new HashSet<string>(choice.Models.SelectMany(m=>m.files)
                        .Where(f=>WeightListed(info,f)).Select(f=>f.folder+"/"+f.name),StringComparer.Ordinal);
                }
            }
            var plan=Plan(choice,cancel,visible);
            if (listening&&plan.Runtime==null) throw new IOException("ComfyUI уже запущен. Выбери «Использовать установленный» и укажи его папку.");
            Free(plan.Models,plan.Needed);
            if (plan.Runtime==null) {
                long here=String.Equals(Path.GetPathRoot(plan.Target),Path.GetPathRoot(plan.Models),StringComparison.OrdinalIgnoreCase)?plan.Needed:0;
                Free(plan.Target,here+Catalog.portable.size+Catalog.portable.unpackedBudget);
            }
            var cache=Path.Combine(Data,"setup-cache");
            var runtime=plan.Runtime??InstallPortable(plan.Target,net,cancel);
            Persist(runtime,plan.Models,Data);
            InstallWeights(plan,runtime,net,cancel);
            AwaitComfy(runtime,net,cancel);
            Report("Проверяю модели и узлы в ComfyUI",-1);
            VerifyLoaders(net,choice.Models,cancel);
            if(wantLocal) RegisterSetup();
            if(addLocal) {
                string ccx=Path.Combine(cache,"ccx-"+local.version,local.name);
                if(!File.Exists(ccx)) Files.WriteResource(ccx,"LocalEdit.ccx",false);
                AdobeInstall(ccx,local,agent,cancel);
            }
            if(addLegacy) {
                string ccx=Path.Combine(cache,Catalog.legacy.name);
                Fetch(net,Catalog.legacy,ccx,"Скачиваю отдельную панель Flux2 Klein",cancel);
                AdobeInstall(ccx,Catalog.legacy,agent,cancel);
            }
            if(!addLocal&&wantLocal) Report("Local Edit уже установлен, повторная установка не нужна",100);
            if(!addLegacy&&wantLegacy) Report("Flux2 Klein уже установлен, повторная установка не нужна",100);
            Report(choice.WeightsOnly?"Готово. ComfyUI видит файлы модели":"Готово. Можно открыть Photoshop",100);
        }
        private static void RegisterSetup() {
            string source=Assembly.GetEntryAssembly().Location;
            string destination=Path.Combine(Data,"setup",SetupName);
            if(String.Equals(source,destination,StringComparison.OrdinalIgnoreCase))return;
            if(File.Exists(destination)) {
                var old=FileVersionInfo.GetVersionInfo(destination);
                var current=FileVersionInfo.GetVersionInfo(source);
                if(old.ProductName=="Local Edit"&&new Version(old.FileMajorPart,old.FileMinorPart,old.FileBuildPart,old.FilePrivatePart)
                    >=new Version(current.FileMajorPart,current.FileMinorPart,current.FileBuildPart,current.FilePrivatePart))return;
            }
            Files.Atomic(destination,outFile=>{using(var input=File.OpenRead(source)) input.CopyTo(outFile);},true);
        }
        private void Fetch(Transport net,Asset asset,string dest,string label,CancellationToken cancel) {
            Report(label,0);
            net.Fetch(asset,dest,p=>status(p<0?"Проверяю SHA-256: "+asset.name:label,p),cancel);
        }
        private Runtime InstallPortable(string target,Transport net,CancellationToken cancel) {
            string parent=Path.GetDirectoryName(target);
            var portable=Catalog.portable;
            string archive=Path.Combine(parent,"downloads",portable.name);
            Fetch(net,portable,archive,"Скачиваю ComfyUI Portable",cancel);
            var stage=Path.Combine(parent,".unpack-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            Report("Распаковываю ComfyUI Portable",-1);
            string tar=Path.Combine(Environment.SystemDirectory,"tar.exe");
            if(!File.Exists(tar))throw new IOException("В Windows нет tar.exe. Обнови Windows или выбери уже распакованный ComfyUI Portable.");
            if (Processes.Quiet(tar,"-xf "+Processes.Quote(archive)+" -C "+Processes.Quote(stage),stage,cancel,Log)!=0)
                throw new IOException("Не удалось распаковать проверенный архив. Подробности в журнале.");
            var extracted=Path.Combine(stage,"ComfyUI_windows_portable");
            if(!Runtime.Resolve(extracted).Portable)throw new IOException("Архив не содержит нужной версии Portable.");
            cancel.ThrowIfCancellationRequested();
            Directory.Move(extracted,target);
            if (!Directory.EnumerateFileSystemEntries(stage).Any()) Directory.Delete(stage);
            return Runtime.Resolve(target);
        }
        private void InstallWeights(InstallPlan plan,Runtime runtime,Transport net,CancellationToken cancel) {
            var present=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var weight in plan.Weights.Where(x=>x.Existing&&!x.Asset.convert&&File.Exists(x.Destination))) present[weight.Asset.sha]=weight.Destination;
            foreach(var w in plan.Weights.Where(x=>!x.Existing)) {
                cancel.ThrowIfCancellationRequested();
                Asset f=w.Asset;
                if(f.convert) {
                    string source=GetImport(f,cancel);
                    string converter=Path.Combine(Data,"setup-cache","convert_fill_fp8.py");
                    Files.WriteResource(converter,"convert_fill_fp8.py",true);
                    Report("Конвертирую FLUX.1 Fill в FP8. Исходный файл останется на месте",-1);
                    if(Processes.Quiet(runtime.Python,"-s "+Processes.Quote(converter)+" "+Processes.Quote(source)+" "+Processes.Quote(w.Destination),runtime.Main,cancel,Log)!=0||!Files.FillFp8(w.Destination))
                        throw new IOException("Не удалось подготовить FLUX.1 Fill FP8. Подробности в журнале.");
                } else if (present.ContainsKey(f.sha)||f.gated) {
                    string source=present.ContainsKey(f.sha)?present[f.sha]:GetImport(f,cancel);
                    Report("Копирую "+f.name,-1);
                    Files.CopyOnce(source,w.Destination,f.size,f.sha,cancel);
                    present[f.sha]=w.Destination;
                } else {
                    Fetch(net,f,w.Destination,"Скачиваю "+f.name,cancel);
                    present[f.sha]=w.Destination;
                }
            }
        }
        private string GetImport(Asset f,CancellationToken cancel) {
            string leaf=Path.GetFileName(f.path);
            string source=Path.Combine(Downloads,leaf);
            if (File.Exists(source)) {
                Report("Проверяю скачанный "+leaf,-1);
                if(Files.Exact(source,f.TransferLength,f.sha,cancel)) return source;
            }
            cancel.ThrowIfCancellationRequested();
            source=import(f);
            if(String.IsNullOrEmpty(source)) throw new OperationCanceledException("Загрузка приостановлена. Уже готовые файлы сохранены.",cancel);
            Report("Проверяю "+leaf,-1);
            if(!Files.Exact(source,f.TransferLength,f.sha,cancel))
                throw new IOException("Размер или SHA-256 скачанного файла не совпадает: "+source);
            return source;
        }
        internal static void Persist(Runtime runtime,string models,string data) {
            Files.WriteResource(Path.Combine(data,"start-comfy.py"),"start-comfy.py",true);
            bool overlay=!String.Equals(runtime.Models,models,StringComparison.OrdinalIgnoreCase);
            if(overlay) Files.WriteText(Path.Combine(data,"setup-extra-model-paths.json"),Files.Json().Serialize(new {
                local_edit=new{base_path=models,diffusion_models=String.Join("\n",Files.ModelDirs(models,"diffusion_models")),
                    text_encoders=String.Join("\n",Files.ModelDirs(models,"text_encoders")),vae="vae"}
            }));
            Files.WriteText(Path.Combine(data,"comfyui.json"),Files.Json().Serialize(new{root=runtime.Main,portable=runtime.Portable,useModelOverlay=overlay,modelRoot=overlay?models:""}));
            Files.WriteText(Path.Combine(data,"comfy-python.txt"),runtime.Launcher+Environment.NewLine);
        }
        private static bool Listening(CancellationToken cancel) {
            using(var tcp=new TcpClient(AddressFamily.InterNetwork)) {
                try {
                    var task=tcp.ConnectAsync(IPAddress.Loopback,8188);
                    if(!task.Wait(4500,cancel)) throw new IOException("Не удалось проверить локальный порт 8188.");
                    return tcp.Connected;
                } catch (AggregateException e) {
                    var sock=e.GetBaseException() as SocketException;
                    if(sock!=null&&sock.SocketErrorCode==SocketError.ConnectionRefused)return false;
                    throw;
                }
            }
        }
        private static Dictionary<string,object> Obj(object o) {return o as Dictionary<string,object>;}
        private static object Member(object o,string name) {
            object value; var d=Obj(o); return d!=null&&d.TryGetValue(name,out value)?value:null;
        }
        private static object[] List(object x) {
            var enumerable=x as IEnumerable;
            return enumerable==null||x is string||x is IDictionary?new object[0]:enumerable.Cast<object>().ToArray();
        }
        private static void CheckComfyIdentity(Transport net,CancellationToken cancel) {
            var info=Files.Parse<Dictionary<string,object>>(net.LocalJson("/system_stats",cancel));
            if(Member(Member(info,"system"),"comfyui_version")==null) throw new IOException("Порт 8188 занят другой программой. Установщик её не остановит.");
        }
        private void AwaitComfy(Runtime runtime,Transport net,CancellationToken cancel) {
            if(Listening(cancel)) {CheckComfyIdentity(net,cancel);return;}
            Report("Запускаю ComfyUI на 127.0.0.1:8188",-1);
            StartEngine(runtime);
            var watch=Stopwatch.StartNew();
            while(watch.Elapsed.TotalSeconds<160) {
                cancel.ThrowIfCancellationRequested();
                try {if(Listening(cancel)){CheckComfyIdentity(net,cancel);return;}}
                catch(Exception) {cancel.ThrowIfCancellationRequested();}
                cancel.WaitHandle.WaitOne(1000);
            }
            throw new IOException("ComfyUI не ответил. Проверь файл comfy-server.log в папке LocalEdit.");
        }
        private static void StartEngine(Runtime runtime) {
            var pi=new ProcessStartInfo(runtime.Launcher,"-s "+Processes.Quote(Path.Combine(Data,"start-comfy.py"))) {
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Data
            };
            using(var p=Process.Start(pi)) {}
        }
        internal void RestartConfiguredEngine(CancellationToken cancel) {
            using(var net=new Transport()) {
                string saved=SavedRoot();
                if(String.IsNullOrEmpty(saved))throw new IOException("Сначала настрой ComfyUI через установщик.");
                AwaitComfy(Runtime.Resolve(saved),net,cancel);
            }
        }
        internal static string[] LoaderOptions(object info,string node,string input) {
            var req=Member(Member(Member(info,node),"input"),"required");
            var spec=List(Member(req,input));
            if(spec.Length==0)return new string[0];
            return (spec[0] is string&&spec.Length>1?List(Member(spec[1],"options")):List(spec[0])).OfType<string>().ToArray();
        }
        private static bool WeightListed(object info,Asset f) {
            string node=f.folder=="vae"?"VAELoader":f.folder=="text_encoders"?"CLIPLoader":"UNETLoader";
            string field=node=="VAELoader"?"vae_name":node=="CLIPLoader"?"clip_name":"unet_name";
            return LoaderOptions(info,node,field).Contains(f.name,StringComparer.Ordinal);
        }
        private static void VerifyLoaders(Transport net,Model[] models,CancellationToken cancel) {
            var info=Files.Parse<Dictionary<string,object>>(net.LocalJson("/object_info",cancel));
            var missing=new List<string>();
            foreach(var m in models) {
                missing.AddRange(m.nodes.Where(n=>!info.ContainsKey(n)));
                foreach(var f in m.files) {
                    if(!WeightListed(info,f))missing.Add(f.name);
                }
                if(m.id=="flux3"&&!LoaderOptions(info,"CLIPLoader","type").Contains("flux3"))missing.Add("CLIPLoader: flux3");
            }
            if(missing.Count>0)throw new IOException("ComfyUI не видит нужные узлы или модели: "+String.Join(", ",missing.Distinct())+
                ". Проверь каталог моделей. Если ComfyUI был открыт до установки, перезапусти его и повтори установку.");
        }
        private static string AdobeAgent() {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                @"Adobe\Adobe Desktop Common\RemoteComponents\UPI\UnifiedPluginInstallerAgent\UnifiedPluginInstallerAgent.exe");
        }
        private static void AssertPhotoshopClosed() {
            var ps=Process.GetProcessesByName("Photoshop");
            try{if(ps.Length>0)throw new IOException("Закрой Photoshop перед установкой панели. Уже скачанные файлы останутся на месте.");}
            finally{foreach(var p in ps)p.Dispose();}
        }
        private static bool Installed(Asset candidate) {
            foreach(string baseDir in new[]{Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)}) {
                string ext=Path.Combine(baseDir,@"Adobe\UXP\Plugins\External");
                if(!Directory.Exists(ext))continue;
                foreach(string folder in Directory.EnumerateDirectories(ext,candidate.id+"_*")) {
                    string manifest=Path.Combine(folder,"manifest.json");
                    try {
                        var p=Files.Parse<Dictionary<string,object>>(File.ReadAllText(manifest));
                        if ((string)Member(p,"id")==candidate.id&&Version.Parse((string)Member(p,"version"))>=Version.Parse(candidate.version)) return true;
                    } catch(Exception) {}
                }
            }
            return false;
        }
        private void AdobeInstall(string ccx,Asset candidate,string agent,CancellationToken cancel) {
            Report("Проверяю CCX "+candidate.name,-1);
            if(!Files.Exact(ccx,candidate.size,candidate.sha,cancel))throw new IOException("Контрольная сумма CCX не совпала.");
            var m=Files.Manifest(ccx);
            if((string)Member(m,"id")!=candidate.id||(string)Member(m,"version")!=candidate.version||
                (string)Member(Member(m,"host"),"app")!="PS")throw new IOException("Не тот пакет Photoshop: "+candidate.name);
            AssertPhotoshopClosed();
            cancel.ThrowIfCancellationRequested();
            Report("Подтверди запрос Adobe на установку панели",-1);
            canCancel(false);
            try {
                var start=new ProcessStartInfo(agent,"/install "+Processes.Quote(ccx)){
                    UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetPathRoot(Environment.SystemDirectory),WindowStyle=ProcessWindowStyle.Hidden};
                using(var p=Process.Start(start)) {
                    p.WaitForExit();
                    if(p.ExitCode!=0)throw new IOException("Adobe не установил панель. Код "+p.ExitCode+". Проверь Upia.log.");
                }
                if(!Installed(candidate))throw new IOException("Adobe сообщил об успехе, но установленная панель не найдена. Проверь Creative Cloud Desktop.");
            } finally {canCancel(true);}
        }
    }
}
