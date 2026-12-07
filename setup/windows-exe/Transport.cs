using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;

namespace LocalEditSetup {
    internal sealed class Transport : IDisposable {
        private readonly HttpClient client = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false });
        private readonly HttpClient local = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseProxy=false });
        public Transport() {
            client.Timeout = TimeSpan.FromSeconds(45);
            local.Timeout = TimeSpan.FromSeconds(8);
        }
        public void Dispose() { client.Dispose(); local.Dispose(); }

        public string LocalJson(string path, CancellationToken cancel) {
            using (var resp = local.GetAsync("http://127.0.0.1:8188"+path, cancel).GetAwaiter().GetResult()) {
                resp.EnsureSuccessStatusCode();
                return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
        }
        private HttpResponseMessage Open(Uri uri, long offset, CancellationToken cancel) {
            for (int i=0;i<10;i++) {
                if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
                    throw new IOException("Небезопасный адрес загрузки.");
                using (var req = new HttpRequestMessage(HttpMethod.Get, uri)) {
                    if (offset>0) req.Headers.Range = new RangeHeaderValue(offset,null);
                    var r = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel).GetAwaiter().GetResult();
                    int code = (int)r.StatusCode;
                    if (code < 300 || code >= 400) return r;
                    var next = r.Headers.Location;
                    r.Dispose();
                    if (next == null) throw new IOException("Сервер вернул перенаправление без адреса.");
                    uri = next.IsAbsoluteUri ? next : new Uri(uri,next);
                }
            }
            throw new IOException("Слишком много перенаправлений при загрузке.");
        }
        public void Fetch(Asset f, string destination, Action<int> report, CancellationToken cancel) {
            if (File.Exists(destination)) {
                if (Files.Exact(destination,f.size,f.sha,cancel)) return;
                throw new IOException("Существующий файл отличается и не был изменён: " + destination);
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(f.sha ?? "", @"\A[a-fA-F0-9]{64}\z") || f.size <= 0)
                throw new InvalidDataException("Файл не закреплён контрольной суммой.");
            var uri = new Uri(f.OfficialUrl);
            if (!new[]{"github.com","raw.githubusercontent.com","huggingface.co"}.ContainsHost(uri.Host))
                throw new IOException("Источник не входит в каталог установщика.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string partial = destination+".local-edit.part";
            if (File.Exists(partial) && (File.GetAttributes(partial)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Частичный файл является ссылкой: "+partial);
            long offset = File.Exists(partial)?new FileInfo(partial).Length:0;
            if (offset > f.size) throw new IOException("Размер частичного файла неверен: " + partial);
            if (offset < f.size) {
                using (var response = Open(uri,offset,cancel)) {
                    if (!response.IsSuccessStatusCode)
                        throw new IOException("Не удалось загрузить " + f.name + " (HTTP " + (int)response.StatusCode + "). Повторный запуск продолжит загрузку.");
                    if (response.StatusCode == HttpStatusCode.PartialContent) {
                        var range = response.Content.Headers.ContentRange;
                        if (range == null || range.From != offset || (range.Length.HasValue && range.Length != f.size))
                            throw new IOException("Сервер вернул неверный диапазон файла.");
                    } else offset=0;
                    if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength != f.size-offset)
                        throw new IOException("Размер файла на сервере не совпадает с каталогом.");
                    using (var input = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (var output = new FileStream(partial,offset==0?FileMode.Create:FileMode.Append,FileAccess.Write,FileShare.None)) {
                        var b=new byte[256*1024]; int n; long count=offset; int last=-1;
                        while (true) {
                            cancel.ThrowIfCancellationRequested();
                            using (var read = CancellationTokenSource.CreateLinkedTokenSource(cancel)) {
                                read.CancelAfter(45000);
                                var task=input.ReadAsync(b,0,b.Length,read.Token);
                                using (read.Token.Register(input.Close)) {
                                    try { n=task.GetAwaiter().GetResult(); }
                                    catch (Exception) { cancel.ThrowIfCancellationRequested(); if (read.IsCancellationRequested) throw new IOException("Сервер не отвечает. Повторный запуск продолжит загрузку."); throw; }
                                }
                            }
                            if (n==0) break;
                            if (count+n>f.size) throw new IOException("Загрузка превысила ожидаемый размер.");
                            output.Write(b,0,n); count+=n;
                            int percent=(int)(count*100/f.size);
                            if (percent!=last) {report(percent);last=percent;}
                        }
                    }
                }
            }
            report(-1);
            if (!Files.Exact(partial,f.size,f.sha,cancel))
                throw new IOException("Размер или SHA-256 не совпали. Если повторный запуск не помогает, перемести этот непроверенный файл: "+partial);
            cancel.ThrowIfCancellationRequested();
            File.Move(partial,destination);
        }
    }
    internal static class Processes {
        public static string Quote(string value) {
            if (value.IndexOf('"')>=0) throw new ArgumentException("Кавычка в пути недопустима.");
            int tail=value.Length-value.TrimEnd('\\').Length;
            return "\""+value+new string('\\',tail)+"\"";
        }
        public static int Quiet(string program, string args, string folder, CancellationToken cancel, Action<string> log) {
            var start=new ProcessStartInfo(program,args) { WorkingDirectory=folder, UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardOutput=true, RedirectStandardError=true };
            using(var p=new Process {StartInfo=start}) {
                p.OutputDataReceived+=(s,e)=> {if(e.Data!=null) log(e.Data);};
                p.ErrorDataReceived+=(s,e)=> {if(e.Data!=null) log(e.Data);};
                p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                while(!p.WaitForExit(150)) if(cancel.IsCancellationRequested) {
                    try {p.Kill();p.WaitForExit(2000);} catch(InvalidOperationException) {}
                    cancel.ThrowIfCancellationRequested();
                }
                p.WaitForExit();
                cancel.ThrowIfCancellationRequested();
                return p.ExitCode;
            }
        }
        internal static bool ContainsHost(this string[] values,string host) {
            return Array.Exists(values, h=>String.Equals(h,host,StringComparison.OrdinalIgnoreCase));
        }
    }
}
