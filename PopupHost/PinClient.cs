using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace PopupHost;

/// <summary>
/// Sends the PIN typed in the sign-in box to the GameHost service, and only to it. The message has the same
/// framing as ScreenTimeProtocol (a 4-byte length, then JSON); PopupHost does not compile that code, because the
/// tests load both PopupHost and DeviceMon and the shared types would clash.
/// </summary>
internal static class PinClient
{
    private const string PipeName = "DeviceMon.ScreenTime.v1"; // ScreenTimeProtocol.PipeName

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    internal static async Task<(bool Ok, string Message)> SendAsync(string pin, int minutes, string unavailableText)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(timeout.Token);
            // Never hand the PIN to a pipe some other program opened under the same name: it must be the SYSTEM service.
            if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var session) || session != 0
                || !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid))
                return (false, unavailableText);
            using (var process = Process.GetProcessById((int)pid))
                if (!process.ProcessName.Equals("GameHost", StringComparison.OrdinalIgnoreCase))
                    return (false, unavailableText);

            var payload = Request(pin, minutes);
            try
            {
                var header = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
                await pipe.WriteAsync(header, timeout.Token);
                await pipe.WriteAsync(payload, timeout.Token);
                await pipe.FlushAsync(timeout.Token);
            }
            finally { CryptographicOperations.ZeroMemory(payload); }

            var lengthBytes = new byte[4];
            await pipe.ReadExactlyAsync(lengthBytes, timeout.Token);
            var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
            if (length is < 1 or > 65536) return (false, unavailableText);
            var reply = new byte[length];
            await pipe.ReadExactlyAsync(reply, timeout.Token);
            return ReadReply(reply, unavailableText);
        }
        catch { return (false, unavailableText); }
    }

    /// <summary>The message body (the service fills in who is calling from the pipe itself).</summary>
    internal static byte[] Request(string pin, int minutes) =>
        JsonSerializer.SerializeToUtf8Bytes(new { command = "signin-pin", pin, passMinutes = minutes });

    /// <summary>The service's answer: {"ok":true,"data":{"message":...}} or {"ok":false,"error":...}.</summary>
    internal static (bool Ok, string Message) ReadReply(byte[] reply, string unavailableText)
    {
        using var doc = JsonDocument.Parse(reply);
        var root = doc.RootElement;
        var ok = root.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        string? message = null;
        if (ok && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
               && data.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
            message = m.GetString();
        else if (!ok && root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
            message = e.GetString();
        return (ok, string.IsNullOrWhiteSpace(message) ? (ok ? "" : unavailableText) : message!);
    }
}
