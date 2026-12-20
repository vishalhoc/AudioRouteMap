using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using AudioRouteMap.Services;

namespace AudioRouteMap;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 1 && e.Args[0] == "--dump")
        {
            try
            {
                string outPath = Path.GetFullPath(e.Args.Length >= 2 ? e.Args[1] : "snapshot.json");
                string? dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var coordinator = new AudioSnapshotCoordinator();
                var snap = coordinator.CollectFullSnapshot();
                string json = JsonSerializer.Serialize(snap, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
                });
                File.WriteAllText(outPath, json);
            }
            catch (Exception ex)
            {
                File.WriteAllText("dump_error.txt", ex.ToString());
                Shutdown(1);
                return;
            }
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
    }
}
