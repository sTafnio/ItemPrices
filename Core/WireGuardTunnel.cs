using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ItemPrices.Core;

/// <summary>
/// Optional WireGuard tunnel for all of the app's HTTP traffic (trade API and poe.ninja). It replaces
/// running a system VPN with split tunneling. Put a WireGuard <c>.conf</c> next to appsettings.json and
/// the app starts wireproxy.exe (windtf/wireproxy: userspace wireguard-go with a SOCKS5 front, not
/// vendored) on it, with SOCKS5 on a random loopback port and a per-run login. Both HttpClients use that
/// as their proxy. .NET's SOCKS5 client sends the host name, so DNS resolves inside the tunnel (through
/// the .conf's DNS server). Same engine setup as EZPD2 and PoeProxyDX12's tunnel module.
///
/// Fail closed: with a .conf present the app never connects directly. A missing wireproxy.exe, an
/// ambiguous or malformed .conf, or a tunnel that doesn't come up stops the app at startup. Once it is
/// running, a proxied HttpClient has no direct fallback, so if wireproxy dies requests fail, and
/// <see cref="EnsureRunningAsync"/> restarts it before the next menu action. wireproxy runs in a
/// kill-on-close Job, so it dies with the app however the app ends.
/// </summary>
public sealed class WireGuardTunnel : IDisposable
{
    public const string ExeName = "wireproxy.exe";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Readiness probe and exit-IP check in one. WireGuard only handshakes once there is traffic, and
    /// an answer through the SOCKS port proves the whole path works (login, handshake, DNS, internet).
    /// </summary>
    private const string ProbeUrl = "https://api.ipify.org";

    private readonly string _exe;
    private readonly int _port;
    private readonly string _user;
    private readonly string _password;
    private readonly string _wrapperPath;
    private readonly StreamWriter _log;
    private readonly Lock _logLock = new();
    private Process? _process;
    private nint _job;
    private bool _up;
    private bool _disposed;

    /// <summary>The user's WireGuard config.</summary>
    public string ConfigPath { get; }

    /// <summary>wireproxy's output for this app run.</summary>
    public string LogPath { get; }

    /// <summary>socks5://127.0.0.1:port with this run's login. Hand it to every HttpClient.</summary>
    public IWebProxy Proxy { get; }

    /// <summary>The address the tunnel exits from, as the probe saw it.</summary>
    public string? ExitIp { get; private set; }

    public bool IsRunning => _process is { HasExited: false };

    /// <summary>
    /// The tunnel files a folder holds. <see cref="Conf"/> and <see cref="Error"/> both null means no
    /// tunnel is wanted. An error with a .conf present means one is wanted and can't run, so the app
    /// must not connect at all.
    /// </summary>
    public sealed record Files(string? Conf, string? Exe, string? Error);

    /// <summary>
    /// Find the WireGuard config and wireproxy.exe. With no <paramref name="confSetting"/>, any
    /// <c>*.conf</c> in <paramref name="folder"/> asks for the tunnel (a malformed one is an error, not
    /// a reason to go direct). With several, the setting picks one.
    /// </summary>
    public static Files FindFiles(string folder, string? confSetting, string? exeSetting, IEnumerable<string> exeSearchDirs)
    {
        string conf;
        if (!string.IsNullOrWhiteSpace(confSetting))
        {
            conf = Path.GetFullPath(confSetting, folder);
            if (!File.Exists(conf))
                return new(null, null, $"'wireguardConfig' is set to '{confSetting}', but {conf} does not exist.");
        }
        else
        {
            var confs = Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.conf")
                    .Where(f => f.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : [];
            if (confs.Length == 0) return new(null, null, null);
            if (confs.Length > 1)
            {
                return new(null, null,
                    $"Several .conf files in {folder} ({string.Join(", ", confs.Select(Path.GetFileName))}). " +
                    "Set 'wireguardConfig' in appsettings.json to the one to use.");
            }
            conf = confs[0];
        }

        var name = Path.GetFileName(conf);
        if (!LooksLikeWireGuard(File.ReadAllText(conf)))
            return new(conf, null, $"{name} is not a WireGuard config: it needs an [Interface] with a PrivateKey and a [Peer].");

        string? exe;
        if (!string.IsNullOrWhiteSpace(exeSetting))
        {
            exe = Path.GetFullPath(exeSetting, folder);
            if (!File.Exists(exe))
                return new(conf, null, $"'wireproxyPath' is set to '{exeSetting}', but {exe} does not exist.");
        }
        else
        {
            exe = exeSearchDirs.Select(d => Path.Combine(d, ExeName)).FirstOrDefault(File.Exists);
            if (exe is null)
            {
                return new(conf, null,
                    $"Found {name}, but no {ExeName}. Put wireproxy.exe (a windtf/wireproxy release) in {folder}, " +
                    "or set 'wireproxyPath' in appsettings.json.");
            }
        }

        return new(conf, Path.GetFullPath(exe), null);
    }

    /// <summary>
    /// Start the tunnel if the config folder holds a WireGuard .conf, and wait until traffic flows
    /// through it. Returns null when there's no .conf, meaning connect directly as before.
    /// </summary>
    /// <exception cref="WireGuardTunnelException">A tunnel is wanted and can't run.</exception>
    public static async Task<WireGuardTunnel?> StartIfConfiguredAsync(PoEApiConfig config, CancellationToken ct = default)
    {
        var folder = config.ConfigDirectory ?? Directory.GetCurrentDirectory();
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('"'));

        var files = FindFiles(folder, config.WireGuardConfig, config.WireproxyPath, [folder, AppContext.BaseDirectory, .. pathDirs]);
        if (files.Error is not null) throw new WireGuardTunnelException(files.Error);
        if (files.Conf is null) return null;

        var tunnel = new WireGuardTunnel(files.Conf, files.Exe!);
        try
        {
            Console.WriteLine($"[TUNNEL] Starting wireproxy with {Path.GetFileName(files.Conf)}...");
            await tunnel.StartAsync(ct).ConfigureAwait(false);
            return tunnel;
        }
        catch
        {
            tunnel.Dispose();
            throw;
        }
    }

