using System.Reflection;
using System.Runtime.InteropServices;
using BassApi = Un4seen.Bass.Bass;

namespace LemonNeo.Audio;

internal static class BassRuntime
{
    // Both Bass.Net and BassOutput declare native imports.
    static BassRuntime()
    {
        NativeLibrary.SetDllImportResolver(typeof(BassApi).Assembly, Resolve);
        NativeLibrary.SetDllImportResolver(typeof(BassRuntime).Assembly, Resolve);
    }

    internal static void EnsureLoaded() { }

    internal static string LibraryPath(string name)
    {
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx"
            : OperatingSystem.IsLinux() ? "linux" : throw new PlatformNotSupportedException();
        var rid = $"{os}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
        var file = os switch
        {
            "win" => $"{name}.dll",
            "osx" => $"lib{name}.dylib",
            _ => $"lib{name}.so"
        };
        return Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", file);
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        var library = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
        if (library.StartsWith("lib", StringComparison.Ordinal)) library = library[3..];
        return library is "bass" or "bass_fx" or "bassmix" or "basswasapi" or "bassasio" or "bassflac"
            or "bassenc" or "bassenc_flac"
            ? NativeLibrary.Load(LibraryPath(library)) : nint.Zero;
    }
}
