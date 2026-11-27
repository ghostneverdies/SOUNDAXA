using System;
using System.IO;

namespace SOUNDAXA;

internal static class Dbg
{
    static readonly object gate = new();
    public static readonly string PathOnDisk = Path.Combine(Path.GetTempPath(), "SOUNDAXA-debug.log");
    public static void Log(string tag, string msg)
    {
        try
        {
            var line = $"[C# {DateTime.Now:O}][{tag}] {msg}{Environment.NewLine}";
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { lock (gate) File.AppendAllText(PathOnDisk, line); } catch { }
            });
        }
        catch { }
    }
}
