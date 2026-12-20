using System.Linq.Expressions;
using System.Reflection;
using GameInventoryApi.Repositories;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GameInventoryApi.Tests.Infrastructure;

/// <summary>
/// Thread-safe in-memory implementation of <see cref="IMongoRepository{T}"/> used by
/// Integration and System tests so HTTP requests run against real Controllers and Services
/// without touching any live MongoDB database.
/// </summary>
public class InMemoryMongoRepository<T> : IMongoRepository<T> where T : class
{
    private readonly List<T> _items = [];
    private readonly object _lock = new();
    private static readonly PropertyInfo? IdProperty = typeof(T).GetProperty("Id");

    public InMemoryMongoRepository(IEnumerable<T>? seed = null)
    {
        if (seed != null)
        {
            foreach (var item in seed)
            {
                EnsureId(item);
                _items.Add(item);
            }
        }
    }

    private static string GetId(T entity)
        => IdProperty?.GetValue(entity)?.ToString() ?? string.Empty;

    private static void EnsureId(T entity)
    {
        if (IdProperty == null || !IdProperty.CanWrite || IdProperty.PropertyType != typeof(string))
            return;

        var current = IdProperty.GetValue(entity)?.ToString();
        if (string.IsNullOrWhiteSpace(current))
        {
            IdProperty.SetValue(entity, ObjectId.GenerateNewId().ToString());
        }
    }

    public Task<List<T>> GetAllAsync()
    {
        lock (_lock)
        {
            return Task.FromResult(_items.ToList());
        }
    }

    public Task<T?> GetByIdAsync(string id)
    {
        lock (_lock)
        {
            return Task.FromResult(_items.FirstOrDefault(x => GetId(x) == id));
        }
    }

    public Task<T?> GetByFilterAsync(Expression<Func<T, bool>> filter)
    {
        var predicate = filter.Compile();
        lock (_lock)
        {
            return Task.FromResult(_items.FirstOrDefault(predicate));
        }
    }

    public Task CreateAsync(T entity)
    {
        lock (_lock)
        {
            EnsureId(entity);
            _items.Add(entity);
            return Task.CompletedTask;
        }
    }

    public Task UpdateAsync(string id, T entity)
    {
        lock (_lock)
        {
            var idx = _items.FindIndex(x => GetId(x) == id);
            if (idx >= 0)
            {
                _items[idx] = entity;
            }
            else
            {
                EnsureId(entity);
                _items.Add(entity);
            }
            return Task.CompletedTask;
        }
    }

    public Task DeleteAsync(string id)
    {
        lock (_lock)
        {
            _items.RemoveAll(x => GetId(x) == id);
            return Task.CompletedTask;
        }
    }

    public Task<T?> FindOneAndUpdateAsync(Expression<Func<T, bool>> filter, UpdateDefinition<T> update)
    {
        var predicate = filter.Compile();
        lock (_lock)
        {
            var matched = _items.FirstOrDefault(predicate);
            if (matched == null) return Task.FromResult<T?>(null);

            // User session updates use Mongo's atomic $inc(TokenVersion). Mirror that
            // operation here so the in-memory integration setup follows production behavior.
            var tokenVersion = typeof(T).GetProperty("TokenVersion");
            if (tokenVersion?.PropertyType == typeof(int) && tokenVersion.CanWrite)
            {
                var before = System.Text.Json.JsonSerializer.Deserialize<T>(
                    System.Text.Json.JsonSerializer.Serialize(matched));
                var current = (int)(tokenVersion.GetValue(matched) ?? 0);
                tokenVersion.SetValue(matched, current + 1);
                return Task.FromResult<T?>(before);
            }

            return Task.FromResult<T?>(matched);
        }
    }

    public Task<List<T>> GetAllByFilterAsync(Expression<Func<T, bool>> filter)
    {
        var predicate = filter.Compile();
        lock (_lock)
        {
            return Task.FromResult(_items.Where(predicate).ToList());
        }
    }

    public Task<List<T>> GetTopAsync(
        Expression<Func<T, bool>> filter,
        Expression<Func<T, object>> sortByDescending,
        int limit)
    {
        var predicate = filter.Compile();
        var selector = sortByDescending.Compile();
        lock (_lock)
        {
            var result = _items
                .Where(predicate)
                .OrderByDescending(selector)
                .Take(limit)
                .ToList();
            return Task.FromResult(result);
        }
    }
}
