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

    [Fact] // UTCID05 [N] -> New player initializes Chapter 0 Scene 0
    public async Task UTCID05_GetCurrent_NewPlayer_InitializesChapter0Scene0()
    {
        var chapters = new InMemoryMongoRepository<ChapterConfig>([
            new ChapterConfig { ChapterId = 0, Scenes = [new SceneConfig { SceneId = 0, Type = SceneType.Cutscene }] }
        ]);
        var progress = new InMemoryMongoRepository<StoryProgress>();
        var profiles = new Mock<IPlayerProfileService>();
        var service = new StoryProgressService(progress, new ChapterConfigService(chapters), new Mock<IActionService>().Object, profiles.Object);

        var current = await service.GetCurrentAsync("new_p1");

        Assert.Equal(0, current.ChapterId);
        Assert.Equal(0, current.SceneId);
        Assert.False(current.IsCompleted);
        Assert.False(current.IsChapterCompleted);
    }

    [Fact] // UTCID06 [N] -> TC-237: Completing Chapter 0 completes onboarding & advances to Chapter 1 Scene 1
    public async Task UTCID06_CompleteAndAdvance_FinalSceneOfChapter0_CompletesOnboardingAndOpensChapter1()
    {
        var ch0 = new ChapterConfig
        {
            ChapterId = 0,
            Scenes =
            [
                new SceneConfig { SceneId = 13, Type = SceneType.Dialogue, AutoAdvance = true },
                new SceneConfig { SceneId = 15, Type = SceneType.Dialogue, AutoAdvance = true }
            ]
        };
        var ch1 = new ChapterConfig
        {
            ChapterId = 1,
            Scenes = Enumerable.Range(1, 5).Select(i => new SceneConfig { SceneId = i, Type = SceneType.Battle, AutoAdvance = true }).ToList()
        };
        var chapters = new InMemoryMongoRepository<ChapterConfig>([ch0, ch1]);
        var progress = new InMemoryMongoRepository<StoryProgress>([new StoryProgress { PlayerId = "p1", ChapterId = 0, SceneId = 15 }]);
        var profile = new PlayerProfile { Id = "prof1", PlayerId = "p1", OnboardingStage = "NeedUnitConfig" };
        var profiles = new Mock<IPlayerProfileService>();
        profiles.Setup(p => p.GetByFilterAsync(It.IsAny<System.Linq.Expressions.Expression<Func<PlayerProfile, bool>>>()))
            .ReturnsAsync(profile);
        var actions = new Mock<IActionService>();
        var service = new StoryProgressService(progress, new ChapterConfigService(chapters), actions.Object, profiles.Object);

        var result = await service.CompleteAndAdvanceAsync("p1", ch0.Scenes[1]);

        Assert.True(result.Advanced);
        Assert.Equal(1, result.Progress.ChapterId);
        Assert.Equal(1, result.Progress.SceneId);
        Assert.Equal("Completed", profile.OnboardingStage);
        profiles.Verify(p => p.UpdateAsync("prof1", profile), Times.Once());
    }

    [Fact] // UTCID07 [A] -> Selecting locked future chapter or locked future scene in Chapter 1 is rejected
    public async Task UTCID07_PrepareSelectedScene_LockedChapterOrScene_ReturnsError()
    {
        var ch0 = new ChapterConfig { ChapterId = 0, Scenes = [new SceneConfig { SceneId = 1, Type = SceneType.Battle }] };
        var ch1 = new ChapterConfig
        {
            ChapterId = 1,
            Scenes = Enumerable.Range(1, 5).Select(i => new SceneConfig { SceneId = i, Type = SceneType.Battle }).ToList()
        };
        var chapters = new InMemoryMongoRepository<ChapterConfig>([ch0, ch1]);
        var progress = new InMemoryMongoRepository<StoryProgress>([new StoryProgress { PlayerId = "p1", ChapterId = 1, SceneId = 2, IsCompleted = false }]);
        var service = new StoryProgressService(progress, new ChapterConfigService(chapters), new Mock<IActionService>().Object, new Mock<IPlayerProfileService>().Object);

        var lockedScene = await service.PrepareSelectedSceneAsync("p1", 1, 5);
        var unknownChapter = await service.PrepareSelectedSceneAsync("p1", 9, 1);

        Assert.Null(lockedScene.Progress);
        Assert.Contains("not unlocked", lockedScene.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(unknownChapter.Progress);
        Assert.Contains("not found", unknownChapter.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // UTCID08 [B] -> Replaying an earlier completed chapter or earlier scene leaves current progress unchanged
    public async Task UTCID08_PrepareSelectedScene_ReplayEarlierScene_PreservesCurrentProgress()
    {
        var ch0 = new ChapterConfig { ChapterId = 0, Scenes = [new SceneConfig { SceneId = 1, Type = SceneType.Battle }] };
        var ch1 = new ChapterConfig
        {
            ChapterId = 1,
            Scenes = Enumerable.Range(1, 5).Select(i => new SceneConfig { SceneId = i, Type = SceneType.Battle }).ToList()
        };
        var chapters = new InMemoryMongoRepository<ChapterConfig>([ch0, ch1]);
        var progress = new InMemoryMongoRepository<StoryProgress>([new StoryProgress { PlayerId = "p1", ChapterId = 1, SceneId = 4, IsCompleted = false }]);
        var service = new StoryProgressService(progress, new ChapterConfigService(chapters), new Mock<IActionService>().Object, new Mock<IPlayerProfileService>().Object);

        var replayCh0 = await service.PrepareSelectedSceneAsync("p1", 0, 1);
        var replayEarlierCh1 = await service.PrepareSelectedSceneAsync("p1", 1, 2);

        Assert.Null(replayCh0.Error);
        Assert.Null(replayEarlierCh1.Error);
        var stored = await service.GetCurrentAsync("p1");
        Assert.Equal(1, stored.ChapterId);
        Assert.Equal(4, stored.SceneId);
    }
}
