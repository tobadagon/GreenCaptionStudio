using System.Runtime.InteropServices;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Workers;

/// <summary>Detects Sandboxie from a module loaded into the current process.</summary>
public sealed class SandboxieCheck : ISandboxCheck
{
    /// <inheritdoc/>
    public bool IsSandboxed => GetModuleHandle("SbieDll.dll") != IntPtr.Zero;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string moduleName);
}
