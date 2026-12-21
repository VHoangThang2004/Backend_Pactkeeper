using System.Collections.Concurrent;

namespace GameInventoryApi.Services;

public class UserPresenceTracker : IUserPresenceTracker
{
    private readonly ConcurrentDictionary<string, HashSet<string>> _onlineUsers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _inMatchUsers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, System.Action> _abortHandlers = new(StringComparer.OrdinalIgnoreCase);

    public void RegisterAbortHandler(string connectionId, System.Action abortAction)
    {
        if (!string.IsNullOrWhiteSpace(connectionId))
        {
            _abortHandlers[connectionId] = abortAction;
        }
    }

    public bool AddConnection(string playerId, string connectionId)
    {
        lock (_onlineUsers)
        {
            if (!_onlineUsers.TryGetValue(playerId, out var connections))
            {
                connections = new HashSet<string>();
                _onlineUsers[playerId] = connections;
            }

            bool wasOffline = connections.Count == 0;
            connections.Add(connectionId);
            return wasOffline;
        }
    }

    public bool RemoveConnection(string playerId, string connectionId)
    {
        _abortHandlers.TryRemove(connectionId, out _);
        lock (_onlineUsers)
        {
            if (_onlineUsers.TryGetValue(playerId, out var connections))
            {
                connections.Remove(connectionId);
                if (connections.Count == 0)
                {
                    _onlineUsers.TryRemove(playerId, out _);
                    _inMatchUsers.TryRemove(playerId, out _);
                    return true;
                }
            }
            return false;
        }
    }

    public bool IsOnline(string playerId) => _onlineUsers.ContainsKey(playerId);

    public void SetInMatch(string playerId, bool inMatch)
    {
        if (inMatch)
            _inMatchUsers[playerId] = true;
        else
            _inMatchUsers.TryRemove(playerId, out _);
    }

    public bool IsInMatch(string playerId) => _inMatchUsers.ContainsKey(playerId);

    public string GetStatus(string playerId)
    {
        if (!IsOnline(playerId)) return "offline";
        if (IsInMatch(playerId)) return "in_match";
        return "idle";
    }

    public IReadOnlyDictionary<string, string> GetAllOnlineStatuses()
    {
        lock (_onlineUsers)
        {
            var snapshot = new Dictionary<string, string>(_onlineUsers.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _onlineUsers)
            {
                if (kvp.Value.Count > 0)
                {
                    snapshot[kvp.Key] = IsInMatch(kvp.Key) ? "in_match" : "idle";
                }
            }
            return snapshot;
        }
    }

    public int ForceDisconnectPlayer(string playerId)
    {
        List<string> connectionIds = [];
        lock (_onlineUsers)
        {
            if (_onlineUsers.TryRemove(playerId, out var connections))
            {
                connectionIds.AddRange(connections);
            }
            _inMatchUsers.TryRemove(playerId, out _);
        }

        int aborted = 0;
        foreach (var connId in connectionIds)
        {
            if (_abortHandlers.TryRemove(connId, out var abort))
            {
                try
                {
                    abort();
                    aborted++;
                }
                catch
                {
                    // Ignore already-closed connection
                }
            }
        }
        return aborted;
    }

    public int ForceDisconnectAllPlayers()
    {
        List<string> allPlayerIds;
        lock (_onlineUsers)
        {
            allPlayerIds = _onlineUsers.Keys.ToList();
        }

        int totalAborted = 0;
        foreach (var playerId in allPlayerIds)
        {
            totalAborted += ForceDisconnectPlayer(playerId);
        }
        return totalAborted;
    }
}
