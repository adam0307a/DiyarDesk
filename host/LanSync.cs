using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Cloud-free local Wi-Fi (LAN) pairing & custom theme transfer server for Android companions.
// Disabled by default; starts only on explicit user action with a short-lived 128-bit
// pairing secret and challenge-response + HMAC-SHA256 authenticated requests (protocol v3).
sealed class LanSyncServer
{
    const int PairTtlSeconds = 600;
    const int MaxFailedAttempts = 5;
    const int MaxGlobalFailedAttempts = 50;
    const int MaxTrackedFailedIps = 64;
    const int ChallengeTtlSeconds = 60;
    const int MaxPendingNonces = 16;
    const int MaxActiveSessions = 8;
    const int MaxSeenReqNonces = 512;
    const int MaxLineBytes = 4096;
    const int MaxHeaders = 32;
    const int MaxHeaderBytes = 16384;
    const int MaxAuthBodyBytes = 4096;
    const int MaxHandoffBodyBytes = 262144;
    const int MaxClockSkewSeconds = 120;

    sealed class LanSession
    {
        public byte[] Key;
        public DateTime ExpiresUtc;
        public readonly Dictionary<string, long> SeenNonces = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    }

    readonly object sync = new object();
    public Action<Dictionary<string, object>> HandoffReceived;
    TcpListener listener;
    Thread acceptThread;
    volatile bool running;
    string pairingSecret = "";
    string hostIp = "127.0.0.1";
    int port;
    DateTime expiresUtc = DateTime.MinValue;
    int totalFailedAttempts;
    readonly Dictionary<string, int> failedAttemptsByIp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> pendingNonces = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, LanSession> sessions = new Dictionary<string, LanSession>(StringComparer.OrdinalIgnoreCase);

    public static string DetectLanIp()
    {
        try
        {
            using (var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                sock.Connect("192.0.2.1", 80);
                var ep = sock.LocalEndPoint as IPEndPoint;
                if (ep != null)
                {
                    string ip = ep.Address.ToString();
                    if (!string.IsNullOrEmpty(ip) && !ip.StartsWith("127.", StringComparison.Ordinal))
                        return ip;
                }
            }
        }
        catch { }
        return "127.0.0.1";
    }

    static string GeneratePairingSecret()
    {
        return RandomHex(16);
    }

    static string RandomHex(int byteCount)
    {
        byte[] buf = new byte[byteCount];
        using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(buf);
        return ToLowerHex(buf);
    }

