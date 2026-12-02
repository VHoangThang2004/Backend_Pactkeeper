using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson.Serialization.Serializers;

namespace GameInventoryApi.Models;

[BsonSerializer(typeof(FlexibleGachaResultItemSerializer))]
public class GachaResultItem
{
    public Reward Reward { get; set; } = new();
    public int RewardTier { get; set; }
    public bool IsDuplicate { get; set; }
    public int CompensationGems { get; set; }
}

/// <summary>
/// Deserializes both current GachaResultItem documents ({ Reward: {...}, RewardTier, IsDuplicate, CompensationGems })
/// and legacy GachaResult.ItemsWon documents that stored flat Reward objects ({ Type, DefinitionId, ClassId, Amount }).
/// </summary>
public sealed class FlexibleGachaResultItemSerializer : SerializerBase<GachaResultItem>
{
    public override GachaResultItem Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        var bsonType = context.Reader.GetCurrentBsonType();
        if (bsonType == BsonType.Null)
        {
            context.Reader.ReadNull();
            return new GachaResultItem();
        }

        var doc = BsonDocumentSerializer.Instance.Deserialize(context);
        if (doc.TryGetValue("Reward", out var rewardVal) && rewardVal.IsBsonDocument)
        {
            var reward = BsonSerializer.Deserialize<Reward>(rewardVal.AsBsonDocument);
            int tier = doc.TryGetValue("RewardTier", out var tierVal) && tierVal.IsNumeric ? tierVal.ToInt32() : 0;
            bool isDup = doc.TryGetValue("IsDuplicate", out var dupVal) && dupVal.IsBoolean && dupVal.AsBoolean;
            int comp = doc.TryGetValue("CompensationGems", out var compVal) && compVal.IsNumeric ? compVal.ToInt32() : 0;

            return new GachaResultItem
            {
                Reward = reward,
                RewardTier = tier,
                IsDuplicate = isDup,
                CompensationGems = comp
            };
        }

        // Legacy flat Reward document: { Type, DefinitionId, ClassId, Amount }
        var legacyReward = BsonSerializer.Deserialize<Reward>(doc);
        return new GachaResultItem
        {
            Reward = legacyReward,
            RewardTier = 0,
            IsDuplicate = false,
            CompensationGems = 0
        };
    }

    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, GachaResultItem value)
    {
        value ??= new GachaResultItem();
        context.Writer.WriteStartDocument();

        context.Writer.WriteName("Reward");
        BsonSerializer.Serialize(context.Writer, value.Reward ?? new Reward());

        context.Writer.WriteName("RewardTier");
        context.Writer.WriteInt32(value.RewardTier);

        context.Writer.WriteName("IsDuplicate");
        context.Writer.WriteBoolean(value.IsDuplicate);

        context.Writer.WriteName("CompensationGems");
        context.Writer.WriteInt32(value.CompensationGems);

        context.Writer.WriteEndDocument();
    }
}

[BsonIgnoreExtraElements]
public class GachaResult
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    public string PlayerId { get; set; } = string.Empty;
    public string BannerId { get; set; } = string.Empty;
    public string BannerName { get; set; } = string.Empty;
    public PullType PullType { get; set; } = PullType.Single;
    public int GemsSpent { get; set; }
    public List<GachaResultItem> ItemsWon { get; set; } = new();
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
