using System;
using System.IO;
using System.Text;

namespace PenumbraGearPreview;

/// <summary>
/// A step-by-step record of what Gear Preview did, written to trace.log in the plugin's config folder
/// (%AppData%\XIVLauncher\pluginConfigs\PenumbraGearPreview). Started fresh every time the plugin loads, and capped in size.
/// </summary>
internal static class Trace
{
    private const long MaxBytes = 4 * 1024 * 1024;

    private static StreamWriter? writer;
    private static long          written;

    public static string? FilePath { get; private set; }

    public static void Start(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            FilePath = Path.Combine(directory, "trace.log");
            var stream = new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            writer  = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            written = 0;
            Write($"Gear Preview {typeof(Trace).Assembly.GetName().Version} started.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not start the trace file.");
            writer = null;
        }
    }

    private static readonly object Gate = new();

    public static void Write(string message)
    {
        if (writer == null || written > MaxBytes)
            return;

        try
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
            lock (Gate)
            {
                writer.WriteLine(line);
                written += line.Length + 2;
                if (written > MaxBytes)
                    writer.WriteLine("(trace full, nothing more is written until the plugin reloads)");
            }
        }
        catch
        {
            // Tracing must never break the plugin.
        }
    }

    public static void Stop()
    {
        try
        {
            writer?.Dispose();
        }
        catch
        {
            // ignored
        }

        writer = null;
    }
}