    private WireGuardTunnel(string conf, string exe)
    {
        ConfigPath = conf;
        _exe = exe;
        _port = FreeLoopbackPort();
        _user = RandomNumberGenerator.GetHexString(16, lowercase: true);
        _password = RandomNumberGenerator.GetHexString(32, lowercase: true);

        var dir = Path.Combine(Path.GetTempPath(), "ItemPrices");
        Directory.CreateDirectory(dir);
        _wrapperPath = Path.Combine(dir, $"wireproxy-{Environment.ProcessId}.conf");
        LogPath = Path.Combine(dir, "wireproxy.log");
        _log = new StreamWriter(new FileStream(LogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            AutoFlush = true
        };

        Proxy = new WebProxy(new Uri($"socks5://127.0.0.1:{_port}"))
        {
            Credentials = new NetworkCredential(_user, _password)
        };
    }

    /// <summary>
    /// Restart wireproxy if it died. It reuses the same port and login, so the HttpClients' proxy
    /// setting stays valid.
    /// </summary>
    public async Task EnsureRunningAsync(CancellationToken ct = default)
    {
        if (IsRunning) return;
        Console.WriteLine($"[TUNNEL] wireproxy is not running; restarting it with {Path.GetFileName(ConfigPath)}...");
        _process?.Dispose();
        _process = null;
        await StartAsync(ct).ConfigureAwait(false);
    }

    private async Task StartAsync(CancellationToken ct)
    {
        var elapsed = Stopwatch.StartNew();
        Launch();
        try
        {
            ExitIp = await WaitForTunnelAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            // The wrapper holds this run's SOCKS5 login. wireproxy read it at start.
            TryDelete(_wrapperPath);
        }
        _up = true;
        Console.WriteLine($"[TUNNEL] Up in {elapsed.Elapsed.TotalSeconds:F1}s, exit IP {ExitIp}");
    }

    private void Launch()
    {
        _up = false;
        File.WriteAllText(_wrapperPath, WrapperText(ConfigPath, _port, _user, _password));

        // Separate stdout/stderr pipes: wireproxy closes its stdout at its first garbage collection
        // and keeps logging to stderr.
        var startInfo = new ProcessStartInfo(_exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(_wrapperPath)!
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(_wrapperPath);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => WriteLog(e.Data);
        process.ErrorDataReceived += (_, e) => WriteLog(e.Data);
        process.Exited += OnExited;

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            TryDelete(_wrapperPath);
            throw new WireGuardTunnelException($"{_exe} did not start: {ex.Message}");
        }
        _process = process;

        if (_job == 0) _job = CreateKillOnCloseJob();
        if (_job == 0 || !AssignProcessToJobObject(_job, process.Handle))
            Console.WriteLine("[TUNNEL] Warning: wireproxy isn't tied to this app, so a crash here would leave it running.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    private async Task<string> WaitForTunnelAsync(CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler { Proxy = Proxy, UseProxy = true };
        using var client = new HttpClient(handler) { Timeout = ProbeTimeout };

        var elapsed = Stopwatch.StartNew();
        var lastError = "no answer yet";
        while (elapsed.Elapsed < StartTimeout)
        {
            if (_process is not { HasExited: false })
                throw Failure($"wireproxy exited during start (code {_process?.ExitCode})");

            try
            {
                var answer = (await client.GetStringAsync(ProbeUrl, ct).ConfigureAwait(false)).Trim();
                if (IPAddress.TryParse(answer, out _)) return answer;
                lastError = $"unexpected probe answer '{(answer.Length > 60 ? answer[..60] : answer)}'";
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
            {
                // Refused while wireproxy is still binding its port; a timeout while there is no handshake.
                lastError = Describe(ex);
            }

            await Task.Delay(500, ct).ConfigureAwait(false);
        }

        throw Failure($"no traffic got through within {StartTimeout.TotalSeconds:F0}s (last error: {lastError})");
    }

    private WireGuardTunnelException Failure(string what)
    {
        var text = new StringBuilder($"WireGuard tunnel failed: {what}. Nothing was sent outside the tunnel.");
        if (!HasDns(File.ReadAllText(ConfigPath)))
            text.Append($"\n{Path.GetFileName(ConfigPath)} has no 'DNS =' line in [Interface]; wireproxy resolves host names through it.");

        var tail = TailLog(8);
        if (tail.Count > 0)
        {
            text.Append($"\nLast wireproxy output ({LogPath}):");
            foreach (var line in tail) text.Append("\n  ").Append(line);
        }
        return new WireGuardTunnelException(text.ToString());
    }

    private void OnExited(object? sender, EventArgs e)
    {
        // Only a tunnel that was up dies unexpectedly; start failures report themselves.
        if (_disposed || !_up || sender is not Process process) return;
        Console.WriteLine($"\n[TUNNEL] wireproxy exited (code {process.ExitCode}). Requests fail until it restarts " +
                          $"at the next menu action. Log: {LogPath}");
    }

    private void WriteLog(string? line)
    {
        if (line is null) return;
        lock (_logLock)
        {
            if (!_disposed) _log.WriteLine(line);
        }
    }

    private List<string> TailLog(int count)
    {
        try
        {
            using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                if (lines.Count == count) lines.Dequeue();
                lines.Enqueue(line);
            }
            return [.. lines];
        }
        catch (IOException)
        {
            return [];
        }
    }

    public void Dispose()
    {
        lock (_logLock)
        {
            if (_disposed) return;
            _disposed = true;
            _log.Dispose();
        }

        try
        {
            if (_process is { HasExited: false }) _process.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
        _process?.Dispose();

        if (_job != 0)
        {
            CloseHandle(_job); // kills anything still in the job
            _job = 0;
        }
        TryDelete(_wrapperPath);
    }

    // --- Pure helpers (unit-tested) -------------------------------------------------

    internal static bool LooksLikeWireGuard(string text) =>
        HasLine(text, @"\[Interface\]") && HasLine(text, @"PrivateKey\s*=\s*\S") && HasLine(text, @"\[Peer\]");

    internal static bool HasDns(string text) => HasLine(text, @"DNS\s*=\s*\S");

    private static bool HasLine(string text, string pattern) =>
        Regex.IsMatch(text, $@"^\s*{pattern}", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>
    /// wireproxy's own config: it reads the user's .conf through WGConfig, so the private key stays in
    /// that file. The wrapper only adds the SOCKS5 listener.
    /// </summary>
    internal static string WrapperText(string confPath, int port, string user, string password) =>
        $"WGConfig = {confPath}\r\n\r\n[Socks5]\r\nBindAddress = 127.0.0.1:{port}\r\nUsername = {user}\r\nPassword = {password}\r\n";

    private static string Describe(Exception ex)
    {
        var messages = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException) messages.Add(e.Message);
        return string.Join(" -> ", messages.Distinct());
    }

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort; it lives in the temp folder.
        }
    }

    // --- Kill-on-close Job ----------------------------------------------------------

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    private static nint CreateKillOnCloseJob()
    {
        if (!OperatingSystem.IsWindows()) return 0;

        var job = CreateJobObjectW(0, null);
        if (job == 0) return 0;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info,
                (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            CloseHandle(job);
            return 0;
        }
        return job;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateJobObjectW(nint jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}

/// <summary>A tunnel is wanted (a .conf is present) but can't run; the app must not connect at all.</summary>
public sealed class WireGuardTunnelException(string message) : Exception(message);