    static string ToLowerHex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        for (int i = 0; i < bytes.Length; i++)
            sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    static bool IsHexString(string s, int minLen, int maxLen)
    {
        if (string.IsNullOrEmpty(s) || s.Length < minLen || s.Length > maxLen) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    static bool ConstantTimeEquals(string a, string b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    static byte[] ComputeHmac(byte[] key, string text)
    {
        byte[] msg = Encoding.UTF8.GetBytes(text);
        using (var h = new HMACSHA256(key))
        {
            return h.ComputeHash(msg);
        }
    }

    static string ComputeSha256Hex(byte[] data)
    {
        using (var sha = SHA256.Create())
        {
            return ToLowerHex(sha.ComputeHash(data ?? new byte[0]));
        }
    }

    static long UnixNow()
    {
        return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
    }

    public Dictionary<string, object> Start()
    {
        Stop();
        string ip = DetectLanIp();
        IPAddress bindAddr;
        if (!IPAddress.TryParse(ip, out bindAddr))
            bindAddr = IPAddress.Loopback;

        TcpListener tcp;
        try
        {
            tcp = new TcpListener(bindAddr, 0);
            tcp.Start();
        }
        catch (Exception ex)
        {
            Log.Write("[SYNC] Bind failed on " + bindAddr + ", falling back to loopback: " + ex.Message);
            bindAddr = IPAddress.Loopback;
            ip = "127.0.0.1";
            tcp = new TcpListener(bindAddr, 0);
            tcp.Start();
        }

        int boundPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
        string generatedSecret = GeneratePairingSecret();

        lock (sync)
        {
            listener = tcp;
            port = boundPort;
            pairingSecret = generatedSecret;
            hostIp = ip;
            expiresUtc = DateTime.UtcNow.AddSeconds(PairTtlSeconds);
            totalFailedAttempts = 0;
            failedAttemptsByIp.Clear();
            pendingNonces.Clear();
            sessions.Clear();
            running = true;
        }

        acceptThread = new Thread(AcceptLoop);
        acceptThread.IsBackground = true;
        acceptThread.Name = "DiyarDesk-LanPair";
        acceptThread.Start();
        Log.Write("[SYNC] LAN pairing v3 (128-bit secret) started on " + ip + ":" + boundPort);
        return Info();
    }

    public Dictionary<string, object> Info()
    {
        lock (sync)
        {
            int rem = running ? Math.Max(0, (int)(expiresUtc - DateTime.UtcNow).TotalSeconds) : 0;
            bool active = running && rem > 0 && totalFailedAttempts < MaxGlobalFailedAttempts;
            return Json.Obj(
                "active", active,
                "host", hostIp,
                "port", port,
                "secret", active ? pairingSecret : "",
                "pin", active ? pairingSecret : "",
                "uri", active ? ("diyardesk://pair?host=" + hostIp + "&port=" + port + "&secret=" + pairingSecret) : "",
                "expiresIn", rem,
                "protocol", 3
            );
        }
    }

    public void Stop()
    {
        TcpListener old;
        lock (sync)
        {
            running = false;
            old = listener;
            listener = null;
            pairingSecret = "";
            port = 0;
            expiresUtc = DateTime.MinValue;
            totalFailedAttempts = 0;
            failedAttemptsByIp.Clear();
            pendingNonces.Clear();
            sessions.Clear();
        }
        if (old != null)
        {
            try { old.Stop(); }
            catch (Exception ex) { Log.Write("[SYNC] Listener stop error: " + ex.Message); }
        }
    }

    void AcceptLoop()
    {
        while (running)
        {
            TcpClient client = null;
            try
            {
                TcpListener l;
                lock (sync) { l = listener; }
                if (l == null) break;
                client = l.AcceptTcpClient();
            }
            catch (Exception ex)
            {
                if (!running) break;
                Log.Write("[SYNC] AcceptLoop error: " + ex.Message);
                continue;
            }
            ThreadPool.QueueUserWorkItem(delegate { HandleClient(client); });
        }
    }

    static string ReadBoundedAsciiLine(Stream stream, int maxBytes, out bool tooLarge, out bool eof)
    {
        tooLarge = false;
        eof = false;
        using (var ms = new MemoryStream())
        {
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0)
                {
                    if (ms.Length == 0) eof = true;
                    break;
                }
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
            return Encoding.ASCII.GetString(buf, 0, len);
        }
    }

    static byte[] ReadExactBytes(Stream stream, int count)
    {
        byte[] buf = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = stream.Read(buf, offset, count - offset);
            if (n <= 0) return null;
            offset += n;
        }
        return buf;
    }

    static string NormalizeIp(string remoteIp)
    {
        return string.IsNullOrEmpty(remoteIp) ? "unknown" : remoteIp;
    }

    int GetIpFailsLocked(string remoteIp)
    {
        int count;
        return failedAttemptsByIp.TryGetValue(NormalizeIp(remoteIp), out count) ? count : 0;
    }

    bool IsLockedOutLocked(string remoteIp, DateTime now)
    {
        return !running || now >= expiresUtc || totalFailedAttempts >= MaxGlobalFailedAttempts || GetIpFailsLocked(remoteIp) >= MaxFailedAttempts;
    }

    int RecordFailureLocked(string remoteIp)
    {
        totalFailedAttempts++;
        string ip = NormalizeIp(remoteIp);
        int cur;
        if (!failedAttemptsByIp.TryGetValue(ip, out cur))
        {
            while (failedAttemptsByIp.Count >= MaxTrackedFailedIps)
            {
                string lowestIp = null;
                int lowestCount = int.MaxValue;
                foreach (var kv in failedAttemptsByIp)
                {
                    if (kv.Value < lowestCount)
                    {
                        lowestCount = kv.Value;
                        lowestIp = kv.Key;
                    }
                }
                if (lowestIp == null) break;
                failedAttemptsByIp.Remove(lowestIp);
            }
            cur = 0;
        }
        cur++;
        failedAttemptsByIp[ip] = cur;
        return cur;
    }

