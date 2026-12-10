using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Server.MirDatabase;
using Server.MirEnvir;
using Server.MirNetwork;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Public web host for the browser game client (separate from the admin panel, which stays local).
    ///
    /// /ws          WebSocket gateway: each socket is bridged to a TCP connection to the game port, carrying
    ///              the unchanged Crystal protocol. The player's real IP is registered with
    ///              <see cref="ProxiedConnections"/> so MaxIP and IP blocks work per player.
    /// /protocol    packet id tables generated from the shared enums, so the JS client never hard-codes ids.
    /// /maps/{file} walkability grid of a map file (the desktop client ships the same .map files).
    /// /            static files of the web client (wwwroot-game).
    ///
    /// Configured under "Game" in appsettings.json: Enabled, Url, TrustForwardedHeaders.
    /// </summary>
    internal static class GameWeb
    {
        private const int MaxMessageBytes = 64 * 1024;
        private static readonly ConcurrentDictionary<string, (int W, int H, string Cells, DateTime Time, string Path)> GridCache = new(StringComparer.OrdinalIgnoreCase);

        public static WebApplication Start(string[] args)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();

            var game = builder.Configuration.GetSection("Game");
            if (!game.GetValue("Enabled", true)) return null;
            string url = game.GetValue("Url", "http://127.0.0.1:8091");
            bool trustForwarded = game.GetValue("TrustForwardedHeaders", false);

            builder.WebHost.UseUrls(url);
            builder.Services.AddResponseCompression();
            if (trustForwarded)
            {
                // Only behind your own reverse proxy (nginx/caddy) on the same machine.
                builder.Services.Configure<ForwardedHeadersOptions>(o =>
                {
                    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                    o.KnownProxies.Add(IPAddress.Loopback);
                    o.KnownProxies.Add(IPAddress.IPv6Loopback);
                });
            }

            var app = builder.Build();
            if (trustForwarded) app.UseForwardedHeaders();
            app.UseResponseCompression();
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

            var webRoot = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "wwwroot-game"));
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = webRoot });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = webRoot });

            app.MapGet("/protocol", () => Results.Ok(new
            {
                client = Enum.GetValues<ClientPacketIds>().ToDictionary(v => v.ToString(), v => (int)v),
                server = Enum.GetValues<ServerPacketIds>().ToDictionary(v => v.ToString(), v => (int)v),
            }));

            app.MapGet("/maps/{file}", (string file) => MapGrid(file));

            app.Map("/ws", async context =>
            {
                if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                string realIp = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";
                await Bridge(socket, realIp, context.RequestAborted);
            });

            app.StartAsync().GetAwaiter().GetResult();
            Console.WriteLine($"Web game client listening on {url}");
            return app;
        }

        private static IResult MapGrid(string file)
        {
            if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Contains(".."))
                return Results.BadRequest();

            if (GridCache.TryGetValue(file, out var cached) && File.Exists(cached.Path) && File.GetLastWriteTimeUtc(cached.Path) == cached.Time)
                return Results.Ok(new { width = cached.W, height = cached.H, cells = cached.Cells });

            // Only maps that exist in the database, looked up by file name.
            var info = Envir.Main.RunOnGameThread(() => Envir.Main.MapInfoList.FirstOrDefault(m => string.Equals(m.FileName, file, StringComparison.OrdinalIgnoreCase)));
            if (info == null) return Results.NotFound();

            string path = PathHelper.Resolve(Path.Combine(Settings.MapPath, info.FileName + ".map"));
            if (!File.Exists(path)) return Results.NotFound();
            DateTime time = File.GetLastWriteTimeUtc(path);

            {
                var map = Map.LoadCellsOnly(info);
                if (map?.Cells == null) return Results.Problem();
                var bytes = new byte[(map.Width * map.Height + 3) / 4];
                for (int y = 0; y < map.Height; y++)
                    for (int x = 0; x < map.Width; x++)
                    {
                        int v = map.Cells[x, y] == null ? 0 : (int)map.Cells[x, y].Attribute & 3;
                        int i = y * map.Width + x;
                        bytes[i >> 2] |= (byte)(v << ((i & 3) * 2));
                    }
                var g = (map.Width, map.Height, Convert.ToBase64String(bytes), time, path);
                GridCache[file] = g;
                return Results.Ok(new { width = g.Item1, height = g.Item2, cells = g.Item3 });
            }
        }

        /// <summary>Copies bytes both ways between the WebSocket and a TCP connection to the game port.</summary>
        private static async Task Bridge(WebSocket socket, string realIp, CancellationToken aborted)
        {
            var target = IPAddress.TryParse(Settings.IPAddress, out var ip) && !ip.Equals(IPAddress.Any) ? ip : IPAddress.Loopback;
            using var tcp = new TcpClient(new IPEndPoint(target.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, 0)) { NoDelay = true };
            EndPoint local = tcp.Client.LocalEndPoint;
            ProxiedConnections.Register(local, realIp);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            try
            {
                await tcp.ConnectAsync(target, Settings.Port, cts.Token);
                var stream = tcp.GetStream();

                var toGame = Task.Run(async () =>
                {
                    var buffer = new byte[MaxMessageBytes];
                    while (!cts.IsCancellationRequested)
                    {
                        var r = await socket.ReceiveAsync(buffer, cts.Token);
                        if (r.MessageType == WebSocketMessageType.Close) break;
                        if (r.MessageType != WebSocketMessageType.Binary) continue;
                        await stream.WriteAsync(buffer.AsMemory(0, r.Count), cts.Token);
                    }
                }, cts.Token);

                var toClient = Task.Run(async () =>
                {
                    var buffer = new byte[MaxMessageBytes];
                    while (!cts.IsCancellationRequested)
                    {
                        int n = await stream.ReadAsync(buffer, cts.Token);
                        if (n == 0) break;
                        await socket.SendAsync(buffer.AsMemory(0, n), WebSocketMessageType.Binary, true, cts.Token);
                    }
                }, cts.Token);

                await Task.WhenAny(toGame, toClient);
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or SocketException)
            {
                // Either side went away.
            }
            finally
            {
                cts.Cancel();
                ProxiedConnections.Unregister(local);
                if (socket.State == WebSocketState.Open)
                {
                    try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
                    catch (Exception ex) when (ex is WebSocketException or IOException) { }
                }
            }
        }
    }
}
