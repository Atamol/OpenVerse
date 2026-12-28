using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using OpenVerse.Common;

namespace OpenVerse.Command;

public class Machine
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };

    public virtual bool Root => Environment.IsPrivilegedProcess;
    public virtual string Settings => "/etc/default/openverse";
    public virtual string Data => "/var/lib/openverse";
    // how long to wait for a running server to answer, and for one that was just started
    public virtual TimeSpan Glance => TimeSpan.FromSeconds(10);
    public virtual TimeSpan Patience => TimeSpan.FromMinutes(1);

    public virtual void Say(string line) => Console.WriteLine(line);
    public virtual void Complain(string line) => Console.Error.WriteLine(line);

    public virtual bool? Ask(string question)
    {
        if (Console.IsInputRedirected) return null;
        Console.Write(question + " [y/N] ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    }

    public virtual int Run(string program, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(program, args))!;
        p.WaitForExit();
        return p.ExitCode;
    }

    public virtual string Read(string program, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardOutput = true })!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return text.Trim();
    }

    public virtual async Task<ServerStatus?> Server(int port)
    {
        try { return await Http.GetFromJsonAsync<ServerStatus>($"http://127.0.0.1:{port}/openverse/status"); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    public virtual bool Free(int port)
    {
        try
        {
            using var probe = new TcpListener(Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any, port);
            if (Socket.OSSupportsIPv6) probe.Server.DualMode = true;
            probe.Start();
            return true;
        }
        catch (SocketException) { return false; }
    }

    public virtual Task<Update?> Newer(string file) => Releases.Find(file);
    public virtual Task<bool> Download(Update update, string to, IProgress<int> progress) => Releases.Download(update, to, progress);
}
