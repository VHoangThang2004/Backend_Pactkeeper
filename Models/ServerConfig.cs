namespace GameInventoryApi.Models;

public class ServerConfig
{
    public string ServerIp { get; set; } = "127.0.0.1";
    // No default list: the config binder APPENDS configured items to an existing list (→ every port twice).
    // The ports come from appsettings.json or appsettings.Production.json.
    // = the ports UNLOCKED by default, until an admin locks/unlocks one (then SystemConfig.UnlockedGamePorts wins).
    public IEnumerable<int> GamePorts { get; set; } = [];
    // Every port an admin may unlock. The VPS firewall must allow this whole range. Unset → just the GamePorts list.
    public int GamePortRangeStart { get; set; }
    public int GamePortRangeEnd { get; set; }

    public IEnumerable<int> GetAllGamePorts() =>
        GamePortRangeStart > 0 && GamePortRangeEnd >= GamePortRangeStart
            ? Enumerable.Range(GamePortRangeStart, GamePortRangeEnd - GamePortRangeStart + 1)
            : GamePorts;
    public string BackendPublicUrl { get; set; } = string.Empty;
    public string UnityServerExePath { get; set; } = string.Empty;
    public string LocalPath { get; set; } = string.Empty;
    // Only the backend that hosts the game servers (the VPS) may run matchmaking + the reaper. Members' local
    // backends share the DB but must never pair queued players or touch match records → default off.
    public bool RunMatchmaking { get; set; } = false;
}