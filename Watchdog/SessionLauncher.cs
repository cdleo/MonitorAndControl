using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MonitorAndControlWatchdog;

/// <summary>Starts a program on a signed-in account's desktop, as that account (never as SYSTEM).</summary>
internal static class SessionLauncher
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle handle, uint exitCode);

    /// <summary>Returns the new process's handle (the caller disposes it) and its id.</summary>
    internal static (SafeProcessHandle Process, int ProcessId) Start(uint sessionId, string exePath, string arguments)
    {
        if (!NativeMethods.WTSQueryUserToken(sessionId, out var userToken))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "WTSQueryUserToken failed");
        try
        {
            var sa = new NativeMethods.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<NativeMethods.SECURITY_ATTRIBUTES>() };
            if (!NativeMethods.DuplicateTokenEx(
                    userToken,
                    NativeMethods.TOKEN_ALL_ACCESS,
                    ref sa,
                    NativeMethods.SECURITY_IMPERSONATION_LEVEL.SecurityIdentification,
                    NativeMethods.TOKEN_TYPE.TokenPrimary,
                    out var primaryToken))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DuplicateTokenEx failed");
            try
            {
                if (!NativeMethods.CreateEnvironmentBlock(out var environment, primaryToken, false))
                    environment = IntPtr.Zero;
                try
                {
                    var startupInfo = new NativeMethods.STARTUPINFO();
                    startupInfo.cb = Marshal.SizeOf<NativeMethods.STARTUPINFO>();
                    startupInfo.lpDesktop = "winsta0\\default";
                    var commandLine = $"\"{exePath}\"" + (arguments.Length > 0 ? " " + arguments : "");
                    var workingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
                    if (!NativeMethods.CreateProcessAsUser(primaryToken, null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                            NativeMethods.CREATE_UNICODE_ENVIRONMENT, environment, workingDirectory, ref startupInfo, out var processInfo))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUser failed");
                    NativeMethods.CloseHandle(processInfo.hThread);
                    return (new SafeProcessHandle(processInfo.hProcess, ownsHandle: true), processInfo.dwProcessId);
                }
                finally
                {
                    if (environment != IntPtr.Zero)
                        NativeMethods.DestroyEnvironmentBlock(environment);
                }
            }
            finally
            {
                NativeMethods.CloseHandle(primaryToken);
            }
        }
        finally
        {
            NativeMethods.CloseHandle(userToken);
        }
    }

    /// <summary>Ends a process this service started (a box that is no longer needed).</summary>
    internal static void Stop(SafeProcessHandle process)
    {
        if (!HasExited(process)) TerminateProcess(process, 0);
    }

    /// <summary>True once the process has ended (or its handle is no longer usable).</summary>
    internal static bool HasExited(SafeProcessHandle process) =>
        process.IsInvalid || process.IsClosed || WaitForSingleObject(process, 0) != 0x00000102; // WAIT_TIMEOUT
}
