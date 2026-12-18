// Local Named Pipe CLI IPC server/client (`DiyarDesk.exe --ctl ...`) + local Solar/Dark-Mode helper.
// 100% local-only, C# 5 compatible (.NET Framework 4.x csc.exe).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

static class EnvironmentHelper
{
    public static bool IsSystemDarkMode()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
            {
                if (k != null)
                {
                    object v = k.GetValue("AppsUseLightTheme");
                    if (v is int) return ((int)v) == 0;
                }
            }
        }
        catch { }
        return false;
    }

    public static string BuildSolarMessage(bool solarSync)
    {
        DateTime now = DateTime.Now;
        double h = now.Hour + (now.Minute / 60.0);
        string phase = "night";
        if (h >= 5.0 && h < 8.0) phase = "dawn";
        else if (h >= 8.0 && h < 17.0) phase = "day";
        else if (h >= 17.0 && h < 20.0) phase = "dusk";
        int month = now.Month;
        string season = "winter";
        if (month >= 3 && month <= 5) season = "spring";
        else if (month >= 6 && month <= 8) season = "summer";
        else if (month >= 9 && month <= 11) season = "autumn";
        double daylight = Math.Sin(((h - 6.0) / 12.0) * Math.PI);
        if (daylight < 0.0) daylight = 0.0;
        if (daylight > 1.0) daylight = 1.0;
        return Json.Stringify(Json.Obj(
            "t", "environment",
            "hour", Math.Round(h, 2),
            "phase", phase,
            "month", month,
            "season", season,
            "daylight", Math.Round(daylight, 3),
            "darkMode", IsSystemDarkMode(),
            "solarSync", solarSync));
    }
}

sealed class IpcControlServer
{
    public const int MaxRequestBytes = 64 * 1024;
    public const int MaxResponseBytes = 256 * 1024;
    const int MaxConcurrentClients = 4;
    const int ClientTimeoutMs = 5000;

    public static string PipeName
    {
        get { return "DiyarDesk_IPC" + InstallProfile.Suffix; }
    }

