using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LocalEditSetup {
    internal sealed class Wizard : Form {
        private static readonly Color Ink=Color.FromArgb(23,36,60), Muted=Color.FromArgb(70,87,115), Blue=Color.FromArgb(28,84,166),
          Tint=Color.FromArgb(243,246,250), Line=Color.FromArgb(221,230,241);
        private static readonly Font Normal=new Font("Segoe UI",10f), Small=new Font("Segoe UI",9f),
          Intro=new Font("Segoe UI Semibold",19f), Heading=new Font("Segoe UI Semibold",12f), Strong=new Font("Segoe UI Semibold",10f);
        private readonly Engine engine;
        private readonly bool weightsOnly;
        private readonly Dictionary<Model,CheckBox> choices=new Dictionary<Model,CheckBox>();
        private readonly RadioButton existing=new RadioButton(), portable=new RadioButton();
        private readonly TextBox path=new TextBox(), shared=new TextBox();
        private readonly Label estimate=new Label(), operation=new Label(), locationLabel=new Label();
        private readonly Button install, cancel, browse, chooseShared;
        private readonly LinkLabel log, start;
        private readonly ProgressBar progress=new ProgressBar();
        private CancellationTokenSource cancellation;
        private bool running, cancellable, succeeded;
        private string existingPath="", newPath=Engine.DefaultFolder;

        private static Label LabelAt(Control parent,string text,int x,int y,int w,int h,Font font,Color color) {
            var label=new Label{ Text=text,Location=new Point(x,y),Size=new Size(w,h),Font=font,ForeColor=color,
              TextAlign=ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);return label;
        }
        private static Button ButtonAt(Control parent,string text,int x,int y,int w,int h,bool primary) {
            var b=new Button{Text=text,Location=new Point(x,y),Size=new Size(w,h),Font=Strong,UseVisualStyleBackColor=true};
            if(primary){
                b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=1;b.FlatAppearance.BorderColor=Blue;
                b.BackColor=Blue;b.ForeColor=Color.White;b.FlatAppearance.MouseOverBackColor=Color.FromArgb(21,72,147);
                b.FlatAppearance.MouseDownBackColor=Color.FromArgb(18,62,128);
            }
            parent.Controls.Add(b);return b;
        }
        private static LinkLabel LinkAt(Control parent,string text,int x,int y,int w,int h) {
            var a=new LinkLabel{Text=text,Location=new Point(x,y),Size=new Size(w,h),Font=Small,
                LinkColor=Blue,ActiveLinkColor=Ink,VisitedLinkColor=Blue,TextAlign=ContentAlignment.MiddleLeft};
            parent.Controls.Add(a);return a;
        }
        private static void LineAt(Control control,int x,int y,int w,int h){control.Controls.Add(new Panel{Location=new Point(x,y),Size=new Size(w,h),BackColor=Line,TabStop=false});}
        private static void ApplyDpi(Form form,Size logicalClient) {
            float factor;
            using(var graphics=Graphics.FromHwnd(IntPtr.Zero))factor=graphics.DpiX/96f;
            form.SuspendLayout();
            ApplyChildBounds(form,factor);
            form.ClientSize=new Size((int)Math.Round(logicalClient.Width*factor),(int)Math.Round(logicalClient.Height*factor));
            form.ResumeLayout(true);
        }
        private static void ApplyChildBounds(Control group,float factor) {
            foreach(Control child in group.Controls) {
                var r=child.Bounds;
                child.SetBounds((int)Math.Round(r.X*factor),(int)Math.Round(r.Y*factor),
                    (int)Math.Round(r.Width*factor),(int)Math.Round(r.Height*factor));
                ApplyChildBounds(child,factor);
            }
        }

        public Wizard(string modelId=null) {
            if(modelId!=null&&!Program.IsLocalModel(modelId))throw new ArgumentException("Неизвестная модель Local Edit.");
            weightsOnly=modelId!=null;
            Text=weightsOnly?"Local Edit: докачка весов":"Установка Local Edit";
            ClientSize=new Size(828,611);
            AutoScaleMode=AutoScaleMode.None;
            MaximizeBox=false; FormBorderStyle=FormBorderStyle.FixedDialog; StartPosition=FormStartPosition.CenterScreen;
            Font=Normal;ForeColor=Ink;BackColor=Color.White;
            engine=new Engine(UpdateStatus,AskForWeight,SetCancellable);
            var head=new Panel{Bounds=new Rectangle(0,0,828,103),BackColor=Tint};Controls.Add(head);
            var stripe=new Panel{Bounds=new Rectangle(27,24,4,53),BackColor=Blue};head.Controls.Add(stripe);
            LabelAt(head,"Local Edit",42,17,500,38,Intro,Ink);
            LabelAt(head,weightsOnly?"Докачка весов выбранной модели":"Установка плагинов для Photoshop",43,57,560,24,Normal,Muted);
            LabelAt(head,"Windows x64 / NVIDIA RTX",609,23,195,28,Small,Muted).TextAlign=ContentAlignment.MiddleRight;
            LabelAt(head,"Тестовая сборка 0.6.3",609,51,195,23,Small,Muted).TextAlign=ContentAlignment.MiddleRight;
            LineAt(this,0,102,828,1);
            LabelAt(this,"Модели",28,120,320,28,Heading,Ink);
            LabelAt(this,weightsOnly?"Модель выбрана в панели Local Edit.":"Отметь модели, которые хочешь поставить.",28,150,335,26,Small,Muted);
            int row=181;
            foreach(var m in engine.Catalog.models.Where(x=>!weightsOnly||x.id==modelId)) {
                var check=new CheckBox{Text=m.name,Font=Strong,Bounds=new Rectangle(28,row,316,25),
                    Checked=m.id==(modelId??"qwen"),UseCompatibleTextRendering=false,AutoSize=false,AccessibleName=m.name};
                Controls.Add(check);choices.Add(m,check);
                string label=m.id=="flux2"?"Отдельная панель Flux2 Klein":m.id=="fill"?"Local Edit: заливка и удаление":"Local Edit: правка изображения";
                if(m.id=="qwen"&&!weightsOnly)label="Local Edit: выбрано по умолчанию";
                LabelAt(this,label,47,row+26,306,23,Small,Muted);
                check.CheckedChanged+=(s,e)=> {succeeded=false;RefreshPlan();};
                if(m.id=="flux3"&&!weightsOnly)LineAt(this,28,row+57,326,1);
                row+=64;
            }
            LineAt(this,377,124,1,309);
            LabelAt(this,"ComfyUI",402,120,390,30,Heading,Ink);
            LabelAt(this,weightsOnly?"Используется уже установленный ComfyUI.":"Для всех выбранных моделей нужен один ComfyUI.",402,150,394,26,Small,Muted);
            portable.Text="Установить ComfyUI Portable";portable.Bounds=new Rectangle(402,182,385,26);
            existing.Text="Использовать установленный ComfyUI";existing.Bounds=new Rectangle(402,213,385,26);
            Controls.Add(portable);Controls.Add(existing);
            locationLabel.SetBounds(402,255,393,24);locationLabel.Font=Small;locationLabel.ForeColor=Muted;
            Controls.Add(locationLabel);
            path.SetBounds(402,280,312,29);path.Font=Normal;path.AccessibleName="Папка ComfyUI";Controls.Add(path);
            browse=ButtonAt(this,"Обзор…",723,278,78,29,false);
            browse.Click+=(s,e)=>Browse(path,"Выбери папку ComfyUI");
            LabelAt(this,"Общая папка моделей (если нужна)",402,331,393,21,Small,Muted);
            shared.SetBounds(402,359,312,28);shared.Font=Normal;shared.AccessibleName="Общая папка моделей";Controls.Add(shared);
            chooseShared=ButtonAt(this,"Обзор…",723,357,78,29,false);
            chooseShared.Click+=(s,e)=>Browse(shared,"Выбери общую папку моделей");
            LabelAt(this,"Можно оставить пустой. Тогда веса будут в папке ComfyUI.",402,397,399,28,Small,Muted);
            var foot=new Panel{Bounds=new Rectangle(0,448,828,163),BackColor=Tint};Controls.Add(foot);
            LineAt(foot,0,0,828,1);
            estimate.SetBounds(28,9,770,25);estimate.Font=Strong;estimate.AutoEllipsis=true;foot.Controls.Add(estimate);
            operation.SetBounds(28,42,770,27);operation.Font=Small;operation.ForeColor=Muted;
            operation.AutoEllipsis=true;operation.AccessibleName="Состояние установки";foot.Controls.Add(operation);
            progress.SetBounds(28,75,773,10); progress.Style=ProgressBarStyle.Continuous;
            progress.AccessibleName="Ход установки";foot.Controls.Add(progress);
            log=LinkAt(foot,"Открыть журнал",28,102,153,32);
            log.LinkClicked+=(s,e)=> {
                if(File.Exists(Engine.LogPath)) { try{Process.Start(new ProcessStartInfo(Engine.LogPath){UseShellExecute=true});}catch(Exception x){ShowError(x.Message);} }
            };
            start=LinkAt(foot,"Запустить ComfyUI",182,102,164,32);
            start.LinkClicked+=async(s,e)=>await Run(false);
            cancel=ButtonAt(foot,"Закрыть",550,101,116,36,false);cancel.Click+=(s,e)=> {if(running)RequestCancel();else Close();};
            install=ButtonAt(foot,weightsOnly?"Скачать веса":"Установить",677,101,124,36,true);install.Click+=async(s,e)=> {if(succeeded){Close();return;}await Run(true);};
            AcceptButton=install;CancelButton=cancel;
            var saved=Engine.DetectExisting(Engine.Data);
            existingPath=saved.Root;shared.Text=saved.SharedModels;
            portable.Checked=!weightsOnly&&String.IsNullOrEmpty(existingPath);existing.Checked=!portable.Checked;
            SwitchFolder(false);
            SuggestShared();
            existing.CheckedChanged+=(s,e)=>SwitchFolder(true);
            path.TextChanged+=(s,e)=> {succeeded=false;RefreshPlan();};
            path.Leave+=(s,e)=>SuggestShared();
            shared.TextChanged+=(s,e)=> {succeeded=false;RefreshPlan();};
            FormClosing+=(s,e)=> {if(running){e.Cancel=true;RequestCancel();}};
            operation.Text=weightsOnly?"Закрывать Photoshop не нужно. Будут добавлены только недостающие веса.":"Photoshop нужно закрыть перед установкой панели.";
            RefreshPlan();
            ApplyDpi(this,new Size(828,611));
        }
        private void RefreshPlan() {
            if (running) return;
            if(weightsOnly) {
                foreach(var box in choices.Values)box.Enabled=false;
                portable.Visible=false;
                existing.Enabled=false;
                start.Visible=false;
            }
            long need=choices.Where(x=>x.Value.Checked).SelectMany(x=>x.Key.files).Select(x=>x.size).Sum();
            estimate.Text=need==0?"Выбери хотя бы одну модель.":"Веса с нуля: до "+Engine.GiB(need)+
                (portable.Checked?"  +  ComfyUI Portable":"");
            install.Enabled=need>0&&!String.IsNullOrWhiteSpace(path.Text);
            install.Text=succeeded?"Готово":weightsOnly?"Скачать веса":"Установить";
            log.Enabled=File.Exists(Engine.LogPath);
            start.Enabled=!String.IsNullOrEmpty(Engine.SavedRoot());
        }
        internal string[] ChosenIds() {return choices.Where(x=>x.Value.Checked).Select(x=>x.Key.id).ToArray();}
        internal bool UsesExistingOnly {get {return weightsOnly&&existing.Checked&&!portable.Checked&&!existing.Enabled;}}
        private void SwitchFolder(bool readOld) {
            if(readOld) {
                if(existing.Checked)newPath=path.Text;
                else existingPath=path.Text;
            }
            locationLabel.Text=existing.Checked?"Папка установленного ComfyUI":"Куда установить ComfyUI Portable";
            path.Text=existing.Checked?existingPath:newPath;
            RefreshPlan();
        }
        private void Browse(TextBox box,string text) {
            using(var dialog=new FolderBrowserDialog{Description=text,ShowNewFolderButton=true}) {
                if(Directory.Exists(box.Text))dialog.SelectedPath=box.Text;
                if(dialog.ShowDialog(this)==DialogResult.OK) {
                    box.Text=dialog.SelectedPath;
                    if(box==path)SuggestShared();
                }
            }
        }
        private void SuggestShared() {
            if(existing.Checked&&String.IsNullOrWhiteSpace(shared.Text)) {
                string found=Engine.InferredSharedRoot(path.Text);
                if(!String.IsNullOrWhiteSpace(found))shared.Text=found;
            }
        }
        private void Ui(Action action) {
            if(IsDisposed||Disposing)return;
            if(InvokeRequired)Invoke(action);else action();
        }
        private void UpdateStatus(string message,int percent) {
            Ui(()=> {
                progress.Style=percent<0?ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;
                progress.MarqueeAnimationSpeed=percent<0?28:0;
                if(percent>=0)progress.Value=Math.Min(100,percent);
                operation.Text=message;
            });
        }
        private void SetCancellable(bool enabled) {
            Ui(()=>{cancellable=enabled;cancel.Enabled=enabled;});
        }
        private string AskForWeight(Asset f) {
            string result=null;
            Ui(()=> {using(var dialog=new ImportDialog(f))if(dialog.ShowDialog(this)==DialogResult.OK)result=dialog.Source;});
            return result;
        }
        private void RequestCancel() {
            if(!running||!cancellable||cancellation.IsCancellationRequested)return;
            cancellation.Cancel();cancel.Enabled=false;operation.Text="Останавливаю. Уже скачанные файлы сохранятся.";
        }
        private void ShowError(string message) {MessageBox.Show(this,message,"Local Edit",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        private async Task Run(bool full) {
            if(running)return;
            var selected=new Selection{Models=choices.Where(x=>x.Value.Checked).Select(x=>x.Key).ToArray(),
                Existing=existing.Checked,Folder=path.Text.Trim(),SharedModels=shared.Text.Trim(),WeightsOnly=weightsOnly};
            running=true;cancellable=true;succeeded=false;cancellation=new CancellationTokenSource();
            Control[] inputs=choices.Values.Cast<Control>().Concat(new Control[]{existing,portable,path,shared,chooseShared,browse,start,install}).ToArray();
            foreach(var c in inputs)c.Enabled=false;
            cancel.Text="Отменить";cancel.Enabled=true;
            try {
                await Task.Run(()=>{if(full)engine.Install(selected,cancellation.Token);else engine.RestartConfiguredEngine(cancellation.Token);});
                succeeded=full;
                UpdateStatus(full?(weightsOnly?"Готово. Вернись в Local Edit: панель проверит файлы модели.":"Готово. Открой Photoshop и выбери установленную модель."):"ComfyUI запущен.",100);
            } catch(OperationCanceledException) {
                UpdateStatus("Остановлено. Повторный запуск использует скачанное.",0);
            } catch(Exception e) {
                Engine.Log(e.ToString());
                UpdateStatus("Установка не завершена. Подробности в журнале.",0);ShowError(e.Message);
            } finally {
                cancellation.Dispose();running=false;cancel.Text="Закрыть";cancel.Enabled=true;
                foreach(var c in inputs)c.Enabled=true;
                RefreshPlan();
            }
        }
        private sealed class ImportDialog : Form {
            public string Source {get;private set;}
            public ImportDialog(Asset asset) {
                Text="Файл модели из Hugging Face";AutoScaleMode=AutoScaleMode.None;ClientSize=new Size(590,258);
                StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;
                MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false; BackColor=Color.White;Font=Normal;
                LabelAt(this,"Скачай файл модели",24,17,540,40,Intro,Ink);
                LabelAt(this,"Войди на Hugging Face и прими условия модели. Затем скачай файл и выбери его здесь. Установщик не просит пароль или токен.",24,69,541,61,Normal,Muted);
                LabelAt(this,Path.GetFileName(asset.path)+"  ("+Engine.GiB(asset.TransferLength)+")",24,136,542,32,Strong,Ink);
                var open=ButtonAt(this,"Открыть загрузку",24,194,171,37,false);
                open.Click+=(s,e)=> {
                    try{Process.Start(new ProcessStartInfo(asset.OfficialUrl+"?download=true"){UseShellExecute=true});}
                    catch(Exception x){MessageBox.Show(this,x.Message,"Ссылка не открылась",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
                };
                var stop=ButtonAt(this,"Позже",324,194,102,37,false);stop.DialogResult=DialogResult.Cancel;CancelButton=stop;
                var pick=ButtonAt(this,"Выбрать файл…",438,194,128,37,true);
                pick.Click+=(s,e)=> {
                    using(var file=new OpenFileDialog {Filter="Веса модели (*.safetensors)|*.safetensors",CheckFileExists=true,
                              Multiselect=false,Title="Выбери скачанный "+Path.GetFileName(asset.path)}) {
                        if(file.ShowDialog(this)==DialogResult.OK){Source=file.FileName;DialogResult=DialogResult.OK;}
                    }
                };
                AcceptButton=pick;
                ApplyDpi(this,new Size(590,258));
            }
        }
    }
}
