using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests.Unit;

public class FN31_StoryProgressServiceTests
{
    // The gems follow the gacha step (first Dialogue scene), not a fixed scene number.
    [Theory]
    [InlineData(4, 4, true)]
    [InlineData(13, 13, true)]
    [InlineData(13, 4, false)]
    [InlineData(4, 5, false)]
    public async Task StarterGems_AreGranted_OnlyAtTheGachaStep(int gachaSceneId, int playerSceneId, bool granted)
    {
        var scenes = new List<SceneConfig> { new() { SceneId = 0, Type = SceneType.Cutscene } };
        for (int i = 1; i < gachaSceneId; i++)
            scenes.Add(new SceneConfig { SceneId = i, Type = SceneType.Battle });
        for (int i = gachaSceneId; i < gachaSceneId + 3; i++)
            scenes.Add(new SceneConfig { SceneId = i, Type = SceneType.Dialogue });

        var chapters = new InMemoryMongoRepository<ChapterConfig>([new ChapterConfig { ChapterId = 0, Scenes = scenes }]);
        var progress = new InMemoryMongoRepository<StoryProgress>([new StoryProgress { PlayerId = "p1", ChapterId = 0, SceneId = playerSceneId }]);
        var profiles = new Mock<IPlayerProfileService>();
        var service = new StoryProgressService(progress, new ChapterConfigService(chapters), new Mock<IActionService>().Object, profiles.Object);

        await service.GetCurrentAsync("p1");

        profiles.Verify(p => p.TryGrantTutorialGachaGemsOnceAsync("p1", 1600), granted ? Times.Once() : Times.Never());
    }
}
