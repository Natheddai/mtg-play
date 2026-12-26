using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>0.8.0: a different version already running, and the program after its last window closed.</summary>
public static partial class Program
{
    private static void WindowTests()
    {
        Test("ui 0.8.0: the running game is read as version and game-in-progress; the question warns only during a game", WindowReadsOther);
        Test("ui 0.8.0: a different version running is closed only on yes; no and nobody-to-ask leave it running", WindowReplacesOther);
        Test("ui 0.8.0: no window for the limit stops the program; ticks, not a clock, so a sleeping PC counts for nothing", WindowTicks);
        Test("ui 0.8.0: a reload keeps the program running, closing the last window stops it", WindowStops);
    }

    private static void WindowReadsOther()
    {
        OtherCopy Read(string game) => OtherCopy.Read("{\"play\":\"0.5.0\",\"engine\":\"0.3.51\",\"game\":" + game + "}")!;
        var playing = Read("{\"id\":1,\"end\":null}");
        Eq(playing.Version, "0.5.0", "version");
        Assert(playing.GameInProgress, "in progress");
        Assert(!Read("null").GameInProgress && !Read("{\"id\":1,\"end\":{\"endedBy\":\"won\"}}").GameInProgress, "not in progress");
        Assert(OtherCopy.Read("{\"other\":1}") == null, "another program");
        var asked = playing.Question("0.8.0");
        Assert(asked.Contains("version 0.5.0 is still running") && asked.Contains("that game is lost") && asked.Contains("start version 0.8.0?"), asked);
        Assert(!Read("null").Question("0.8.0").Contains("game"), "no warning without a game");
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static void WindowReplacesOther()
    {
        int port = FreePort();
        string url = "http://127.0.0.1:" + port;
        // What 0.5.0 answers: its state, and Quit.
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        var old = builder.Build();
        old.MapGet("/api/state", () => Results.Text("{\"play\":\"0.5.0\",\"engine\":\"0.3.51\",\"game\":{\"end\":null}}", "application/json"));
        old.MapPost("/api/quit", (HttpContext ctx) =>
        {
            ctx.Response.OnCompleted(() => { _ = old.StopAsync(); return Task.CompletedTask; });
            return Results.Text("{\"ok\":true}", "application/json");
        });
        old.StartAsync().GetAwaiter().GetResult();
        var args = new[] { "--port", port.ToString(), "--no-browser", "--decks", DecksDir };
        var asked = new List<string>();
        int Start(bool? answer) => MtgPlay.Ui.Program.Run(args, q => { asked.Add(q); return answer; }).GetAwaiter().GetResult();
        Eq(Start(null), 1, "nobody to ask");
        Eq(Start(false), 0, "no");
        Eq(OtherCopy.At(url).GetAwaiter().GetResult()?.Version, "0.5.0", "0.5.0 still runs");
        var mine = Task.Run(() => Start(true));
        string? now = null;
        for (int i = 0; i < 300 && now != PlayVersion.Current; i++) { Thread.Sleep(100); now = OtherCopy.At(url).GetAwaiter().GetResult()?.Version; }
        Eq(now, PlayVersion.Current, "after yes this version answers at the address");
        Eq(asked.Count, 3, "asked each time");
        Assert(asked[2].Contains("that game is lost"), "warned");
        Assert(OtherCopy.Close(url).GetAwaiter().GetResult(), "quit");
        Assert(mine.Wait(TimeSpan.FromSeconds(30)) && mine.Result == 0, "this version stops on Quit");
    }

    private static void WindowTicks()
    {
        var p = new Presence();
        for (int i = 0; i < 10; i++) Assert(!p.Tick(3), "nothing counts before a first window");
        p.Opened();
        for (int i = 0; i < 10; i++) Assert(!p.Tick(3), "a window is open");
        p.Closed();
        Assert(!p.Tick(3) && !p.Tick(3), "two ticks");
        p.Opened();   // the reload
        p.Closed();
        Assert(!p.Tick(3) && !p.Tick(3), "counted from the start again");
        Assert(p.Tick(3), "third tick");
    }

    private static void WindowStops()
    {
        using var ui = new Ui(UiOpts() with { StopAfterSeconds = 3 });
        IDisposable Window()
        {
            var r = ui.Http.GetAsync("/api/presence", HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            var s = r.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
            Assert(s.Read(new byte[64]) > 0, "the stream answers");
            return r;
        }
        var stopped = ui.Server.WaitForShutdownAsync();
        var first = Window();
        Assert(!stopped.Wait(TimeSpan.FromSeconds(5)), "an open window keeps it running");
        first.Dispose();
        var second = Window();   // the reload
        Assert(!stopped.Wait(TimeSpan.FromSeconds(5)), "still running after a reload");
        second.Dispose();
        Assert(stopped.Wait(TimeSpan.FromSeconds(30)), "stopped after the last window closed");
    }
}
