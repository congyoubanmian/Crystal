using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Server.MirDatabase;
using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Browser-based replacement for the operational part of the WinForms server window
    /// (status, online players, logs, global message, kick, reboot, clear blocked IPs).
    /// Configured in appsettings.json under "Admin" or with environment variables
    /// Admin__Enabled, Admin__Url and Admin__Token.
    /// </summary>
    internal static class AdminWeb
    {
        public static WebApplication Start(string[] args)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
                ContentRootPath = AppContext.BaseDirectory,
            });
            builder.Logging.ClearProviders();

            var admin = builder.Configuration.GetSection("Admin");
            if (!admin.GetValue("Enabled", true)) return null;

            string url = admin.GetValue("Url", "http://127.0.0.1:8090");
            string token = admin.GetValue<string>("Token");
            if (string.IsNullOrWhiteSpace(token))
            {
                token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                Console.WriteLine($"Admin token not configured; generated one for this run: {token}");
            }
            byte[] tokenBytes = Encoding.UTF8.GetBytes(token);

            builder.WebHost.UseUrls(url);
            builder.Services.AddResponseCompression();
            var app = builder.Build();
            app.UseResponseCompression();

            var webRoot = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = webRoot });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = webRoot });

            // All /api routes require "Authorization: Bearer <token>".
            app.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    string header = context.Request.Headers.Authorization.ToString();
                    byte[] given = Encoding.UTF8.GetBytes(header.StartsWith("Bearer ") ? header[7..] : string.Empty);
                    if (!CryptographicOperations.FixedTimeEquals(given, tokenBytes))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return;
                    }
                }
                await next();
            });

            MapApi(app);
            DbAdminApi.Map(app);
            FileAdminApi.Map(app);
            CharacterAdminApi.Map(app);
            MapGridApi.Map(app);

            app.StartAsync().GetAwaiter().GetResult();
            Console.WriteLine($"Web admin panel listening on {url}");
            return app;
        }

        private static void MapApi(WebApplication app)
        {
            var envir = Envir.Main;

            app.MapGet("/api/status", () =>
            {
                var mobThreads = Settings.Multithreaded && envir.MobThreads != null
                    ? envir.MobThreads.TakeWhile(t => t != null).Select(t => t.LastRunTime).ToArray()
                    : Array.Empty<long>();

                return Results.Ok(new
                {
                    running = envir.Running,
                    players = envir.Players.Count,
                    monsters = envir.MonsterCount,
                    connections = envir.Connections.Count,
                    blockedIPs = Envir.IPBlocks.Count(x => x.Value > envir.Now),
                    uptimeSeconds = envir.Stopwatch.ElapsedMilliseconds / 1000,
                    loopTotal = Envir.LastCount,
                    loopReal = Envir.LastRealCount,
                    cycleDelay = Envir.LastRunTime,
                    mobThreadDelays = mobThreads,
                    language = Settings.Language,
                });
            });

            app.MapGet("/api/players", () =>
            {
                var players = Snapshot(envir.Players);
                return Results.Ok(players.Where(p => p?.Info != null).Select(p => new
                {
                    index = p.Info.Index,
                    name = p.Info.Name,
                    level = p.Info.Level,
                    playerClass = p.Info.Class.ToString(),
                    gender = p.Info.Gender.ToString(),
                    map = MapInfo.GetMapTitleByIndex(p.Info.CurrentMapIndex),
                }));
            });

            app.MapGet("/api/logs", (long? after) => Results.Ok(LogBuffer.Since(after ?? 0)));

            app.MapPost("/api/broadcast", (BroadcastRequest req) =>
            {
                string message = req?.Message?.Trim();
                if (string.IsNullOrEmpty(message) || message.Length > 200)
                    return Results.BadRequest(new { error = "消息长度需在 1-200 个字符之间" });

                foreach (var player in Snapshot(envir.Players))
                    player.ReceiveChat(message, ChatType.Announcement);

                MessageQueue.Instance.EnqueueChat(message);
                return Results.Ok();
            });

            app.MapPost("/api/players/{index:int}/kick", (int index) =>
            {
                var player = Snapshot(envir.Players).FirstOrDefault(p => p?.Info?.Index == index);
                if (player?.Connection == null) return Results.NotFound();

                player.Connection.SendDisconnect(4);
                return Results.Ok();
            });

            app.MapPost("/api/reboot", () =>
            {
                envir.Reboot();
                return Results.Ok();
            });

            app.MapPost("/api/ipblocks/clear", () =>
            {
                Envir.IPBlocks.Clear();
                return Results.Ok();
            });
        }

        /// <summary>The game loop mutates these lists on its own thread; copy before enumerating.</summary>
        private static T[] Snapshot<T>(List<T> list)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { return list.ToArray(); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return Array.Empty<T>();
        }

        private sealed record BroadcastRequest(string Message);
    }
}
