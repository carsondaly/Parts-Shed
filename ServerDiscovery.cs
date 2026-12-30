using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Microsoft.Win32;

sealed class DiscoveredServer
{
    public string Name;
    public string[] Addresses;

    public override string ToString()
    {
        return Name + "  ·  " + string.Join(", ", Addresses);
    }
}

static class ServerDiscovery
{
    public const int Port = 45893;
    public const string Request = "PARTSHED-DISCOVERY v1";
    public const string Reply = "PARTSHED-SERVER v1";

    static string ShareSettingsPath
    {
        get
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FarmPartsInventory", "server-share.txt");
        }
    }

    public static bool IsShareEnabled()
    {
        try
        {
            return !File.Exists(ShareSettingsPath) || File.ReadAllText(ShareSettingsPath).Trim() != "0";
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    public static void SetShareEnabled(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ShareSettingsPath));
            File.WriteAllText(ShareSettingsPath, enabled ? "1" : "0");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static List<DiscoveredServer> FindServers(TimeSpan timeout)
    {
        var found = new List<DiscoveredServer>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var udp = new UdpClient(AddressFamily.InterNetwork))
        {
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            byte[] request = Encoding.UTF8.GetBytes(Request);
            foreach (var target in BroadcastAddresses())
            {
                try { udp.Send(request, request.Length, new IPEndPoint(target, Port)); }
                catch (SocketException) { }
            }
            DateTime deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remaining <= 0) break;
                udp.Client.ReceiveTimeout = remaining;
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] data;
                try { data = udp.Receive(ref from); }
                catch (SocketException) { break; }
                var server = ParseReply(data);
                if (server == null) continue;
                if (seen.Add(server.Name + "|" + string.Join(",", server.Addresses)))
                {
                    found.Add(server);
                    deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(350);
                }
            }
        }
        return found;
    }

    static IEnumerable<IPAddress> BroadcastAddresses()
    {
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var info in adapter.GetIPProperties().UnicastAddresses)
                {
                    if (info.Address.AddressFamily != AddressFamily.InterNetwork || info.IPv4Mask == null) continue;
                    byte[] ip = info.Address.GetAddressBytes();
                    byte[] mask = info.IPv4Mask.GetAddressBytes();
                    byte[] broadcast = new byte[4];
                    for (int i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | ~mask[i]);
                    var address = new IPAddress(broadcast);
                    if (!targets.Contains(address)) targets.Add(address);
                }
            }
        }
        catch (NetworkInformationException) { }
        return targets;
    }

    static DiscoveredServer ParseReply(byte[] data)
    {
        if (data == null || data.Length == 0 || data.Length > 2048) return null;
        var lines = Encoding.UTF8.GetString(data).Split('\n');
        if (lines.Length < 2 || lines[0].Trim() != Reply) return null;
        string name = null;
        var addresses = new List<string>();
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith("name=", StringComparison.Ordinal))
                name = line.Substring(5).Trim();
            else if (line.StartsWith("address=", StringComparison.Ordinal))
            {
                string address = line.Substring(8).Trim();
                if (address.Length <= 255 && address.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) &&
                    !addresses.Contains(address)) addresses.Add(address);
            }
        }
        if (string.IsNullOrEmpty(name) || name.Length > 100 || addresses.Count == 0 || addresses.Count > 10) return null;
        return new DiscoveredServer { Name = name, Addresses = addresses.ToArray() };
    }

    public static string[] ShareAddresses(string server)
    {
        int port;
        if (!TryFindSqlPort((server ?? "").Trim(), out port)) return new string[0];
        var result = new List<string>();
        foreach (var ip in LocalIPv4Addresses())
        {
            string address = "tcp:" + ip + "," + port.ToString(CultureInfo.InvariantCulture);
            if (!result.Contains(address)) result.Add(address);
            if (result.Count == 6) break;
        }
        return result.ToArray();
    }

    static string[] LocalIPv4Addresses()
    {
        var result = new List<string>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var info in adapter.GetIPProperties().UnicastAddresses)
                    if (info.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(info.Address))
                        result.Add(info.Address.ToString());
            }
        }
        catch (NetworkInformationException) { }
        return result.ToArray();
    }

    static bool TryFindSqlPort(string server, out int port)
    {
        port = 0;
        if (server.Length == 0) return false;
        bool tcp = server.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase);
        string value = server;
        if (tcp) value = server.Substring(4);
        else if (server.StartsWith("lpc:", StringComparison.OrdinalIgnoreCase)) value = server.Substring(4);
        else if (server.StartsWith("np:", StringComparison.OrdinalIgnoreCase)) value = server.Substring(3);
        else if (server.StartsWith("admin:", StringComparison.OrdinalIgnoreCase)) return false;
        if (tcp)
        {
            int comma = value.LastIndexOf(',');
            if (comma > 0)
                return TryPort(value.Substring(comma + 1), out port);
            int colon = value.LastIndexOf(':');
            return colon > 0 && TryPort(value.Substring(colon + 1), out port);
        }
        string instance = "MSSQLSERVER";
        int slash = value.LastIndexOf('\\');
        if (slash >= 0 && slash < value.Length - 1)
            instance = value.Substring(slash + 1).Trim();
        else if (slash < 0 && value.Length > 0 && value != "." && value.IndexOf('.') < 0 &&
            !string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(value, "(local)", StringComparison.OrdinalIgnoreCase))
            instance = value;
        try
        {
            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                string instanceId = null;
                using (var names = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL"))
                {
                    if (names == null) return false;
                    instanceId = names.GetValue(instance) as string;
                    if (instanceId == null)
                    {
                        foreach (var name in names.GetValueNames())
                            if (string.Equals(name, instance, StringComparison.OrdinalIgnoreCase))
                            {
                                instanceId = names.GetValue(name) as string;
                                break;
                            }
                    }
                }
                if (instanceId == null) return false;
                string settings = @"SOFTWARE\Microsoft\Microsoft SQL Server\" + instanceId + @"\MSSQLServer\SuperSocketNetLib\Tcp";
                using (var tcpKey = baseKey.OpenSubKey(settings))
                {
                    if (tcpKey == null) return false;
                    object enabled = tcpKey.GetValue("Enabled");
                    bool on = enabled is int ? (int)enabled != 0 : Convert.ToString(enabled) == "1";
                    if (!on) return false;
                }
                using (var ipAll = baseKey.OpenSubKey(settings + @"\IPAll"))
                {
                    if (ipAll == null) return false;
                    string fixedPort = Convert.ToString(ipAll.GetValue("TcpPort") ?? "").Trim();
                    string dynamicPort = Convert.ToString(ipAll.GetValue("TcpDynamicPorts") ?? "").Trim();
                    return TryPort(fixedPort.Length > 0 ? fixedPort : dynamicPort, out port);
                }
            }
        }
        catch (System.Security.SecurityException) { return false; }
        catch (PlatformNotSupportedException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
        catch (ArgumentException) { return false; }
    }

    static bool TryPort(string value, out int port)
    {
        return int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
            port > 0 && port <= 65535;
    }
}

