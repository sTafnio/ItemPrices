using ItemPrices.Core;

namespace ItemPrices.Tests;

/// <summary>
/// The tunnel turns on when a WireGuard .conf sits next to appsettings.json, and fails closed: once a
/// .conf is there, anything that keeps the tunnel from running is an error, never a direct connection.
/// </summary>
public sealed class WireGuardTunnelTests : IDisposable
{
    private const string ValidConf = """
        [Interface]
        PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        Address = 10.2.0.2/32
        DNS = 10.2.0.1

        [Peer]
        PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
        AllowedIPs = 0.0.0.0/0
        Endpoint = 192.0.2.1:51820
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("itemprices-wg-").FullName;
    private readonly string _exeDir = Directory.CreateTempSubdirectory("itemprices-wp-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        Directory.Delete(_exeDir, recursive: true);
    }

    private string Put(string dir, string name, string content = "")
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private WireGuardTunnel.Files Find(string? confSetting = null, string? exeSetting = null) =>
        WireGuardTunnel.FindFiles(_folder, confSetting, exeSetting, [_folder, _exeDir]);

    [Fact]
    public void No_conf_means_no_tunnel_and_no_error()
    {
        Put(_folder, "appsettings.json", "{}");

        var files = Find();

        Assert.Null(files.Conf);
        Assert.Null(files.Error);
    }

    [Fact]
    public void Single_conf_with_wireproxy_in_a_search_dir_is_used()
    {
        var conf = Put(_folder, "vpn.conf", ValidConf);
        var exe = Put(_exeDir, WireGuardTunnel.ExeName);

        var files = Find();

        Assert.Null(files.Error);
        Assert.Equal(conf, files.Conf);
        Assert.Equal(exe, files.Exe);
    }

    [Fact]
    public void Conf_without_wireproxy_is_an_error_not_a_direct_connection()
    {
        Put(_folder, "vpn.conf", ValidConf);

        var files = Find();

        Assert.NotNull(files.Error);
        Assert.Contains(WireGuardTunnel.ExeName, files.Error);
    }

    [Fact]
    public void Several_confs_need_the_setting_to_pick_one()
    {
        Put(_folder, "a.conf", ValidConf);
        var b = Put(_folder, "b.conf", ValidConf);
        Put(_folder, WireGuardTunnel.ExeName);

        var ambiguous = Find();
        Assert.Null(ambiguous.Conf);
        Assert.Contains("a.conf", ambiguous.Error);
        Assert.Contains("b.conf", ambiguous.Error);
        Assert.Contains("wireguardConfig", ambiguous.Error);

        var picked = Find(confSetting: "b.conf");
        Assert.Null(picked.Error);
        Assert.Equal(b, picked.Conf);
    }

    [Fact]
    public void Malformed_conf_is_an_error()
    {
        Put(_folder, "notes.conf", "just some text");
        Put(_folder, WireGuardTunnel.ExeName);

        var files = Find();

        Assert.NotNull(files.Error);
        Assert.Contains("not a WireGuard config", files.Error);
    }

    [Fact]
    public void Settings_that_point_at_missing_files_are_errors()
    {
        Put(_folder, "vpn.conf", ValidConf);

        Assert.Contains("wireguardConfig", Find(confSetting: "gone.conf").Error);
        Assert.Contains("wireproxyPath", Find(exeSetting: @"C:\nowhere\wireproxy.exe").Error);
    }

    [Fact]
    public void Wrapper_points_at_the_users_conf_and_opens_an_authenticated_loopback_socks_port()
    {
        var text = WireGuardTunnel.WrapperText(@"C:\Some Folder\vpn.conf", 50123, "user1", "pass1");

        Assert.StartsWith(@"WGConfig = C:\Some Folder\vpn.conf", text);
        Assert.Contains("[Socks5]", text);
        Assert.Contains("BindAddress = 127.0.0.1:50123", text);
        Assert.Contains("Username = user1", text);
        Assert.Contains("Password = pass1", text);
        Assert.DoesNotContain("PrivateKey", text); // the key stays in the user's file
    }

    [Fact]
    public async Task Client_connect_callback_reaches_a_loopback_only_proxy_port()
    {
        // wireproxy listens on 127.0.0.1 only. The old callback resolved "127.0.0.1" with
        // GetHostEntryAsync, which returns the machine's LAN address, so the connect was refused.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var accept = listener.AcceptTcpClientAsync();

            await using var stream = await Ipv4Connect.ConnectAsync("127.0.0.1", port, CancellationToken.None);

            using var accepted = await accept.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(accepted.Connected);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Recognizes_wireguard_configs_and_their_dns_line()
    {
        Assert.True(WireGuardTunnel.LooksLikeWireGuard(ValidConf));
        Assert.True(WireGuardTunnel.HasDns(ValidConf));

        var noDns = ValidConf.Replace("DNS = 10.2.0.1", "");
        Assert.True(WireGuardTunnel.LooksLikeWireGuard(noDns));
        Assert.False(WireGuardTunnel.HasDns(noDns));

        Assert.False(WireGuardTunnel.LooksLikeWireGuard(ValidConf.Replace("[Peer]", "")));
    }
}