    string IssueChallengeNonce(string remoteIp, out int statusCode)
    {
        lock (sync)
        {
            DateTime now = DateTime.UtcNow;
            if (IsLockedOutLocked(remoteIp, now))
            {
                statusCode = 410;
                return null;
            }
            var expired = new List<string>();
            foreach (var kv in pendingNonces)
            {
                if (now >= kv.Value) expired.Add(kv.Key);
            }
            for (int i = 0; i < expired.Count; i++) pendingNonces.Remove(expired[i]);

            while (pendingNonces.Count >= MaxPendingNonces)
            {
                string oldestKey = null;
                DateTime oldestExp = DateTime.MaxValue;
                foreach (var kv in pendingNonces)
                {
                    if (kv.Value < oldestExp)
                    {
                        oldestExp = kv.Value;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey == null) break;
                pendingNonces.Remove(oldestKey);
            }

            string nonce = RandomHex(16);
            pendingNonces[nonce] = now.AddSeconds(ChallengeTtlSeconds);
            statusCode = 200;
            return nonce;
        }
    }

    int AuthenticateChallenge(string remoteIp, string nonce, string clientNonce, string proof, out string sessionId, out int remSeconds)
    {
        sessionId = null;
        remSeconds = 0;
        lock (sync)
        {
            DateTime now = DateTime.UtcNow;
            if (IsLockedOutLocked(remoteIp, now))
                return 410;

            if (!IsHexString(nonce, 16, 64) || !IsHexString(clientNonce, 16, 64) || !IsHexString(proof, 64, 64))
            {
                RecordFailureLocked(remoteIp);
                return 403;
            }

            DateTime nonceExp;
            if (!pendingNonces.TryGetValue(nonce, out nonceExp))
            {
                RecordFailureLocked(remoteIp);
                return 403;
            }
            pendingNonces.Remove(nonce);
            if (now >= nonceExp)
            {
                RecordFailureLocked(remoteIp);
                return 403;
            }

            byte[] secretKey = Encoding.UTF8.GetBytes("diyardesk-lan-v3:" + pairingSecret);
            string expectedProof = ToLowerHex(ComputeHmac(secretKey, nonce + ":" + clientNonce));
            if (!ConstantTimeEquals(expectedProof, proof.ToLowerInvariant()))
            {
                int ipFails = RecordFailureLocked(remoteIp);
                Log.Write("[SYNC] Rejected invalid pairing proof from " + NormalizeIp(remoteIp) + " (attempt " + ipFails + "/" + MaxFailedAttempts + ")");
                return 403;
            }

            byte[] sessionKey = ComputeHmac(secretKey, "session:" + nonce + ":" + clientNonce);
            var expiredSessions = new List<string>();
            foreach (var kv in sessions)
            {
                if (now >= kv.Value.ExpiresUtc) expiredSessions.Add(kv.Key);
            }
            for (int i = 0; i < expiredSessions.Count; i++) sessions.Remove(expiredSessions[i]);

            while (sessions.Count >= MaxActiveSessions)
            {
                string oldestId = null;
                DateTime oldestExp = DateTime.MaxValue;
                foreach (var kv in sessions)
                {
                    if (kv.Value.ExpiresUtc < oldestExp)
                    {
                        oldestExp = kv.Value.ExpiresUtc;
                        oldestId = kv.Key;
                    }
                }
                if (oldestId == null) break;
                sessions.Remove(oldestId);
            }

            sessionId = RandomHex(16);
            sessions[sessionId] = new LanSession
            {
                Key = sessionKey,
                ExpiresUtc = expiresUtc
            };
            remSeconds = Math.Max(0, (int)(expiresUtc - now).TotalSeconds);
            return 200;
        }
    }

    int ValidateSignedRequest(
        string remoteIp,
        string method,
        string path,
        byte[] bodyBytes,
        string sessionId,
        string tsStr,
        string reqNonce,
        string sigHex)
    {
        string bodyHash = ComputeSha256Hex(bodyBytes);
        lock (sync)
        {
            DateTime now = DateTime.UtcNow;
            if (IsLockedOutLocked(remoteIp, now))
                return 410;

            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(tsStr) ||
                !IsHexString(reqNonce, 16, 64) || !IsHexString(sigHex, 64, 64))
            {
                RecordFailureLocked(remoteIp);
                return 403;
            }

            long ts;
            if (!long.TryParse(tsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out ts))
            {
                RecordFailureLocked(remoteIp);
                return 403;
            }
            long nowUnix = UnixNow();
            if (Math.Abs(nowUnix - ts) > MaxClockSkewSeconds)
            {
                RecordFailureLocked(remoteIp);
                return 403;
            }

            LanSession sess;
            if (!sessions.TryGetValue(sessionId, out sess) || now >= sess.ExpiresUtc)
            {
                RecordFailureLocked(remoteIp);
                return 403;
            }

            var expiredNonces = new List<string>();
            foreach (var kv in sess.SeenNonces)
            {
                if (kv.Value <= nowUnix) expiredNonces.Add(kv.Key);
            }
            for (int i = 0; i < expiredNonces.Count; i++) sess.SeenNonces.Remove(expiredNonces[i]);

            if (sess.SeenNonces.ContainsKey(reqNonce))
            {
                RecordFailureLocked(remoteIp);
                Log.Write("[SYNC] Blocked replayed LAN request nonce from " + NormalizeIp(remoteIp));
                return 403;
            }

            string canonical = method + "\n" + path + "\n" + tsStr + "\n" + reqNonce + "\n" + bodyHash;
            string expectedSig = ToLowerHex(ComputeHmac(sess.Key, canonical));
            if (!ConstantTimeEquals(expectedSig, sigHex.ToLowerInvariant()))
            {
                int ipFails = RecordFailureLocked(remoteIp);
                Log.Write("[SYNC] Blocked invalid HMAC request signature from " + NormalizeIp(remoteIp) + " (attempt " + ipFails + "/" + MaxFailedAttempts + ")");
                return 403;
            }

            while (sess.SeenNonces.Count >= MaxSeenReqNonces)
            {
                string earliestNonce = null;
                long earliestExp = long.MaxValue;
                foreach (var kv in sess.SeenNonces)
                {
                    if (kv.Value < earliestExp)
                    {
                        earliestExp = kv.Value;
                        earliestNonce = kv.Key;
                    }
                }
                if (earliestNonce == null) break;
                sess.SeenNonces.Remove(earliestNonce);
            }
            sess.SeenNonces[reqNonce] = ts + MaxClockSkewSeconds;
            return 200;
        }
    }

