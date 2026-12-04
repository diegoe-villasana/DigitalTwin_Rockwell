using System;
using System.IO;

// Standard .NET startup hook, scoped by the Olympus launcher to its child process.
// Loading this assembly makes its external NativeTypeName available in Emulate 2026.
public static class StartupHook
{
    public static void Initialize()
    {
        var path=Environment.GetEnvironmentVariable("OLYMPUS_NATIVE_LOG");
        if(!string.IsNullOrWhiteSpace(path))
            File.AppendAllText(path,DateTime.UtcNow.ToString("O")+" ASSEMBLY_LOADED "+typeof(StartupHook).Assembly.Location+Environment.NewLine);
    }
}
