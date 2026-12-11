using System.Diagnostics;
using System.Text;

var outputPath = @"D:\Juegos\Steam\stream\rimworld\PortablePerformance\documentacion\06_reportes\opencode_run_help.txt";

var psi = new ProcessStartInfo
{
    FileName = @"C:\Users\Ignacio\AppData\Local\Programs\ai.opencode.desktop\resources\opencode-cli.exe",
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    UseShellExecute = false,
};
psi.ArgumentList.Add("run");
psi.ArgumentList.Add("--help");

using var process = new Process { StartInfo = psi };
process.Start();

var stdoutTask = process.StandardOutput.ReadToEndAsync();
var stderrTask = process.StandardError.ReadToEndAsync();

process.WaitForExit();

var stdout = await stdoutTask;
var stderr = await stderrTask;

var content = new StringBuilder();
content.AppendLine($"ExitCode: {process.ExitCode}");
content.AppendLine();
content.AppendLine("=== STDOUT ===");
content.AppendLine(stdout);
content.AppendLine("=== STDERR ===");
content.AppendLine(stderr);

var outputDir = Path.GetDirectoryName(outputPath);
if (!string.IsNullOrEmpty(outputDir))
{
    Directory.CreateDirectory(outputDir);
}

File.WriteAllText(outputPath, content.ToString(), new UTF8Encoding(false));

var lines = content.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
foreach (var line in lines.Take(40))
{
    Console.WriteLine(line);
}

Console.WriteLine($"--- Archivo escrito: {outputPath}");
Console.WriteLine($"--- ExitCode: {process.ExitCode}");

return process.ExitCode;