sealed class DiscoveryResponder : IDisposable
{
    readonly UdpClient listener;
    readonly string name;
    readonly string[] addresses;
    volatile bool running = true;

    public static DiscoveryResponder TryStart(string name, string[] addresses)
    {
        try { return new DiscoveryResponder(name, addresses); }
        catch (SocketException) { return null; }
    }

    DiscoveryResponder(string name, string[] addresses)
    {
        this.name = name;
        this.addresses = addresses;
        listener = new UdpClient();
        try
        {
            listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Client.Bind(new IPEndPoint(IPAddress.Any, ServerDiscovery.Port));
        }
        catch
        {
            listener.Close();
            throw;
        }
        var thread = new Thread(Loop) { IsBackground = true, Name = "Parts Shed server discovery" };
        thread.Start();
    }

    void Loop()
    {
        while (running)
        {
            try
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] data = listener.Receive(ref from);
                if (data.Length > 256) continue;
                if (Encoding.UTF8.GetString(data).Trim() != ServerDiscovery.Request) continue;
                byte[] reply = Encoding.UTF8.GetBytes(BuildReply());
                listener.Send(reply, reply.Length, from);
            }
            catch (SocketException) { if (!running) break; }
            catch (ObjectDisposedException) { break; }
        }
    }

    string BuildReply()
    {
        var text = new StringBuilder();
        text.Append(ServerDiscovery.Reply).Append('\n');
        text.Append("name=").Append(name).Append('\n');
        foreach (var address in addresses) text.Append("address=").Append(address).Append('\n');
        return text.ToString();
    }

    public void Dispose()
    {
        running = false;
        try { listener.Close(); }
        catch (Exception) { }
    }
}
