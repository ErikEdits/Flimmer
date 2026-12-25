using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace Flimmer.Core.Cast;

public enum CastKind { Dlna, Chromecast }

/// <summary>A TV, speaker or Chromecast found on the home network.</summary>
public sealed class CastDevice
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public CastKind Kind { get; init; }
    public string Host { get; init; } = "";
    public int Port { get; init; }
    /// <summary>DLNA: absolute URLs of the AVTransport and RenderingControl control endpoints.</summary>
    public string? AvTransportUrl { get; init; }
    public string? RenderingUrl { get; init; }
    public string? Model { get; init; }
    public override string ToString() => Name;
}

/// <summary>Finds DLNA media renderers (SSDP) and Chromecasts (mDNS _googlecast._tcp).</summary>
public static class CastDiscovery
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public static async Task<List<CastDevice>> FindAsync(TimeSpan time, CancellationToken ct = default)
    {
        var dlna = FindDlnaAsync(time, ct);
        var cast = FindChromecastAsync(time, ct);
        await Task.WhenAll(dlna, cast);
        return dlna.Result.Concat(cast.Result).GroupBy(d => d.Id).Select(g => g.First())
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Extra unicast targets for tests ("host:port;host:port").</summary>
    private static IEnumerable<IPEndPoint> Extra(string env)
    {
        var v = Environment.GetEnvironmentVariable(env);
        if (string.IsNullOrWhiteSpace(v)) yield break;
        foreach (var part in v.Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (IPEndPoint.TryParse(part.Trim(), out var ep)) yield return ep;
    }

    // ------------------------------------------------------------ DLNA (SSDP M-SEARCH)

    private static async Task<List<CastDevice>> FindDlnaAsync(TimeSpan time, CancellationToken ct)
    {
        var locations = new HashSet<string>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            var msg = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\n" +
                "ST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n\r\n");
            foreach (var ep in new[] { new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900) }.Concat(Extra("FLIMMER_SSDP_EXTRA")))
            {
                try { await udp.SendAsync(msg, msg.Length, ep); } catch { }
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(time);
            while (true)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync(cts.Token); }
                catch (OperationCanceledException) { break; }
                catch (SocketException) { continue; }
                var text = Encoding.ASCII.GetString(r.Buffer);
                foreach (var line in text.Split("\r\n"))
                    if (line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
                        locations.Add(line[9..].Trim());
            }
        }
        catch (Exception ex) { Log.Warn("ssdp: " + ex.Message); }

        var found = await Task.WhenAll(locations.Select(DescribeAsync));
        return found.Where(d => d != null).Select(d => d!).ToList();
    }

    public static async Task<CastDevice?> DescribeAsync(string location)
    {
        try
        {
            var xml = XDocument.Parse(await Http.GetStringAsync(location));
            XNamespace ns = "urn:schemas-upnp-org:device-1-0";
            var dev = xml.Descendants(ns + "device").FirstOrDefault();
            if (dev == null) return null;
            string? Control(string service) => xml.Descendants(ns + "service")
                .FirstOrDefault(s => ((string?)s.Element(ns + "serviceType") ?? "").Contains(service))?.Element(ns + "controlURL")?.Value;
            var av = Control(":AVTransport:");
            if (av == null) return null;
            var baseUri = new Uri((string?)xml.Root?.Element(ns + "URLBase") is { Length: > 0 } b ? b : location);
            var rc = Control(":RenderingControl:");
            var udn = (string?)dev.Element(ns + "UDN") ?? location;
            return new CastDevice
            {
                Id = "dlna:" + udn,
                Kind = CastKind.Dlna,
                Name = (string?)dev.Element(ns + "friendlyName") ?? new Uri(location).Host,
                Model = (string?)dev.Element(ns + "modelName"),
                Host = new Uri(location).Host,
                Port = new Uri(location).Port,
                AvTransportUrl = new Uri(baseUri, av).ToString(),
                RenderingUrl = rc != null ? new Uri(baseUri, rc).ToString() : null,
            };
        }
        catch (Exception ex)
        {
            Log.Warn($"dlna description {location}: {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------ Chromecast (mDNS)

    private static async Task<List<CastDevice>> FindChromecastAsync(TimeSpan time, CancellationToken ct)
    {
        var devices = new Dictionary<string, CastDevice>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            var query = BuildQuery("_googlecast._tcp.local");
            foreach (var ep in new[] { new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353) }.Concat(Extra("FLIMMER_MDNS_EXTRA")))
            {
                try { await udp.SendAsync(query, query.Length, ep); } catch { }
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(time);
            while (true)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync(cts.Token); }
                catch (OperationCanceledException) { break; }
                catch (SocketException) { continue; }
                try { ParseResponse(r.Buffer, r.RemoteEndPoint.Address, devices); }
                catch (Exception ex) { Log.Warn("mdns parse: " + ex.Message); }
            }
        }
        catch (Exception ex) { Log.Warn("mdns: " + ex.Message); }
        return devices.Values.ToList();
    }

    private static byte[] BuildQuery(string name)
    {
        var b = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 }; // id 0, flags 0, 1 question
        foreach (var label in name.Split('.'))
        {
            b.Add((byte)label.Length);
            b.AddRange(Encoding.ASCII.GetBytes(label));
        }
        b.Add(0);
        b.AddRange(new byte[] { 0, 12, 0x80, 1 }); // type PTR, class IN with "unicast response" bit
        return b.ToArray();
    }

    private static void ParseResponse(byte[] d, IPAddress from, Dictionary<string, CastDevice> into)
    {
        int pos = 4;
        int qd = d[pos] << 8 | d[pos + 1], an = d[pos + 2] << 8 | d[pos + 3], ns = d[pos + 4] << 8 | d[pos + 5], ar = d[pos + 6] << 8 | d[pos + 7];
        pos = 12;
        for (var i = 0; i < qd; i++) { ReadName(d, ref pos); pos += 4; }
        var srv = new Dictionary<string, (string target, int port)>();
        var txt = new Dictionary<string, Dictionary<string, string>>();
        var addr = new Dictionary<string, IPAddress>();
        var instances = new List<string>();
        for (var i = 0; i < an + ns + ar; i++)
        {
            var name = ReadName(d, ref pos);
            int type = d[pos] << 8 | d[pos + 1];
            int len = d[pos + 8] << 8 | d[pos + 9];
            pos += 10;
            var start = pos;
            switch (type)
            {
                case 12: // PTR
                    var p = start;
                    var inst = ReadName(d, ref p);
                    if (name.Equals("_googlecast._tcp.local", StringComparison.OrdinalIgnoreCase)) instances.Add(inst);
                    break;
                case 33: // SRV
                    var port = d[start + 4] << 8 | d[start + 5];
                    var t = start + 6;
                    srv[name] = (ReadName(d, ref t), port);
                    break;
                case 16: // TXT
                    var kv = new Dictionary<string, string>();
                    var q = start;
                    while (q < start + len)
                    {
                        var l = d[q++];
                        var s = Encoding.UTF8.GetString(d, q, l);
                        q += l;
                        var eq = s.IndexOf('=');
                        if (eq > 0) kv[s[..eq]] = s[(eq + 1)..];
                    }
                    txt[name] = kv;
                    break;
                case 1: // A
                    if (len == 4) addr[name] = new IPAddress(d.AsSpan(start, 4));
                    break;
            }
            pos = start + len;
        }
        foreach (var inst in instances.Concat(srv.Keys).Distinct())
        {
            if (!srv.TryGetValue(inst, out var s)) continue;
            var ip = addr.TryGetValue(s.target, out var a) ? a : from;
            txt.TryGetValue(inst, out var kv);
            var id = kv != null && kv.TryGetValue("id", out var cid) ? cid : inst;
            into["cast:" + id] = new CastDevice
            {
                Id = "cast:" + id,
                Kind = CastKind.Chromecast,
                Name = kv != null && kv.TryGetValue("fn", out var fn) ? fn : inst.Split('.')[0],
                Model = kv != null && kv.TryGetValue("md", out var md) ? md : "Chromecast",
                Host = ip.ToString(),
                Port = s.port,
            };
        }
    }

    private static string ReadName(byte[] d, ref int pos)
    {
        var parts = new List<string>();
        var jumped = false;
        var p = pos;
        for (var guard = 0; guard < 64; guard++)
        {
            var len = d[p];
            if (len == 0) { p++; break; }
            if ((len & 0xC0) == 0xC0)
            {
                var target = (len & 0x3F) << 8 | d[p + 1];
                if (!jumped) pos = p + 2;
                jumped = true;
                p = target;
                continue;
            }
            parts.Add(Encoding.UTF8.GetString(d, p + 1, len));
            p += len + 1;
        }
        if (!jumped) pos = p;
        return string.Join('.', parts);
    }
}