    static PipeSecurity CreateCurrentUserPipeSecurity()
    {
        try
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                SecurityIdentifier currentUser = identity != null ? identity.User : null;
                if (currentUser == null)
                {
                    Log.Write("[IPC] Warning: could not resolve current user SID for Named Pipe ACL");
                    return null;
                }
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
                return security;
            }
        }
        catch (Exception ex)
        {
            Log.Write("[IPC] Failed to build PipeSecurity: " + ex.Message);
            return null;
        }
    }

    public static string ReadBoundedLine(Stream stream, int maxBytes, out bool tooLarge)
    {
        tooLarge = false;
        using (var ms = new MemoryStream())
        {
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0 || b == '\n') break;
                if (ms.Length >= maxBytes)
                {
                    tooLarge = true;
                    return null;
                }
                ms.WriteByte((byte)b);
            }
            byte[] buf = ms.ToArray();
            int len = buf.Length;
            if (len > 0 && buf[len - 1] == (byte)'\r') len--;
            return new UTF8Encoding(false).GetString(buf, 0, len);
        }
    }

    public static string ReadBoundedLineWithTimeout(Stream stream, int maxBytes, int timeoutMs, out bool tooLarge, out bool timedOut)
    {
        tooLarge = false;
        timedOut = false;
        long deadlineMs = (DateTime.UtcNow.Ticks / 10000L) + timeoutMs;
        byte[] one = new byte[1];
        using (var ms = new MemoryStream())
        {
            while (true)
            {
                int rem = (int)(deadlineMs - (DateTime.UtcNow.Ticks / 10000L));
                if (rem <= 0)
                {
                    timedOut = true;
                    return null;
                }
                IAsyncResult ar = stream.BeginRead(one, 0, 1, null, null);
                if (!ar.CompletedSynchronously && !ar.AsyncWaitHandle.WaitOne(rem))
                {
                    timedOut = true;
                    return null;
                }
                int n = stream.EndRead(ar);
                if (n <= 0) break;
                int b = one[0];
                if (b == '\n') break;
                if (ms.Length >= maxBytes)
                {
                    tooLarge = true;
                    return null;
                }
                ms.WriteByte((byte)b);
            }
            byte[] buf = ms.ToArray();
            int len = buf.Length;
            if (len > 0 && buf[len - 1] == (byte)'\r') len--;
            return new UTF8Encoding(false).GetString(buf, 0, len);
        }
    }

    readonly Func<Dictionary<string, object>, Dictionary<string, object>> handler;
    readonly SemaphoreSlim clientSlots = new SemaphoreSlim(MaxConcurrentClients, MaxConcurrentClients);
    volatile bool running;
    Thread worker;

    public IpcControlServer(Func<Dictionary<string, object>, Dictionary<string, object>> handler)
    {
        this.handler = handler;
    }

    public void Start()
    {
        if (running) return;
        running = true;
        worker = new Thread(AcceptLoop);
        worker.IsBackground = true;
        worker.Name = "DiyarDesk-IPC";
        worker.Start();
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        try
        {
            using (var wake = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
            {
                wake.Connect(150);
            }
        }
        catch { }
    }

    void AcceptLoop()
    {
        PipeSecurity pipeSecurity = CreateCurrentUserPipeSecurity();
        if (pipeSecurity == null)
        {
            Log.Write("[IPC] Refusing to start Named Pipe server without current-user SID ACL (fail-closed).");
            running = false;
            return;
        }
        while (running)
        {
            if (!clientSlots.Wait(250)) continue;
            NamedPipeServerStream server = null;
            bool handedOff = false;
            try
            {
                server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    MaxConcurrentClients,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    4096,
                    4096,
                    pipeSecurity);
                server.WaitForConnection();
                if (!running) break;
                NamedPipeServerStream clientPipe = server;
                server = null;
                handedOff = ThreadPool.QueueUserWorkItem(delegate { HandleClient(clientPipe); });
                if (!handedOff)
                {
                    try { clientPipe.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                if (!running) break;
                Log.Write("[IPC] AcceptLoop error: " + ex.Message);
                Thread.Sleep(150);
            }
            finally
            {
                if (server != null)
                {
                    try { server.Dispose(); } catch { }
                }
                if (!handedOff)
                {
                    try { clientSlots.Release(); } catch { }
                }
            }
        }
    }

    void HandleClient(NamedPipeServerStream pipe)
    {
        try
        {
            ServeClient(pipe);
        }
        finally
        {
            try { pipe.Dispose(); } catch { }
            try { clientSlots.Release(); } catch { }
        }
    }

    void ServeClient(NamedPipeServerStream pipe)
    {
        try
        {
            bool tooLarge, timedOut;
            string line = ReadBoundedLineWithTimeout(pipe, MaxRequestBytes, ClientTimeoutMs, out tooLarge, out timedOut);
            if (timedOut)
            {
                Log.Write("[IPC] Client read timed out after " + ClientTimeoutMs + " ms");
                return;
            }
            Dictionary<string, object> resp;
            if (tooLarge)
            {
                Log.Write("[IPC] Rejected oversized request (>" + MaxRequestBytes + " bytes)");
                resp = Json.Obj("ok", false, "error", "request too large (max 64 KB)");
            }
            else if (string.IsNullOrWhiteSpace(line))
            {
                resp = Json.Obj("ok", false, "error", "empty request");
            }
            else
            {
                var req = Json.Parse(line) as Dictionary<string, object>;
                if (req == null)
                    resp = Json.Obj("ok", false, "error", "invalid json object");
                else
                    resp = handler(req);
            }
            byte[] outBytes = new UTF8Encoding(false).GetBytes(Json.Stringify(resp) + "\n");
            if (outBytes.Length > MaxResponseBytes)
            {
                Log.Write("[IPC] Response exceeded " + MaxResponseBytes + " bytes (" + outBytes.Length + " bytes); returning error");
                var errResp = Json.Obj("ok", false, "error", "response too large (max 256 KB)");
                outBytes = new UTF8Encoding(false).GetBytes(Json.Stringify(errResp) + "\n");
            }
            pipe.Write(outBytes, 0, outBytes.Length);
            pipe.Flush();
        }
        catch (Exception ex)
        {
            Log.Write("[IPC] ServeClient error: " + ex.Message);
        }
    }
}

static class IpcControlClient
{
    [DllImport("kernel32.dll")]
    static extern bool AttachConsole(int dwProcessId);

    static object ParseValue(string raw)
    {
        if (raw == null) return "";
        string low = raw.Trim().ToLowerInvariant();
        if (low == "true") return true;
        if (low == "false") return false;
        int iv;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) return iv;
        double dv;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) return dv;
        return raw;
    }

    public static int Run(string[] args)
    {
        try { AttachConsole(-1); } catch { }
        // args starts at "--ctl"
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: DiyarDesk.exe --ctl <status|setwp|setprop|switcher|caelestia|ml4w|ambxst|next|prev|transition|apply-preset|icon-snapshot|focus-rules|icon-islands|pause|play|toggle|random|lowmode|solar|window-aware|system-bridge|playlist|reload|exit> [args...]");
            return 2;
        }
        bool asJson = false;
        var positional = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--json") asJson = true;
            else positional.Add(args[i]);
        }
        if (positional.Count == 0) return 2;

        string cmd = positional[0].ToLowerInvariant();
        var req = Json.Obj("cmd", cmd);
        if (cmd == "setwp" && positional.Count >= 2)
        {
            req["theme"] = positional[1];
        }
        else if (cmd == "setprop" && positional.Count >= 3)
        {
            req["key"] = positional[1];
            req["value"] = ParseValue(positional[2]);
            if (positional.Count >= 4) req["theme"] = positional[3];
        }
        else if (cmd == "apply-preset" && positional.Count >= 2)
        {
            try { req["path"] = Path.GetFullPath(positional[1]); }
            catch { req["path"] = positional[1]; }
        }
        else if (cmd == "icon-snapshot")
        {
            req["action"] = positional.Count >= 2 ? positional[1].ToLowerInvariant() : "status";
        }
        else if (cmd == "transition")
        {
            req["style"] = positional.Count >= 2 ? positional[1].ToLowerInvariant() : "status";
        }
        else if (cmd == "caelestia")
        {
            req["action"] = positional.Count >= 2 ? positional[1].ToLowerInvariant() : "toggle";
            if (positional.Count >= 3) req["arg"] = positional[2].ToLowerInvariant();
        }
        else if (cmd == "ml4w")
        {
            req["action"] = positional.Count >= 2 ? positional[1].ToLowerInvariant() : "toggle";
            if (positional.Count >= 3) req["arg"] = positional[2].ToLowerInvariant();
        }
        else if (cmd == "ambxst")
        {
            req["action"] = positional.Count >= 2 ? positional[1].ToLowerInvariant() : "toggle";
            if (positional.Count >= 3) req["arg"] = positional[2].ToLowerInvariant();
        }
        else if ((cmd == "lowmode" || cmd == "solar" || cmd == "window-aware" || cmd == "system-bridge" || cmd == "mpv" || cmd == "rust-gl" || cmd == "focus-rules" || cmd == "icon-islands"))
        {
            req["state"] = positional.Count >= 2 ? positional[1].ToLowerInvariant() : "toggle";
        }
        else if (cmd == "playlist")
        {
            req["action"] = positional.Count >= 2 ? positional[1].ToLowerInvariant() : "status";
            int mins;
            if (positional.Count >= 3 && int.TryParse(positional[2], out mins) && mins > 0)
                req["interval"] = mins;
        }

        try
        {
            using (var client = new NamedPipeClientStream(".", IpcControlServer.PipeName, PipeDirection.InOut))
            {
                client.Connect(2500);
                byte[] bytes = new UTF8Encoding(false).GetBytes(Json.Stringify(req) + "\n");
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
                bool respTooLarge;
                string line = IpcControlServer.ReadBoundedLine(client, IpcControlServer.MaxResponseBytes, out respTooLarge);
                if (respTooLarge || string.IsNullOrEmpty(line))
                {
                    Console.Error.WriteLine(respTooLarge ? "error: response too large" : "error: empty response");
                    return 1;
                }
                var resp = Json.Parse(line) as Dictionary<string, object>;
                bool ok = resp != null && resp.ContainsKey("ok") && resp["ok"] is bool && (bool)resp["ok"];
                if (asJson)
                {
                    Console.WriteLine(line);
                }
                else if (ok)
                {
                    object msgObj;
                    if (resp.TryGetValue("message", out msgObj) && msgObj != null)
                        Console.WriteLine(Convert.ToString(msgObj, CultureInfo.InvariantCulture));
                    else
                        Console.WriteLine(line);
                }
                else
                {
                    object errObj = null;
                    if (resp != null) resp.TryGetValue("error", out errObj);
                    Console.Error.WriteLine("error: " + (errObj != null ? Convert.ToString(errObj, CultureInfo.InvariantCulture) : "command failed"));
                }
                return ok ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: DiyarDesk is not running (" + ex.Message + ")");
            return 1;
        }
    }

    public static bool TryApplyPreset(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return false;
        string fullPath = filePath;
        try { fullPath = Path.GetFullPath(filePath); } catch { }
        try
        {
            var req = Json.Obj("cmd", "apply-preset", "path", fullPath);
            using (var client = new NamedPipeClientStream(".", IpcControlServer.PipeName, PipeDirection.InOut))
            {
                client.Connect(1500);
                byte[] bytes = new UTF8Encoding(false).GetBytes(Json.Stringify(req) + "\n");
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
                bool respTooLarge;
                string line = IpcControlServer.ReadBoundedLine(client, IpcControlServer.MaxResponseBytes, out respTooLarge);
                if (respTooLarge || string.IsNullOrEmpty(line)) return false;
                var resp = Json.Parse(line) as Dictionary<string, object>;
                return resp != null && resp.ContainsKey("ok") && resp["ok"] is bool && (bool)resp["ok"];
            }
        }
        catch
        {
            return false;
        }
    }
}
