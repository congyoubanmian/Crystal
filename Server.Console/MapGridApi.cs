using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Server.MirDatabase;
using Server.MirEnvir;

namespace Server.ConsoleHost
{
    /// <summary>
    /// Serves a map's walkability grid for the web map editor (the counterpart of VisualMapInfo's
    /// clipping bitmap). Cells are packed 2 bits each (0 walk, 1 high wall, 2 low wall), row by row,
    /// and cached per map file until the file changes.
    /// </summary>
    internal static class MapGridApi
    {
        private sealed record Grid(int Width, int Height, string Cells, DateTime FileTime);

        private static readonly ConcurrentDictionary<string, Grid> Cache = new(StringComparer.OrdinalIgnoreCase);

        public static void Map(WebApplication app)
        {
            app.MapGet("/api/maps/{index:int}/grid", (int index) =>
            {
                MapInfo info;
                lock (DbAdminApi.DbLock) info = Envir.Edit.MapInfoList.FirstOrDefault(m => m.Index == index);
                if (info == null) return Results.NotFound();

                string file = PathHelper.Resolve(Path.Combine(Settings.MapPath, info.FileName + ".map"));
                if (!File.Exists(file)) return Results.NotFound(new { error = $"地图文件不存在：{info.FileName}.map" });

                DateTime time = File.GetLastWriteTimeUtc(file);
                if (!Cache.TryGetValue(file, out var grid) || grid.FileTime != time)
                {
                    var map = MirEnvir.Map.LoadCellsOnly(info);
                    if (map == null || map.Cells == null) return Results.Problem("读取地图文件失败");
                    grid = new Grid(map.Width, map.Height, Pack(map), time);
                    Cache[file] = grid;
                }

                return Results.Ok(new { width = grid.Width, height = grid.Height, cells = grid.Cells, fileName = info.FileName });
            });
        }

        private static string Pack(MirEnvir.Map map)
        {
            int w = map.Width, h = map.Height;
            var bytes = new byte[(w * h + 3) / 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var cell = map.Cells[x, y];
                    int v = cell == null ? 0 : (int)cell.Attribute & 3;
                    int i = y * w + x;
                    bytes[i >> 2] |= (byte)(v << ((i & 3) * 2));
                }
            }
            return Convert.ToBase64String(bytes);
        }
    }
}