    void HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                var remoteEp = (client != null && client.Client != null) ? client.Client.RemoteEndPoint as IPEndPoint : null;
                string remoteIp = (remoteEp != null && remoteEp.Address != null) ? remoteEp.Address.ToString() : "unknown";
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 15000;
                using (NetworkStream ns = client.GetStream())
                using (var bs = new BufferedStream(ns, 4096))
                {
                    bool lineTooLarge, eof;
                    string reqLine = ReadBoundedAsciiLine(bs, MaxLineBytes, out lineTooLarge, out eof);
                    if (eof && string.IsNullOrEmpty(reqLine)) return;
                    if (lineTooLarge || string.IsNullOrEmpty(reqLine))
                    {
                        WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Bad Request"), null);
                        return;
                    }

                    string[] parts = reqLine.Split(' ');
                    if (parts.Length != 3 ||
                        (!string.Equals(parts[2], "HTTP/1.1", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(parts[2], "HTTP/1.0", StringComparison.OrdinalIgnoreCase)))
                    {
                        WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Bad Request"), null);
                        return;
                    }

                    string method = parts[0].ToUpperInvariant();
                    if (method != "GET" && method != "POST")
                    {
                        WriteResponse(ns, 405, "Method Not Allowed", "text/plain", Encoding.UTF8.GetBytes("Method Not Allowed"), null);
                        return;
                    }

                    string headerSession = null;
                    string headerTs = null;
                    string headerReqNonce = null;
                    string headerSig = null;
                    int contentLength = 0;
                    bool hasContentLength = false;
                    int headerCount = 0;
                    int totalHeaderBytes = 0;

                    while (true)
                    {
                        string line = ReadBoundedAsciiLine(bs, MaxLineBytes, out lineTooLarge, out eof);
                        if (lineTooLarge)
                        {
                            WriteResponse(ns, 431, "Request Header Fields Too Large", "text/plain", Encoding.UTF8.GetBytes("Header too large"), null);
                            return;
                        }
                        if (eof || string.IsNullOrEmpty(line)) break;
                        headerCount++;
                        totalHeaderBytes += line.Length + 2;
                        if (headerCount > MaxHeaders || totalHeaderBytes > MaxHeaderBytes)
                        {
                            WriteResponse(ns, 431, "Request Header Fields Too Large", "text/plain", Encoding.UTF8.GetBytes("Too many headers"), null);
                            return;
                        }
                        int idx = line.IndexOf(':');
                        if (idx <= 0) continue;
                        string hk = line.Substring(0, idx).Trim();
                        string hv = line.Substring(idx + 1).Trim();
                        if (string.Equals(hk, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                        {
                            WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Chunked encoding not supported"), null);
                            return;
                        }
                        else if (string.Equals(hk, "Content-Length", StringComparison.OrdinalIgnoreCase))
                        {
                            int parsedLen;
                            if (hasContentLength || !int.TryParse(hv, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedLen) || parsedLen < 0)
                            {
                                WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Invalid Content-Length"), null);
                                return;
                            }
                            contentLength = parsedLen;
                            hasContentLength = true;
                        }
                        else if (string.Equals(hk, "X-Diyar-Session", StringComparison.OrdinalIgnoreCase))
                            headerSession = hv;
                        else if (string.Equals(hk, "X-Diyar-Ts", StringComparison.OrdinalIgnoreCase))
                            headerTs = hv;
                        else if (string.Equals(hk, "X-Diyar-ReqNonce", StringComparison.OrdinalIgnoreCase))
                            headerReqNonce = hv;
                        else if (string.Equals(hk, "X-Diyar-Sig", StringComparison.OrdinalIgnoreCase))
                            headerSig = hv;
                    }

                    string rawTarget = parts[1];
                    if (rawTarget.IndexOf('?') >= 0)
                    {
                        WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Unexpected query string"), null);
                        return;
                    }
                    string path = rawTarget;

                    if (method == "GET" && contentLength > 0)
                    {
                        WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Unexpected GET body"), null);
                        return;
                    }

                    int maxBody = (method == "POST" && path == "/pair/auth") ? MaxAuthBodyBytes : MaxHandoffBodyBytes;
                    if (contentLength > maxBody)
                    {
                        WriteResponse(ns, 413, "Payload Too Large", "text/plain", Encoding.UTF8.GetBytes("Payload too large"), null);
                        return;
                    }

                    byte[] bodyBytes = new byte[0];
                    if (method == "POST" && contentLength > 0)
                    {
                        bodyBytes = ReadExactBytes(bs, contentLength);
                        if (bodyBytes == null)
                        {
                            WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Incomplete request body"), null);
                            return;
                        }
                    }

                    if (method == "GET" && path == "/pair/challenge")
                    {
                        int cStatus;
                        string nonce = IssueChallengeNonce(remoteIp, out cStatus);
                        if (cStatus == 410)
                        {
                            WriteResponse(ns, 410, "Gone", "text/plain", Encoding.UTF8.GetBytes("Pairing session expired"), null);
                            return;
                        }
                        byte[] respBytes = Encoding.UTF8.GetBytes(Json.Stringify(Json.Obj("v", 3, "nonce", nonce)));
                        WriteResponse(ns, 200, "OK", "application/json; charset=utf-8", respBytes, null);
                        return;
                    }

                    if (method == "POST" && path == "/pair/auth")
                    {
                        string authRaw = Encoding.UTF8.GetString(bodyBytes);
                        var authObj = Json.Parse(authRaw) as Dictionary<string, object>;
                        object nObj, cnObj, pObj;
                        string nonce = (authObj != null && authObj.TryGetValue("nonce", out nObj)) ? nObj as string : null;
                        string clientNonce = (authObj != null && authObj.TryGetValue("clientNonce", out cnObj)) ? cnObj as string : null;
                        string proof = (authObj != null && authObj.TryGetValue("proof", out pObj)) ? pObj as string : null;

                        string sessionId;
                        int remSec;
                        int authStatus = AuthenticateChallenge(remoteIp, nonce, clientNonce, proof, out sessionId, out remSec);
                        if (authStatus == 410)
                        {
                            WriteResponse(ns, 410, "Gone", "text/plain", Encoding.UTF8.GetBytes("Pairing session expired"), null);
                            return;
                        }
                        if (authStatus == 403)
                        {
                            WriteResponse(ns, 403, "Forbidden", "text/plain", Encoding.UTF8.GetBytes("Invalid pairing proof"), null);
                            return;
                        }
                        byte[] okAuth = Encoding.UTF8.GetBytes(Json.Stringify(Json.Obj(
                            "ok", true,
                            "v", 3,
                            "sessionId", sessionId,
                            "expiresIn", remSec
                        )));
                        WriteResponse(ns, 200, "OK", "application/json; charset=utf-8", okAuth, null);
                        return;
                    }

                    int sigCode = ValidateSignedRequest(remoteIp, method, path, bodyBytes, headerSession, headerTs, headerReqNonce, headerSig);
                    if (sigCode == 410)
                    {
                        WriteResponse(ns, 410, "Gone", "text/plain", Encoding.UTF8.GetBytes("Pairing session expired"), null);
                        return;
                    }
                    if (sigCode == 403)
                    {
                        WriteResponse(ns, 403, "Forbidden", "text/plain", Encoding.UTF8.GetBytes("Invalid or expired session signature"), null);
                        return;
                    }

                    if (method == "POST" && path == "/pair/handoff")
                    {
                        if (bodyBytes.Length == 0)
                        {
                            WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Empty handoff payload"), null);
                            return;
                        }
                        string rawBody = Encoding.UTF8.GetString(bodyBytes);
                        var bodyObj = Json.Parse(rawBody) as Dictionary<string, object>;
                        if (bodyObj == null)
                        {
                            WriteResponse(ns, 400, "Bad Request", "text/plain", Encoding.UTF8.GetBytes("Invalid JSON handoff payload"), null);
                            return;
                        }
                        object impObj;
                        if (bodyObj.TryGetValue("impulseState", out impObj) && impObj is Dictionary<string, object>)
                            WriteImpulseState((Dictionary<string, object>)impObj);
                        var cb = HandoffReceived;
                        if (cb != null) cb(bodyObj);
                        byte[] okBytes = Encoding.UTF8.GetBytes(Json.Stringify(Json.Obj("ok", true)));
                        WriteResponse(ns, 200, "OK", "application/json; charset=utf-8", okBytes, null);
                        return;
                    }

                    if (method == "GET" && path == "/pair/info")
                    {
                        var customs = CustomThemes.Load();
                        var customList = new List<Dictionary<string, object>>();
                        for (int i = 0; i < customs.Count; i++)
                        {
                            object idObj, nameObj, descObj;
                            if (!customs[i].TryGetValue("id", out idObj) || !(idObj is string)) continue;
                            customs[i].TryGetValue("name", out nameObj);
                            customs[i].TryGetValue("desc", out descObj);
                            customList.Add(Json.Obj(
                                "id", (string)idObj,
                                "name", nameObj as string ?? (string)idObj,
                                "desc", descObj as string ?? ""
                            ));
                        }
                        var payload = Json.Obj(
                            "app", "DiyarDesk",
                            "version", Application.ProductVersion,
                            "activeTheme", Settings.Theme,
                            "params", Settings.For(Settings.Theme),
                            "customThemes", customList,
                            "impulseState", ReadImpulseState()
                        );
                        byte[] body = Encoding.UTF8.GetBytes(Json.Stringify(payload));
                        WriteResponse(ns, 200, "OK", "application/json; charset=utf-8", body, null);
                        return;
                    }

                    if (method == "GET" && path.StartsWith("/pair/theme/", StringComparison.Ordinal) && path.EndsWith(".deskland", StringComparison.Ordinal))
                    {
                        string themeId = Uri.UnescapeDataString(path.Substring("/pair/theme/".Length, path.Length - "/pair/theme/".Length - ".deskland".Length));
                        byte[] archive = PackCustomTheme(themeId);
                        if (archive == null)
                        {
                            WriteResponse(ns, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("Theme not found"), null);
                            return;
                        }
                        WriteResponse(ns, 200, "OK", "application/zip", archive, "Content-Disposition: attachment; filename=\"" + Path.GetFileName(themeId) + ".deskland\"\r\n");
                        return;
                    }

                    WriteResponse(ns, 404, "Not Found", "text/plain", Encoding.UTF8.GetBytes("Not Found"), null);
                }
            }
            catch (Exception ex)
            {
                Log.Write("[SYNC] Client handler error: " + ex.Message);
            }
        }
    }

