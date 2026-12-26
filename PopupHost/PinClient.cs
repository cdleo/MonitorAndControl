using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace PopupHost;

/// <summary>
/// Sends what is done in the sign-in box (the PIN, or "Ask for more time") to the GameHost service, and only to it.
/// The message has the same framing as ScreenTimeProtocol (a 4-byte length, then JSON); PopupHost does not compile
/// that code, because the tests load both PopupHost and DeviceMon and the shared types would clash.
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
            var reply = await ExchangeAsync(Request(pin, minutes));
            return reply == null ? (false, unavailableText) : ReadReply(reply, unavailableText);
        }
        catch { return (false, unavailableText); }
    }

    /// <summary>"Ask for more time": the service records the request and says until when the account waits.</summary>
    internal static async Task<(bool Ok, string Message, int SecondsLeft)> AskAsync(string failedText)
    {
        try
        {
            var reply = await ExchangeAsync(AskRequest());
            if (reply == null) return (false, failedText, 0);
            var (ok, message) = ReadReply(reply, failedText);
            return (ok, message, ok ? SecondsLeft(reply) : 0);
        }
        catch { return (false, failedText, 0); }
    }

    // One message to the service and its answer, or null when the service cannot be reached or is not the real one.
    // The message is wiped from memory afterwards (it may hold the PIN).
    private static async Task<byte[]?> ExchangeAsync(byte[] payload)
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
                return null;
            using (var process = Process.GetProcessById((int)pid))
                if (!process.ProcessName.Equals("GameHost", StringComparison.OrdinalIgnoreCase))
                    return null;

            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
            await pipe.WriteAsync(header, timeout.Token);
            await pipe.WriteAsync(payload, timeout.Token);
            await pipe.FlushAsync(timeout.Token);

            var lengthBytes = new byte[4];
            await pipe.ReadExactlyAsync(lengthBytes, timeout.Token);
            var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
            if (length is < 1 or > 65536) return null;
            var reply = new byte[length];
            await pipe.ReadExactlyAsync(reply, timeout.Token);
            return reply;
        }
        catch { return null; }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    /// <summary>The message body (the service fills in who is calling from the pipe itself).</summary>
    internal static byte[] Request(string pin, int minutes) =>
        JsonSerializer.SerializeToUtf8Bytes(new { command = "signin-pin", pin, passMinutes = minutes });

    internal static byte[] AskRequest() => JsonSerializer.SerializeToUtf8Bytes(new { command = "signin-ask" });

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

    /// <summary>How long the account waits for the parent's answer, from the service's yes to "Ask for more time".</summary>
    internal static int SecondsLeft(byte[] reply)
    {
        using var doc = JsonDocument.Parse(reply);
        return doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
               && data.TryGetProperty("secondsLeft", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var seconds)
            ? Math.Clamp(seconds, 0, 3600)
            : 0;
    }
}
