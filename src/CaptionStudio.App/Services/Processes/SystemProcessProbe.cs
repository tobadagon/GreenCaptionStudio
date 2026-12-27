using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace CaptionStudio.App.Services.Processes;

/// <summary>
/// Reads process identity (start time, executable path) from the real system.
/// Read-only: this class never starts, stops or otherwise changes any process.
/// </summary>
public sealed class SystemProcessProbe : IProcessProbe
{
    /// <inheritdoc/>
    public ProcessIdentity? TryGet(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return Read(process);
        }
        catch (ArgumentException)
        {
            // No process with this PID (it never existed or has already exited).
            return null;
        }
    }

    /// <summary>
    /// Reads the start time and executable path of an open process. Shared
    /// with <see cref="SystemProcessTerminator"/> so both see the identity the
    /// same way.
    /// </summary>
    /// <param name="process">An open process to read.</param>
    /// <returns>
    /// The identity that was read, or null when the process exited while being
    /// read. A null start time or path means that one value could not be read
    /// (access denied, unsupported, ...); it never means "matches anything".
    /// </returns>
    internal static ProcessIdentity? Read(Process process)
    {
        if (HasDefinitelyExited(process))
        {
            return null;
        }

        DateTime? startTime = null;
        try
        {
            startTime = process.StartTime.ToUniversalTime();
        }
        catch (InvalidOperationException)
        {
            // The process exited (or has no readable handle) while being read.
            return null;
        }
        catch (Win32Exception)
        {
            // Could not read the start time; leave it null (unknown).
        }
        catch (NotSupportedException)
        {
            // Could not read the start time; leave it null (unknown).
        }

        string? path = QueryExecutablePath(process.Id);
        if (path is null)
        {
            try
            {
                path = process.MainModule?.FileName;
            }
            catch (InvalidOperationException)
            {
                // The process exited while being read.
                return null;
            }
            catch (Win32Exception)
            {
                // Access denied or the main module is unavailable; leave it null.
            }
            catch (NotSupportedException)
            {
                // Leave it null (unknown).
            }
        }

        if (HasDefinitelyExited(process))
        {
            return null;
        }

        return new ProcessIdentity(process.Id, startTime, path);
    }

    private static string? QueryExecutablePath(int processId)
    {
        using SafeProcessHandle handle = OpenProcess(0x1000, false, processId);
        if (handle.IsInvalid)
        {
            return null;
        }

        var buffer = new StringBuilder(32768);
        uint size = (uint)buffer.Capacity;
        return QueryFullProcessImageNameW(handle, 0, buffer, ref size) && size > 0
            ? buffer.ToString()
            : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint desiredAccess,
        bool inheritHandle,
        int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(
        SafeProcessHandle processHandle,
        uint flags,
        StringBuilder executableName,
        ref uint size);

    /// <summary>
    /// True when the process has definitely exited. When the exit state
    /// cannot be determined (Win32Exception, NotSupportedException) the
    /// answer is false: unknown means "keep reading", and the individual
    /// reads report whatever they could not read as null.
    /// </summary>
    private static bool HasDefinitelyExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            // The process exited (or has no readable handle).
            return true;
        }
        catch (Win32Exception)
        {
            // Unknown; keep reading.
            return false;
        }
        catch (NotSupportedException)
        {
            // Unknown; keep reading.
            return false;
        }
    }
}