    static string ImpulseStatePath()
    {
        try
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(localApp)) return null;
            return Path.Combine(Path.Combine(localApp, "DesklandPreview"), "impulse-gl-state.json");
        }
        catch { return null; }
    }

    static object ReadImpulseState()
    {
        try
        {
            string p = ImpulseStatePath();
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return null;
            var fi = new FileInfo(p);
            if (fi.Length <= 0 || fi.Length > 262144) return null;
            return Json.Parse(File.ReadAllText(p, Encoding.UTF8)) as Dictionary<string, object>;
        }
        catch { return null; }
    }

    static void WriteImpulseState(Dictionary<string, object> imp)
    {
        try
        {
            if (imp == null) return;
            string p = ImpulseStatePath();
            if (string.IsNullOrEmpty(p)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, Json.Stringify(imp), new UTF8Encoding(false));
        }
        catch { }
    }

    static byte[] PackCustomTheme(string themeId)
    {
        if (string.IsNullOrEmpty(themeId) || !themeId.StartsWith("custom-", StringComparison.Ordinal)) return null;
        string safe = Path.GetFileName(themeId);
        if (safe != themeId) return null;
        string root = Path.GetFullPath(CustomThemes.Dir);
        string dir = Path.GetFullPath(Path.Combine(root, safe));
        if (!dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir))
            return null;

        using (var ms = new MemoryStream())
        {
            long total = 0;
            using (var zf = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                string prefix = dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                for (int i = 0; i < files.Length; i++)
                {
                    var fi = new FileInfo(files[i]);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    total += fi.Length;
                    if (total > CustomThemes.MaxArchiveBytes) return null;
                    string rel = fi.FullName.Substring(prefix.Length).Replace('\\', '/');
                    var entry = zf.CreateEntry(rel, CompressionLevel.Fastest);
                    using (Stream dst = entry.Open())
                    using (FileStream src = File.OpenRead(fi.FullName))
                        src.CopyTo(dst);
                }
            }
            return ms.ToArray();
        }
    }

    static void WriteResponse(NetworkStream ns, int code, string status, string contentType, byte[] body, string extraHeaders)
    {
        string hdr = "HTTP/1.1 " + code + " " + status + "\r\n"
            + "Content-Type: " + contentType + "\r\n"
            + "Content-Length: " + body.Length + "\r\n"
            + "Cache-Control: no-store\r\n"
            + "Connection: close\r\n"
            + (extraHeaders ?? "")
            + "\r\n";
        byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
        ns.Write(hdrBytes, 0, hdrBytes.Length);
        if (body.Length > 0) ns.Write(body, 0, body.Length);
        ns.Flush();
    }
}
