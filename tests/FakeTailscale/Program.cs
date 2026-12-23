// A stand-in for tailscale.exe on the test machine: it answers in the shape of the real one and remembers what it was told.
var here = AppContext.BaseDirectory;
string At(string name) => Path.Combine(here, name);
var line = string.Join(' ', args);
if (line != "status --json" && line != "serve status --json") File.AppendAllText(At("calls.txt"), line + Environment.NewLine);
if (args is ["status", "--json"])
{
    var up = File.Exists(At("up")); var name = up ? File.ReadAllText(At("up")) : "";
    Console.WriteLine("""
        {"Version":"1.98.0","BackendState":"STATE","AuthURL":"",
         "Self":{"ID":"nPC","HostName":"SHORT","DNSName":"NAME","OS":"windows","UserID":77,"TailscaleIPs":["100.101.102.1","fd7a:115c:a1e0::1"],"Online":ONLINE},
         "User":{"77":{"ID":77,"LoginName":"owner@example.com","DisplayName":"Owner"}},
         "Peer":{"nodekey:aa":{"ID":"nPhone","HostName":"iPhone","OS":"iOS","UserID":77,"TailscaleIPs":["100.101.102.103","fd7a:115c:a1e0::9"],"Online":true}}}
        """
        .Replace("STATE", up ? "Running" : "NeedsLogin", StringComparison.Ordinal)
        .Replace("SHORT", name, StringComparison.Ordinal).Replace("NAME", up ? name + ".tail1234.ts.net." : "", StringComparison.Ordinal)
        .Replace("ONLINE", up ? "true" : "false", StringComparison.Ordinal));
    return 0;
}
if (args is ["serve", "status", "--json"])
{
    Console.WriteLine(File.Exists(At("serve"))
        ? """{"TCP":{"443":{"HTTPS":true}},"Web":{"NAME.tail1234.ts.net:443":{"Handlers":{"/":{"Proxy":"TARGET"}}}}}""".Replace("TARGET", File.ReadAllText(At("serve")), StringComparison.Ordinal).Replace("NAME", File.ReadAllText(At("up")), StringComparison.Ordinal)
        : "{}");
    return 0;
}
// Another PC in the network may have the name already. Tailscale then adds a number.
if (args is ["up", ..] or ["set", ..]) { var name = args.First(a => a.StartsWith("--hostname=", StringComparison.Ordinal))["--hostname=".Length..]; File.WriteAllText(At("up"), File.Exists(At("taken")) && name == "pc" ? "pc-1" : name); return 0; }
if (args is ["serve", "--bg", "--https=443", var target]) { File.WriteAllText(At("serve"), target); return 0; }
if (args is ["serve", "--https=443", "off"]) { File.Delete(At("serve")); return 0; }
Console.Error.WriteLine("unknown: " + line);
return 1;
