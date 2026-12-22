using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Glar;

/// <summary>
/// Hands files to a phone on the same network: a small web server on this PC's own
/// address, reachable only through a link nobody can guess, for ten minutes. Each request
/// gets its own thread and its own connection; everything streams straight from disk.
/// </summary>
internal sealed class PhoneShare
{
    public enum Phase { Starting, NoNetwork, NoFiles, TooMany, Failed, Running, Ended }

    /// <summary>Percent is of the downloads running now; Sent counts files that arrived whole.</summary>
    public readonly record struct Status(Phase Phase, bool Downloading, int Percent, int Sent, int Files, long Size);

    private sealed record Entry(string Path, string Name, string InZip, long Size);

    private sealed class Transfer
    {
        public long Done, Total;
    }

    private const int MaxConnections = 8, MaxHeader = 8192, MaxFiles = 20_000, MaxListed = 500;
    private const int HeaderTimeout = 10_000;
    // Phones ask whether to download while the answer is already on its way, so a stalled
    // download has to be allowed to wait for a person.
    private const int SendTimeout = 120_000;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static readonly object CurrentGate = new();
    private static PhoneShare? _current;

    /// <summary>The share that is on (or was last), if any.</summary>
    public static PhoneShare? Current { get { lock (CurrentGate) return _current; } }

    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections);
    private readonly HashSet<Socket> _sockets = new();
    private readonly List<Transfer> _transfers = new();
    private readonly HashSet<int> _sent = new();
    private readonly IReadOnlyList<string> _paths;
    private readonly string _token;
    private TcpListener? _listener;
    private Timer? _timer;
    private Phase _phase = Phase.Starting;
    private int _percent;
    private List<Entry> _files = new();
    private long _size;
    private string _zipName = "Glar.zip";
    private volatile string? _url;
    private int _version;

    /// <summary>What was dropped, for a heading: "a.jpg, b.jpg".</summary>
    public string Title { get; }
    /// <summary>The link for the phone, once running.</summary>
    public string? Url => _url;
    /// <summary>Goes up with every change of status.</summary>
    public int Version => Volatile.Read(ref _version);

    public Status Now
    {
        get { lock (_gate) return new(_phase, _transfers.Count > 0, _percent, _sent.Count, _files.Count, _size); }
    }

    /// <summary>Starts sharing files and folders, in place of whatever was shared before.</summary>
    public static PhoneShare Start(IReadOnlyList<string> paths, IPAddress? bind = null)
    {
        var share = new PhoneShare(paths);
        PhoneShare? old;
        lock (CurrentGate) (old, _current) = (_current, share);
        old?.Stop();
        new Thread(() => share.Run(bind)) { IsBackground = true, Name = "Phone share" }.Start();
        return share;
    }

    /// <summary>Stops the current share, if there is one.</summary>
    public static void StopCurrent() => Current?.Stop();

    private PhoneShare(IReadOnlyList<string> paths)
    {
        _paths = paths.ToArray();
        _token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Title = string.Join(", ", _paths.Take(5).Select(NameOf));
    }

    /// <summary>Stops at once, cutting off downloads.</summary>
    public void Stop() => End(cutOff: true);

    private void End(bool cutOff)
    {
        Socket[] open = [];
        _stop.Cancel();
        lock (_gate)
        {
            if (_phase is Phase.Starting or Phase.Running) _phase = Phase.Ended;
            if (cutOff) open = _sockets.ToArray();
            _timer?.Dispose();
            _timer = null;
            try { _listener?.Stop(); } catch (SocketException) { }
            _listener = null;
        }
        // Outside the lock: closing one wakes its thread, which wants the lock to sign off.
        foreach (var s in open) Abort(s);
        Changed();
    }

    private void Changed() => Interlocked.Increment(ref _version);

    private void Fail(Phase phase)
    {
        lock (_gate)
            if (_phase == Phase.Starting) _phase = phase;
        Changed();
    }

    // ------------------------------------------------------------------ getting ready

    private void Run(IPAddress? bind)
    {
        try
        {
            if (!Collect()) return;
            var address = bind ?? LanAddress();
            if (address is null) { Fail(Phase.NoNetwork); return; }

            TcpListener listener;
            lock (_gate)
            {
                if (_phase != Phase.Starting) return; // stopped meanwhile
                listener = new TcpListener(address, 0);
                listener.Start(MaxConnections);
                _listener = listener;
                _url = $"http://{listener.LocalEndpoint}/{_token}";
                _phase = Phase.Running;
                // When the time is up nothing new starts, but a download under way may finish.
                _timer = new Timer(_ => End(cutOff: false), null, Lifetime, Timeout.InfiniteTimeSpan);
            }
            Log.Write($"Phone share: {_files.Count} file(s) on");
            Changed();
            Accept(listener);
        }
        catch (Exception ex)
        {
            Log.Write($"Phone share failed: {ex.Message}");
            Fail(Phase.Failed);
        }
    }

    private void Accept(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            // Wait for a free place first, so there are never more than MaxConnections.
            try { _slots.Wait(_stop.Token); }
            catch (OperationCanceledException) { return; }

            Socket socket;
            try
            {
                socket = listener.AcceptSocket();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                _slots.Release();
                if (_stop.IsCancellationRequested) return;
                Log.Write($"Phone share: {ex.Message}");
                _stop.Token.WaitHandle.WaitOne(200);
                continue;
            }
            lock (_gate)
            {
                if (_phase == Phase.Running) _sockets.Add(socket);
                else { socket.Dispose(); return; }
            }
            new Thread(() => Serve(socket)) { IsBackground = true, Name = "Phone download" }.Start();
        }
    }

    /// <summary>Lists the files to send, with a folder's files under the folder's name.</summary>
    private bool Collect()
    {
        var files = new List<Entry>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _paths)
        {
            string root = Unique(NameOf(path), taken);
            if (File.Exists(path))
            {
                files.Add(new Entry(path, NameOf(path), root, new FileInfo(path).Length));
                continue;
            }
            var folders = new Stack<(DirectoryInfo Dir, string InZip)>();
            if (Directory.Exists(path)) folders.Push((new DirectoryInfo(path), root));
            while (folders.TryPop(out var folder))
            {
                if (_stop.IsCancellationRequested) return false;
                try
                {
                    foreach (var f in folder.Dir.EnumerateFileSystemInfos())
                    {
                        // Windows' own hidden files (desktop.ini, Thumbs.db), and links, which can go in circles.
                        const FileAttributes system = FileAttributes.Hidden | FileAttributes.System;
                        if ((f.Attributes & system) == system) continue;
                        if ((f.Attributes & FileAttributes.ReparsePoint) != 0 && f.LinkTarget is not null) continue;
                        string inZip = folder.InZip + "/" + f.Name;
                        if (f is DirectoryInfo d) folders.Push((d, inZip));
                        else if (f is FileInfo file) files.Add(new Entry(file.FullName, file.Name, inZip, file.Length));
                        if (files.Count > MaxFiles) { Fail(Phase.TooMany); return false; }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Write($"Phone share, folder left out: {ex.Message}");
                }
            }
        }
        if (files.Count == 0) { Fail(Phase.NoFiles); return false; }
        lock (_gate)
        {
            _files = files.OrderBy(f => f.InZip, StringComparer.CurrentCultureIgnoreCase).ToList();
            _size = files.Sum(f => f.Size);
            if (_paths.Count == 1) _zipName = NameOf(_paths[0]) + ".zip";
        }
        return true;
    }

    private static string NameOf(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length > 0 ? name : path.Trim('\\', '/', ':'); // a whole drive
    }

    private static string Unique(string name, HashSet<string> taken)
    {
        string result = name;
        for (int i = 2; !taken.Add(result); i++)
            result = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
        return result;
    }

    /// <summary>This PC's address on the home network: Wi-Fi first, since that is where the phone is.</summary>
    private static IPAddress? LanAddress()
    {
        IPAddress? best = null;
        int bestRank = int.MaxValue;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) continue;
            IPInterfaceProperties ip;
            try { ip = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }
            if (!ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
            var address = ip.UnicastAddresses.Select(u => u.Address).FirstOrDefault(a =>
                a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !(a.GetAddressBytes() is [169, 254, ..]));
            if (address is null) continue;

            string about = nic.Description + " " + nic.Name;
            bool Has(string s) => about.Contains(s, StringComparison.OrdinalIgnoreCase);
            int rank;
            // With a Hyper-V external switch, the real network card hides behind a virtual one
            // that carries the address. Better than nothing, after any real card.
            if (Has("Hyper-V") || Has("vEthernet")) rank = 3;
            else if (VirtualNames.Any(Has)) continue;
            else if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) rank = 0;
            else if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet) rank = 1;
            else rank = 2;
            if (rank < bestRank) (best, bestRank) = (address, rank);
        }
        return best;
    }

    private static readonly string[] VirtualNames =
        ["virtual", "vmware", "virtualbox", "vbox", "tap-", "wintun", "tunnel", "wireguard", "vpn", "tailscale", "zerotier", "docker", "wsl", "hamachi"];

    // ------------------------------------------------------------------ one connection

    private void Serve(Socket socket)
    {
        try
        {
            socket.SendTimeout = SendTimeout;
            using var stream = new NetworkStream(socket, ownsSocket: false);
            Answer(socket, stream);
            // Say goodbye properly: closing with bytes still on their way could cut off the end.
            socket.Shutdown(SocketShutdown.Send);
            Drain(socket);
        }
        catch (Exception ex)
        {
            // Mostly the phone hanging up, or Stop.
            if (!_stop.IsCancellationRequested) Log.Write($"Phone share, connection ended: {ex.Message}");
            Abort(socket);
        }
        finally
        {
            lock (_gate) _sockets.Remove(socket);
            socket.Dispose();
            _slots.Release();
        }
    }

    /// <summary>Closes with a reset, so an unfinished download can't pass for a finished one.</summary>
    private static void Abort(Socket socket)
    {
        try
        {
            socket.LingerState = new LingerOption(true, 0);
            socket.Close();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    /// <summary>Waits for the phone to close its side.</summary>
    private static void Drain(Socket socket)
    {
        var buffer = new byte[1024];
        long until = Environment.TickCount64 + HeaderTimeout;
        while (true)
        {
            int left = (int)(until - Environment.TickCount64);
            if (left <= 0) return;
            socket.ReceiveTimeout = left;
            try { if (socket.Receive(buffer) == 0) return; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut) { return; }
        }
    }

    /// <summary>Reads up to the empty line. Null if it was too long or too slow, or nothing came.</summary>
    private static string? ReadHeader(Socket socket, out bool tooLong)
    {
        tooLong = false;
        var buffer = new byte[MaxHeader];
        int n = 0;
        long until = Environment.TickCount64 + HeaderTimeout; // for the whole header, not each piece of it
        while (n < buffer.Length)
        {
            int left = (int)(until - Environment.TickCount64);
            if (left <= 0) return null;
            socket.ReceiveTimeout = left;
            int got;
            try { got = socket.Receive(buffer, n, buffer.Length - n, SocketFlags.None); }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock) { return null; }
            if (got == 0) return null;
            int from = Math.Max(0, n - 3);
            n += got;
            int end = buffer.AsSpan(from, n - from).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return Encoding.Latin1.GetString(buffer, 0, from + end);
        }
        tooLong = true;
        return null;
    }

    private void Answer(Socket socket, NetworkStream stream)
    {
        string? header = ReadHeader(socket, out bool tooLong);
        if (header is null)
        {
            if (tooLong) Refuse(stream, "431 Request Header Fields Too Large");
            return;
        }
        var lines = header.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request.Length != 3 || !request[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) { Refuse(stream, "400 Bad Request"); return; }

        bool running;
        lock (_gate) running = _phase == Phase.Running;
        if (!running || !TryRoute(request[1], out int index)) { Refuse(stream, "404 Not Found"); return; }
        bool head = request[0] == "HEAD";
        if (!head && request[0] != "GET") { Refuse(stream, "405 Method Not Allowed", "Allow: GET, HEAD\r\n"); return; }

        if (index == Page) SendPage(stream, head);
        else if (index == Zip) SendZip(stream, head, chunked: request[2] != "HTTP/1.0");
        else SendFile(stream, index, head, Field(lines, "Range"), Field(lines, "If-Range"));
    }

    private const int Page = -1, Zip = -2;

    /// <summary>Only /token, /token/zip and /token/number exist. The paths on disk never appear in a link.</summary>
    private bool TryRoute(string target, out int index)
    {
        index = Page;
        int length = 1 + _token.Length;
        if (target.Length < length || target[0] != '/') return false;
        // Compared in constant time, so the answer's timing says nothing about the token.
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(target[1..length]), Encoding.UTF8.GetBytes(_token))) return false;
        string rest = target[length..];
        if (rest.Length == 0) return true;
        if (rest == "/zip") { index = Zip; return _files.Count > 1; }
        return rest[0] == '/'
            && int.TryParse(rest.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out index)
            && index < _files.Count
            && rest[1..] == index.ToString(CultureInfo.InvariantCulture);
    }

    private static string? Field(string[] lines, string name)
    {
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon == name.Length && line.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return line[(colon + 1)..].Trim();
        }
        return null;
    }

    private const string CommonHeaders =
        "Connection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n";

    private static void WriteHeader(Stream stream, string status, string fields) =>
        stream.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{CommonHeaders}{fields}\r\n"));

    private static void Refuse(Stream stream, string status, string fields = "") =>
        WriteHeader(stream, status, fields + "Content-Length: 0\r\n");

    // ------------------------------------------------------------------ sending

    private void SendFile(NetworkStream stream, int index, bool head, string? range, string? ifRange)
    {
        var file = _files[index];
        FileStream source;
        try
        {
            source = Open(file.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Phone share: {ex.Message}");
            Refuse(stream, "404 Not Found"); // moved or deleted since
            return;
        }
        using (source)
        {
            long length = source.Length, start = 0, end = length - 1;
            string tag = $"\"{length:x}-{File.GetLastWriteTimeUtc(source.SafeFileHandle).Ticks:x}\"";
            bool part = false;
            // A resumed download of a file that has changed since starts over.
            if (!head && range is not null && (ifRange is null || ifRange == tag))
            {
                part = TryRange(range, length, out start, out end, out bool impossible);
                if (impossible) { Refuse(stream, "416 Range Not Satisfiable", $"Content-Range: bytes */{length}\r\n"); return; }
            }
            long count = end - start + 1;
            WriteHeader(stream, part ? "206 Partial Content" : "200 OK",
                $"Content-Type: {ContentType(file.Name)}\r\nContent-Length: {count}\r\n{Disposition(file.Name)}Accept-Ranges: bytes\r\nETag: {tag}\r\n"
                + (part ? $"Content-Range: bytes {start}-{end}/{length}\r\n" : ""));
            if (head) return;

            source.Position = start;
            var transfer = Begin(length, start);
            bool whole = false;
            try
            {
                var buffer = new byte[128 * 1024];
                for (long left = count; left > 0;)
                {
                    int n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                    if (n == 0) throw new EndOfStreamException("the file got shorter while it was being sent");
                    stream.Write(buffer, 0, n);
                    left -= n;
                    Progress(transfer, n);
                }
                whole = end == length - 1;
            }
            finally
            {
                Finish(transfer, whole ? [index] : []);
            }
        }
    }

    private void SendZip(NetworkStream stream, bool head, bool chunked)
    {
        // Its size isn't known until it's done, so it goes out in chunks.
        WriteHeader(stream, "200 OK", $"Content-Type: application/zip\r\n{Disposition(_zipName)}" + (chunked ? "Transfer-Encoding: chunked\r\n" : ""));
        if (head) return;
        var transfer = Begin(_size, 0);
        var done = new List<int>();
        bool whole = false;
        try
        {
            var output = new ChunkStream(stream, chunked);
            var buffer = new byte[128 * 1024];
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                for (int i = 0; i < _files.Count; i++)
                {
                    var file = _files[i];
                    FileStream source;
                    try
                    {
                        source = Open(file.Path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.Write($"Phone share, left out of the zip: {ex.Message}");
                        continue;
                    }
                    using (source)
                    {
                        // Photos and videos are compressed already; anything more would only be slower.
                        var entry = zip.CreateEntry(file.InZip, CompressionLevel.Fastest);
                        var time = File.GetLastWriteTime(source.SafeFileHandle);
                        if (time.Year is >= 1980 and < 2107) entry.LastWriteTime = time;
                        using var target = entry.Open();
                        int n;
                        while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            target.Write(buffer, 0, n);
                            Progress(transfer, n);
                        }
                    }
                    done.Add(i);
                }
            }
            output.Complete();
            whole = true;
        }
        finally
        {
            Finish(transfer, whole ? done : []);
        }
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

    private Transfer Begin(long total, long done)
    {
        var t = new Transfer { Total = total, Done = done };
        lock (_gate)
        {
            _transfers.Add(t);
            Recount();
        }
        Changed();
        return t;
    }

    private void Progress(Transfer t, int bytes)
    {
        lock (_gate)
        {
            t.Done += bytes;
            int before = _percent;
            Recount();
            if (_percent == before) return;
        }
        Changed();
    }

    private void Finish(Transfer t, IEnumerable<int> sent)
    {
        lock (_gate)
        {
            _transfers.Remove(t);
            _sent.UnionWith(sent);
            Recount();
        }
        Changed();
    }

    private void Recount()
    {
        long done = 0, total = 0;
        foreach (var t in _transfers) { done += t.Done; total += t.Total; }
        _percent = total <= 0 ? 0 : (int)Math.Clamp(done * 100.0 / total, 0, 100);
    }

    /// <summary>
    /// One "bytes=" range. False to send the whole file (no range, several, or nonsense);
    /// impossible when it starts after the end.
    /// </summary>
    private static bool TryRange(string value, long length, out long start, out long end, out bool impossible)
    {
        start = 0;
        end = length - 1;
        impossible = false;
        if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
        var ends = value[6..].Split('-');
        if (ends.Length != 2) return false;
        static bool Number(string s, out long n) => long.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n);
        if (ends[0].Trim().Length == 0)
        {
            // The last so many bytes.
            if (!Number(ends[1], out long tail)) return false;
            impossible = tail == 0 || length == 0;
            start = Math.Max(0, length - tail);
            return !impossible;
        }
        if (!Number(ends[0], out long first)) return false;
        long last = length - 1;
        if (ends[1].Trim().Length > 0 && (!Number(ends[1], out last) || last < first)) return false;
        impossible = first >= length;
        if (impossible) return false;
        start = first;
        end = Math.Min(last, length - 1);
        return true;
    }

    /// <summary>The name to save under: plain ASCII for old browsers, the real one (RFC 5987) for the rest.</summary>
    private static string Disposition(string name)
    {
        var plain = new StringBuilder();
        foreach (char c in name) plain.Append(c is < ' ' or > '~' or '"' or '\\' or '%' ? '_' : c);
        return $"Content-Disposition: attachment; filename=\"{plain}\"; filename*=UTF-8''{Uri.EscapeDataString(name)}\r\n";
    }

    private static string ContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".heic" => "image/heic",
        ".avif" => "image/avif",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        ".svg" => "image/svg+xml",
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".avi" => "video/x-msvideo",
        ".mp3" => "audio/mpeg",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".flac" => "audio/flac",
        ".ogg" or ".opus" => "audio/ogg",
        ".pdf" => "application/pdf",
        ".txt" or ".log" or ".md" => "text/plain",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".zip" => "application/zip",
        ".epub" => "application/epub+zip",
        ".apk" => "application/vnd.android.package-archive",
        ".doc" => "application/msword",
        ".xls" => "application/vnd.ms-excel",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    // ------------------------------------------------------------------ the page

    private void SendPage(NetworkStream stream, bool head)
    {
        var body = Encoding.UTF8.GetBytes(Html());
        WriteHeader(stream, "200 OK", "Content-Type: text/html; charset=utf-8\r\n"
            + "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'\r\n"
            + $"Content-Length: {body.Length}\r\n");
        if (!head) stream.Write(body);
    }

    private const string Css = """
        *{box-sizing:border-box}
        body{margin:0;background:#0e1015;color:#f1f3f7;font:16px/1.45 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif}
        main{max-width:560px;margin:0 auto;padding:36px 20px calc(36px + env(safe-area-inset-bottom))}
        h1{font-size:22px;line-height:1.3;margin:0 0 4px;overflow-wrap:anywhere}
        p{margin:0;color:#99a1b0;font-size:14px}
        a{display:block;text-align:center;text-decoration:none;color:#fff;background:#2f6fed;font-weight:600;border-radius:14px}
        a:active{opacity:.7}
        .big{margin:28px 0;padding:17px}
        ul{list-style:none;margin:0;padding:0}
        li{display:flex;align-items:center;gap:14px;padding:13px 0;border-top:1px solid #232733}
        li div{flex:1;min-width:0;overflow-wrap:anywhere}
        li a{padding:10px 15px;font-size:14px;background:#262b38}
        """;

    private string Html()
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        bool one = _files.Count == 1;
        string title = one ? _files[0].Name : L.T("phone.files", _files.Count);
        var sb = new StringBuilder();
        sb.Append($"<!DOCTYPE html><html lang=\"{L.Current}\"><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1,viewport-fit=cover\"><meta name=\"color-scheme\" content=\"dark\">")
          .Append($"<title>{E(title)}</title><style>{Css}</style></head><body><main>")
          .Append($"<h1>{E(title)}</h1><p>{E(FormatSize(_size))}</p>")
          .Append($"<a class=\"big\" href=\"/{_token}/{(one ? "0" : "zip")}\">{E(L.T(one ? "phone.download" : "phone.download.all"))}</a>");
        if (!one)
        {
            sb.Append("<ul>");
            for (int i = 0; i < Math.Min(_files.Count, MaxListed); i++)
            {
                var f = _files[i];
                int slash = f.InZip.LastIndexOf('/');
                string about = FormatSize(f.Size) + (slash > 0 ? " · " + f.InZip[..slash] : "");
                sb.Append($"<li><div>{E(f.Name)}<p>{E(about)}</p></div><a href=\"/{_token}/{i}\">{E(L.T("phone.download"))}</a></li>");
            }
            sb.Append("</ul>");
            if (_files.Count > MaxListed) sb.Append($"<p>{E(L.T("phone.more", _files.Count - MaxListed))}</p>");
        }
        return sb.Append("</main></body></html>").ToString();
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1000 => string.Format(L.Culture, "{0} B", bytes),
        < 1_000_000 => string.Format(L.Culture, "{0:0} KB", bytes / 1e3),
        < 1_000_000_000 => string.Format(L.Culture, "{0:0.#} MB", bytes / 1e6),
        _ => string.Format(L.Culture, "{0:0.##} GB", bytes / 1e9),
    };

    /// <summary>Gathers small writes and sends them as HTTP chunks (or plain, for HTTP/1.0).</summary>
    private sealed class ChunkStream(Stream inner, bool chunked) : Stream
    {
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _n;
        private bool _broken;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                int n = Math.Min(data.Length, _buffer.Length - _n);
                data[..n].CopyTo(_buffer.AsSpan(_n));
                _n += n;
                data = data[n..];
                if (_n == _buffer.Length) Send();
            }
        }

        private void Send()
        {
            // The zip writer still tries to finish after an error; there is no point.
            if (_broken) throw new IOException("the phone hung up");
            if (_n == 0) return;
            _broken = true;
            if (chunked) inner.Write(Encoding.ASCII.GetBytes($"{_n:x}\r\n"));
            inner.Write(_buffer, 0, _n);
            if (chunked) inner.Write("\r\n"u8);
            _n = 0;
            _broken = false;
        }

        /// <summary>Sends what is left and the mark that this was all of it.</summary>
        public void Complete()
        {
            Send();
            if (chunked) inner.Write("0\r\n\r\n"u8);
        }

        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
