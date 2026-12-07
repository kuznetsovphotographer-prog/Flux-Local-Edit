using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

internal static class ModelLauncher {
    [STAThread]
    private static int Main() {
#if QWEN
        const string model="qwen";
#elif FILL
        const string model="fill";
#elif FLUX3
        const string model="flux3";
#else
#error Select a single Local Edit model when building the launcher.
#endif
        try {
            string setup=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LocalEdit","setup","LocalEditSetup.exe");
            if(File.Exists(setup)) {
                var version=FileVersionInfo.GetVersionInfo(setup);
                if(version.ProductName=="Local Edit"&&new Version(version.FileMajorPart,version.FileMinorPart,version.FileBuildPart,version.FilePrivatePart)>=new Version(0,6,3,1)) {
                    using(var process=Process.Start(new ProcessStartInfo(setup,"--model-only "+model) {
                        UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(setup)
                    })) {}
                    return 0;
                }
            }
            MessageBox.Show("Сначала установи Local Edit через новый LocalEditSetup.exe (0.6.3 или новее). После этого модель можно докачать прямо из панели.",
                "Local Edit",MessageBoxButtons.OK,MessageBoxIcon.Information);
        } catch(Exception e) {
            MessageBox.Show("Не удалось открыть LocalEditSetup.exe. Запусти установщик вручную.\n\n"+e.Message,
                "Local Edit",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        return 1;
    }
}
