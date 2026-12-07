using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

[assembly: AssemblyTitle("Local Edit Setup")]
[assembly: AssemblyDescription("Local Edit for Adobe Photoshop - Windows setup preview")]
[assembly: AssemblyProduct("Local Edit")]
[assembly: AssemblyVersion("0.6.3.1")]
[assembly: AssemblyFileVersion("0.6.3.1")]

namespace LocalEditSetup {
    public class Asset {
        public string name { get; set; }
        public string folder { get; set; }
        public string id { get; set; }
        public string version { get; set; }
        public string url { get; set; }
        public string repo { get; set; }
        public string revision { get; set; }
        public string path { get; set; }
        public long size { get; set; }
        public long sourceSize { get; set; }
        public long unpackedBudget { get; set; }
        public string sha { get; set; }
        public bool gated { get; set; }
        public bool convert { get; set; }
        public string OfficialUrl { get { return url ?? ("https://huggingface.co/" + repo + "/resolve/" + revision + "/" + path); } }
        public long TransferLength { get { return convert ? sourceSize : size; } }
    }
    public class Model {
        public string id { get; set; }
        public string name { get; set; }
        public string panel { get; set; }
        public string[] nodes { get; set; }
        public Asset[] files { get; set; }
    }
    public class Catalog {
        public Asset portable { get; set; }
        public Asset legacy { get; set; }
        public Model[] models { get; set; }
    }
    internal static class Files {
        public static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        public static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 40 * 1024 * 1024, RecursionLimit = 140 }; }
        public static T Parse<T>(string value) { return Json().Deserialize<T>(value); }
        public static Stream Resource(string name) {
            var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (input == null) throw new InvalidOperationException("В установщике отсутствует ресурс: " + name);
            return input;
        }
        public static string Text(string name) { using (var r = new StreamReader(Resource(name), Utf8, true)) return r.ReadToEnd(); }
        public static string Hash(Stream input, CancellationToken cancel) {
            using (var sha = SHA256.Create()) {
                var b = new byte[1024 * 1024];
                int n;
                while ((n = input.Read(b, 0, b.Length)) != 0) {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(b, 0, n, b, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }
        public static bool Exact(string path, long size, string sha, CancellationToken cancel) {
            if (!File.Exists(path) || new FileInfo(path).Length != size) return false;
            using (var input = File.OpenRead(path)) return string.Equals(Hash(input, cancel), sha, StringComparison.OrdinalIgnoreCase);
        }
        public static void CopyOnce(string from, string to, long size, string sha, CancellationToken cancel) {
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            var temp = to + ".import-" + Guid.NewGuid().ToString("N") + ".part";
            try {
                using (var input = File.OpenRead(from))
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    var b = new byte[1024 * 1024]; int n;
                    while ((n = input.Read(b, 0, b.Length)) != 0) {
                        cancel.ThrowIfCancellationRequested();
                        output.Write(b, 0, n);
                    }
                }
                if (!Exact(temp, size, sha, cancel)) throw new IOException("Файл не прошёл проверку SHA-256: " + from);
                cancel.ThrowIfCancellationRequested();
                File.Move(temp, to);
            } finally {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        public static void Atomic(string path, Action<Stream> write, bool replace) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".setup-" + Guid.NewGuid().ToString("N") + ".part";
            try {
                using (var output = new FileStream(temp, FileMode.CreateNew)) write(output);
                if (replace && File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            } finally {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        public static void WriteText(string path, string text) { Atomic(path, s => { var b = Utf8.GetBytes(text); s.Write(b, 0, b.Length); }, true); }
        public static void WriteResource(string path, string name, bool replace) { Atomic(path, s => { using (var i = Resource(name)) i.CopyTo(s); }, replace); }
        public static string WeightPath(string models, Asset f) {
            if (!new[] {"diffusion_models","text_encoders","vae"}.Contains(f.folder) ||
                !System.Text.RegularExpressions.Regex.IsMatch(f.name, @"\A[A-Za-z0-9_.-]+\.safetensors\z"))
                throw new InvalidDataException("Некорректный путь модели в каталоге.");
            var dirs = ModelDirs(models,f.folder);
            var found = dirs.Select(d=>Path.Combine(models,d,f.name)).FirstOrDefault(File.Exists);
            if(found!=null)return found;
            return Path.Combine(models,dirs.FirstOrDefault(d=>Directory.Exists(Path.Combine(models,d)))??f.folder,f.name);
        }
        public static string[] ModelDirs(string root,string folder) {
            string other=folder=="diffusion_models"?"DiffusionModels":folder=="text_encoders"?"TextEncoders":folder;
            return other!=folder&&Directory.Exists(Path.Combine(root,other))?new[]{folder,other}:new[]{folder};
        }
        public static bool FillFp8(string path) {
            try {
                using (var r = new BinaryReader(File.OpenRead(path))) {
                    long n = r.ReadInt64();
                    if (n < 2 || n > 16L * 1024 * 1024 || n >= r.BaseStream.Length - 8) return false;
                    var h = Parse<Dictionary<string,object>>(Utf8.GetString(r.ReadBytes((int)n)));
                    var t = h["img_in.weight"] as Dictionary<string,object>;
                    var shape = ((IList)t["shape"]).Cast<object>().Select(Convert.ToInt64).ToArray();
                    long payload = r.BaseStream.Length - n - 8;
                    return shape.SequenceEqual(new long[]{3072,384}) && (string)t["dtype"] == "F8_E4M3" &&
                        payload > 10L*1024*1024*1024 && h.Count > 100 &&
                        h.Where(v=>v.Key!="__metadata__").Max(v=> Convert.ToInt64(((IList)((Dictionary<string,object>)v.Value)["data_offsets"])[1])) == payload;
                }
            } catch (Exception) { return false; }
        }
        public static Dictionary<string, object> Manifest(string ccx) {
            using (var z = ZipFile.OpenRead(ccx)) {
                var entry = z.GetEntry("manifest.json");
                if (entry == null) throw new InvalidDataException("В CCX нет manifest.json.");
                using (var reader = new StreamReader(entry.Open(), Utf8, true)) return Parse<Dictionary<string,object>>(reader.ReadToEnd());
            }
        }
        public static bool Inside(string value, string parent) {
            return Path.GetFullPath(value).StartsWith(Path.GetFullPath(parent).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }
}
