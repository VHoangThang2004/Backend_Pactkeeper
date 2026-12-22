using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using GameInventoryApi.Repositories;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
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

            var before = System.Text.Json.JsonSerializer.Deserialize<T>(
                System.Text.Json.JsonSerializer.Serialize(matched));

            var serializer = BsonSerializer.SerializerRegistry.GetSerializer<T>();
            var rendered = update.Render(new RenderArgs<T>(serializer, BsonSerializer.SerializerRegistry));
            if (rendered.IsBsonDocument)
            {
                ApplyUpdateDocument(matched, rendered.AsBsonDocument);
            }

            return Task.FromResult<T?>(before ?? matched);
        }
    }

    private static PropertyInfo? FindPropertyByBsonName(string bsonFieldName)
    {
        foreach (var prop in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var attr = prop.GetCustomAttribute<BsonElementAttribute>();
            if (attr != null && string.Equals(attr.ElementName, bsonFieldName, StringComparison.OrdinalIgnoreCase))
                return prop;
            if (string.Equals(prop.Name, bsonFieldName, StringComparison.OrdinalIgnoreCase))
                return prop;
        }
        return null;
    }

    private static void ApplyUpdateDocument(T target, BsonDocument updateDoc)
    {
        if (updateDoc.TryGetValue("$inc", out var incVal) && incVal.IsBsonDocument)
        {
            foreach (var element in incVal.AsBsonDocument)
            {
                var prop = FindPropertyByBsonName(element.Name);
                if (prop == null || !prop.CanWrite) continue;

                if (prop.PropertyType == typeof(int))
                {
                    var current = (int)(prop.GetValue(target) ?? 0);
                    prop.SetValue(target, current + element.Value.ToInt32());
                }
                else if (prop.PropertyType == typeof(long))
                {
                    var current = (long)(prop.GetValue(target) ?? 0L);
                    prop.SetValue(target, current + element.Value.ToInt64());
                }
                else if (prop.PropertyType == typeof(double))
                {
                    var current = (double)(prop.GetValue(target) ?? 0d);
                    prop.SetValue(target, current + element.Value.ToDouble());
                }
            }
        }

        if (updateDoc.TryGetValue("$set", out var setVal) && setVal.IsBsonDocument)
        {
            foreach (var element in setVal.AsBsonDocument)
            {
                var prop = FindPropertyByBsonName(element.Name);
                if (prop == null || !prop.CanWrite) continue;

                var converted = BsonTypeMapper.MapToDotNetValue(element.Value);
                if (converted == null || prop.PropertyType.IsInstanceOfType(converted))
                {
                    prop.SetValue(target, converted);
                }
            }
        }

        if (updateDoc.TryGetValue("$addToSet", out var addVal) && addVal.IsBsonDocument)
        {
            foreach (var element in addVal.AsBsonDocument)
            {
                var prop = FindPropertyByBsonName(element.Name);
                if (prop == null) continue;

                if (prop.GetValue(target) is IList list)
                {
                    var itemValue = BsonTypeMapper.MapToDotNetValue(element.Value);
                    if (itemValue != null && !list.Contains(itemValue))
                    {
                        list.Add(itemValue);
                    }
                }
            }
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
