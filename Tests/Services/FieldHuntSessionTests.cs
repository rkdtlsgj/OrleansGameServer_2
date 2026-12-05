using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class FieldHuntSessionTests
{
    [Fact]
    public async Task ManualMode_PreservesTheAttemptAndDoesNotApplyInputsAfterStop()
    {
        var game = new Game();
        var started = await game.Command(FieldHuntAction.Start, control: new(1, 0, false, false, false));
        game.Clock.Advance(TimeSpan.FromSeconds(3));
        var idle = await game.Command(FieldHuntAction.Poll);
        Assert.False(idle.Hunt!.AutoHunt);
        Assert.Equal(0, idle.Hunt.PlayerPositionMm);
        Assert.Equal(started.Hunt!.HuntId, idle.Hunt.HuntId);
        Assert.InRange(idle.Hunt.PlayerHp, 1, started.Hunt.PlayerHp - 1);

        var automatic = await game.Command(FieldHuntAction.Poll, control: new(2, 0, false, false, true));
        Assert.True(automatic.Hunt!.AutoHunt);
        Assert.Equal(idle.Hunt.AliveMonsters, automatic.Hunt.AliveMonsters);
        game.Clock.Advance(TimeSpan.FromMilliseconds(100));
        var stopped = await game.Command(FieldHuntAction.Stop);
        Assert.Equal(9950, stopped.Hunt!.SkillCooldownRemainingMs);
        game.Clock.Advance(TimeSpan.FromSeconds(5));
        // 전투는 멈춰도 계정의 스킬 대기시간은 실제 서버 시간만큼 줄어든다.
        Assert.Equal(stopped with { Hunt = stopped.Hunt with { SkillCooldownRemainingMs = 4950 } },
            await game.Command(FieldHuntAction.Poll, control: new(3, 1, true, false, false)));
    }

    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 2, false, false)]
    [InlineData(1, 0, true, true)]
    public async Task InvalidControl_IsRejectedBeforeAnyStoreOrFormationWork(long sequence, int direction, bool jump, bool drop)
    {
        var game = new Game();
        var result = await game.Command(FieldHuntAction.Start, control: new(sequence, direction, jump, drop, false));
        Assert.Equal(ErrorCode.InvalidStageRequest, result.ErrorCode);
        Assert.Equal(0, game.FormationReads);
        Assert.Equal(0, game.SettlementCalls);
    }

    [Fact]
    public async Task ReplayedNext_DoesNotApplyOldInputToNewAttempt()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        await game.Command(FieldHuntAction.Poll);
        var next = await game.Command(FieldHuntAction.Next, control: new(10, 0, false, false, false));
        Assert.False(next.Hunt!.AutoHunt);
        var replay = await game.Command(FieldHuntAction.Next, control: new(11, 1, true, false, true));
        EqualState(next, replay);
    }

    [Fact]
    public async Task StopDuringJump_FreezesHeightAndPlatformSnapshot()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start, control: new(1, 0, true, false, false));
        game.Clock.Advance(TimeSpan.FromMilliseconds(500));
        var stopped = await game.Command(FieldHuntAction.Stop);
        Assert.Equal(FieldHuntStatus.Stopped, stopped.Hunt!.Status);
        Assert.True(stopped.Hunt.IsAirborne);
        Assert.True(stopped.Hunt.PlayerHeightMm > 0);
        Assert.Equal(3, stopped.Hunt.Platforms.Length);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(stopped, await game.Command(FieldHuntAction.Stop));
    }

    [Fact]
    public async Task Defeat_IsVisibleUntilNextAndDuplicateNextKeepsTheSameNewAttempt()
    {
        var game = new Game { Health = 1 };
        // 패배·재시작의 판 번호를 검증하므로 처음부터 수동 모드로 두고 스킬은 사용하지 않는다.
        var first = await game.Command(FieldHuntAction.Start, control: new(1, 0, false, false, false));
        Assert.Equal(Enumerable.Range(1, 10), first.Hunt!.AliveMonsters.Select(monster => monster.Slot));
        Assert.Equal((0L, (int?)null), (first.Hunt.MonsterAttackSequence, first.Hunt.LastAttackerSlot));
        Assert.Null(first.Hunt.LastMonsterHit);
        Assert.Empty(first.Hunt.LastMonsterHits);
        Assert.All(first.Hunt.AliveMonsters, monster => Assert.Equal((120L, 120L), (monster.Hp, monster.MaxHp)));
        EqualState(first, await game.Command(FieldHuntAction.Start));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Next)).ErrorCode);
        game.Clock.Advance(TimeSpan.FromSeconds(30));

        var defeated = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Defeated, defeated.Hunt!.Status);
        Assert.Empty(defeated.Hunt.AliveMonsters);
        Assert.Equal(0, defeated.Hunt.PlayerHp);
        Assert.Equal((1L, (int?)3), (defeated.Hunt.MonsterAttackSequence, defeated.Hunt.LastAttackerSlot));
        Assert.Equal(defeated, await game.Command(FieldHuntAction.Poll));

        var next = await game.Command(FieldHuntAction.Next, control: new(1, 0, false, false, false));
        Assert.Equal(FieldHuntStatus.Active, next.Hunt!.Status);
        Assert.Equal(2, next.Hunt.AttemptNumber);
        Assert.Equal(first.Hunt!.StageId, next.Hunt.StageId);
        Assert.Equal(first.Hunt.PlayerMaxHp, next.Hunt.PlayerHp);
        Assert.Equal(10, next.Hunt.RemainingFieldMonsters);
        Assert.Equal(first.Hunt.AliveMonsters, next.Hunt.AliveMonsters);
        Assert.Equal(0, next.Hunt.PlayerPositionMm);
        Assert.False(next.Hunt.BossActive);
        Assert.Equal((0L, (int?)null), (next.Hunt.MonsterAttackSequence, next.Hunt.LastAttackerSlot));
        Assert.Null(next.Hunt.LastMonsterHit);
        Assert.Empty(next.Hunt.LastMonsterHits);
        EqualState(next, await game.Command(FieldHuntAction.Next));
        EqualState(next, await game.Command(FieldHuntAction.Start));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Stop)).ErrorCode);
        Assert.Equal(1, game.FormationReads);
        Assert.Equal(0, game.SettlementCalls);
        Assert.Null(defeated.Hunt.LastClear);
    }

    [Fact]
    public async Task Cleared_AdvancesOnlyAfterTheNextFormationIsReady()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        var cleared = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Cleared, cleared.Hunt!.Status);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot(10, 10, 120) { OccurredAtMs = 9150 }, cleared.Hunt.LastMonsterHit);
        Assert.Equal(1, cleared.Hunt.HighestClearedStageId);
        Assert.Equal(new PlayerFieldHuntClear(cleared.Hunt.HuntId, 1, 1, true, 10, 10), cleared.Hunt.LastClear);
        game.StartError = ErrorCode.FormationNotSet;
        Assert.Equal(ErrorCode.FormationNotSet, (await game.Command(FieldHuntAction.Next)).ErrorCode);
        Assert.Equal(cleared, await game.Command(FieldHuntAction.Poll));

        game.StartError = ErrorCode.None;
        // 재전송 비교에는 새 판의 자동 스킬 발동을 섞지 않는다.
        var next = await game.Command(FieldHuntAction.Next, control: new(1, 0, false, false, false));
        Assert.Equal(2, next.Hunt!.StageId);
        Assert.Equal(2, next.Hunt.AttemptNumber);
        Assert.Null(next.Hunt.LastMonsterHit);
        Assert.Equal(11, next.Hunt.RemainingFieldMonsters);
        Assert.Equal(cleared.Hunt.LastClear, next.Hunt.LastClear);
        EqualState(next, await game.Command(FieldHuntAction.Next));
        Assert.Equal(cleared with { Hunt = cleared.Hunt with { Platforms = [], PlayerHeightMm = 0, MonsterAttackSequence = 0, LastAttackerSlot = null, LastMonsterHit = null, LastMonsterHits = [], RecentMonsterHits = [] } },
            await game.Command(FieldHuntAction.Poll, attempt: 1));
        Assert.Equal(cleared.Hunt.LastClear, (await game.Command(FieldHuntAction.Stop, attempt: 2)).Hunt!.LastClear);
        Assert.Equal(1, game.SettlementCalls);
        Assert.Equal(3, game.FormationReads);
    }

    [Fact]
    public async Task Stop_FreezesTheHuntAndOldCommandsCannotChangeANewHunt()
    {
        var game = new Game();
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMilliseconds(500));
        var stopped = await game.Command(FieldHuntAction.Stop);
        Assert.Equal(FieldHuntStatus.Stopped, stopped.Hunt!.Status);
        Assert.Empty(stopped.Hunt.AliveMonsters);
        Assert.InRange(stopped.Hunt.PlayerPositionMm, 1, 1000);
        Assert.Null(stopped.Hunt.TargetSlot);
        Assert.Null(stopped.Hunt.MonsterId);
        Assert.Equal(9500, stopped.Hunt.SkillCooldownRemainingMs);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        stopped = stopped with { Hunt = stopped.Hunt with { SkillCooldownRemainingMs = 0 } };
        Assert.Equal(stopped, await game.Command(FieldHuntAction.Stop));
        Assert.Equal(stopped, await game.Command(FieldHuntAction.Start));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Next)).ErrorCode);

        Guid nextId = Guid.NewGuid();
        Guid nextConnection = Guid.NewGuid();
        var replacement = await game.Command(FieldHuntAction.Start, hunt: nextId, connection: nextConnection);
        Assert.Equal(FieldHuntStatus.Active, replacement.Hunt!.Status);
        Assert.Equal(0, replacement.Hunt.PlayerPositionMm);
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Stop)).ErrorCode);
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Poll, hunt: nextId)).ErrorCode);
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Start, hunt: nextId)).ErrorCode);
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Start)).ErrorCode);
        EqualState(replacement, await game.Command(FieldHuntAction.Poll, hunt: nextId, connection: nextConnection));
    }

    [Fact]
    public async Task StopAndNewStart_KeepTheAccountSkillCooldownWithoutReplayingOldHits()
    {
        var game = new Game();
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMilliseconds(500));
        var stopped = await game.Command(FieldHuntAction.Stop);
        Assert.Equal(6, stopped.Hunt!.RecentMonsterHits.Length);
        Assert.Equal(9500, stopped.Hunt.SkillCooldownRemainingMs);

        Guid newHunt = Guid.NewGuid();
        var restarted = await game.Command(FieldHuntAction.Start, hunt: newHunt);
        Assert.Equal(FieldHuntStatus.Active, restarted.Hunt!.Status);
        Assert.Equal(newHunt, restarted.Hunt.HuntId);
        Assert.Empty(restarted.Hunt.RecentMonsterHits);
        Assert.Equal(9500, restarted.Hunt.SkillCooldownRemainingMs);

        game.Clock.Advance(TimeSpan.FromMilliseconds(500));
        var polled = await game.Command(FieldHuntAction.Poll, hunt: newHunt);
        Assert.Equal(9000, polled.Hunt!.SkillCooldownRemainingMs);
        Assert.Empty(polled.Hunt.RecentMonsterHits);
    }

    [Fact]
    public async Task StopAfterAHit_PreservesActualDamageWithoutTreatingAllHiddenMonstersAsKilled()
    {
        var game = new Game { Attack = 100 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromSeconds(1));
        var active = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Active, active.Hunt!.Status);
        var hit = Assert.IsType<PlayerHuntMonsterHitSnapshot>(active.Hunt.LastMonsterHit);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[]
        {
            new(7, 1, 95) { OccurredAtMs = 1000 }, new(8, 3, 6) { OccurredAtMs = 1000 }
        }, active.Hunt.LastMonsterHits);
        Assert.Equal(Enumerable.Range(0, 6).Select(index => new PlayerHuntMonsterHitSnapshot(index + 1, 3, 19) { OccurredAtMs = index * 100 }),
            active.Hunt.RecentMonsterHits.Take(6));
        Assert.Equal(active.Hunt.LastMonsterHits[^1], hit);
        Assert.Equal(9, active.Hunt.AliveMonsters.Length);

        var stopped = await game.Command(FieldHuntAction.Stop);
        Assert.Equal(FieldHuntStatus.Stopped, stopped.Hunt!.Status);
        Assert.Empty(stopped.Hunt.AliveMonsters);
        Assert.Equal(9, stopped.Hunt.RemainingFieldMonsters);
        Assert.Equal(hit, stopped.Hunt.LastMonsterHit);
        Assert.Same(active.Hunt.LastMonsterHits, stopped.Hunt.LastMonsterHits);
        Assert.Same(active.Hunt.RecentMonsterHits, stopped.Hunt.RecentMonsterHits);
        Assert.Equal(9000, stopped.Hunt.SkillCooldownRemainingMs);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(stopped with { Hunt = stopped.Hunt with { SkillCooldownRemainingMs = 0 } }, await game.Command(FieldHuntAction.Poll));
        Assert.Equal(0, game.SettlementCalls);
    }

    [Fact]
    public async Task InvalidCommands_DoNotLoadAFormationOrCreateAHunt()
    {
        var game = new Game();
        Assert.Equal(ErrorCode.InvalidStageRequest, (await game.Command(FieldHuntAction.Start, attempt: 2)).ErrorCode);
        Assert.Equal(ErrorCode.InvalidStageRequest, (await game.Command(FieldHuntAction.Start, hunt: Guid.Empty)).ErrorCode);
        Assert.Equal(ErrorCode.InvalidStageRequest, (await game.Command((FieldHuntAction)128)).ErrorCode);
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Poll)).ErrorCode);
        Assert.Equal(0, game.FormationReads);
    }

    [Fact]
    public async Task Stop_FirstToObserveVictoryReturnsTheReceiptAndDoesNotAdvance()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        var stopped = await game.Command(FieldHuntAction.Stop);
        Assert.Equal(FieldHuntStatus.Stopped, stopped.Hunt!.Status);
        Assert.Equal(1, stopped.Hunt.AttemptNumber);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot(10, 10, 120) { OccurredAtMs = 9150 }, stopped.Hunt.LastMonsterHit);
        Assert.Equal(new PlayerFieldHuntClear(stopped.Hunt.HuntId, 1, 1, true, 10, 10), stopped.Hunt.LastClear);
        Assert.Equal(stopped, await game.Command(FieldHuntAction.Poll));
        Assert.Equal(stopped, await game.Command(FieldHuntAction.Stop));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Next)).ErrorCode);
        Assert.Equal(1, game.SettlementCalls);
    }

    [Theory]
    [InlineData(3, 4, true)]
    [InlineData(10, 10, false)]
    public async Task StartAtSavedProgress_GrantsElifOnlyOnANewStage(int savedHighest, int stage, bool firstClear)
    {
        var game = new Game { Attack = 2000, HighestCleared = savedHighest };
        var start = await game.Command(FieldHuntAction.Start);
        Assert.Equal(stage, start.Hunt!.StageId);
        Assert.Equal(savedHighest, start.Hunt.HighestClearedStageId);
        Assert.Null(start.Hunt.LastClear);

        game.Clock.Advance(TimeSpan.FromMinutes(1));
        var next = await game.Command(FieldHuntAction.Next);
        Assert.Equal(FieldHuntStatus.Active, next.Hunt!.Status);
        Assert.Equal(2, next.Hunt.AttemptNumber);
        Assert.Equal(Math.Min(stage + 1, 10), next.Hunt.StageId);
        Assert.Equal(stage, next.Hunt.HighestClearedStageId);
        Assert.Equal(new PlayerFieldHuntClear(start.Hunt.HuntId, 1, stage, firstClear, 10L * stage, firstClear ? 10 : 0), next.Hunt.LastClear);
        Assert.Equal(1, game.SettlementCalls);
    }

    [Fact]
    public async Task FailedSettlement_LeavesAttemptAvailableForRetryWithoutStartingANewBattle()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        game.FailNextSettlement = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => game.Command(FieldHuntAction.Next));
        Assert.Equal(1, game.FormationReads);
        Assert.Equal(0, game.HighestCleared);

        var cleared = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Cleared, cleared.Hunt!.Status);
        Assert.Equal(1, cleared.Hunt.AttemptNumber);
        Assert.True(cleared.Hunt.LastClear!.IsFirstClear);
        Assert.Equal(2, (await game.Command(FieldHuntAction.Next)).Hunt!.AttemptNumber);
        Assert.Equal(2, game.SettlementCalls);
    }

    [Fact]
    public async Task NewSession_CanReadTheStoredClearWithoutStartingCombatOrPayingAgain()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        var original = await game.Command(FieldHuntAction.Poll);
        game.NewSession();
        Guid connection = Guid.NewGuid();
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Start, connection: connection)).ErrorCode);
        // 영수증에는 전투 연출 상태를 저장하지 않으므로 재접속 시 과거 타격을 재생하지 않는다.
        Assert.Equal(original with { Hunt = original.Hunt! with { Platforms = [], PlayerHeightMm = 0, MonsterAttackSequence = 0, LastAttackerSlot = null, LastMonsterHit = null, LastMonsterHits = [], RecentMonsterHits = [] } },
            await game.Command(FieldHuntAction.Poll, connection: connection));
        Assert.Equal(original.Hunt!.LastClear,
            (await game.Command(FieldHuntAction.Stop, connection: connection)).Hunt!.LastClear);
        Assert.Equal(1, game.FormationReads);
        Assert.Equal(1, game.SettlementCalls);

        var resumed = await game.Command(FieldHuntAction.Start, hunt: Guid.NewGuid(), connection: connection);
        Assert.Equal(2, resumed.Hunt!.StageId);
        Assert.Equal(1, resumed.Hunt.HighestClearedStageId);
        Assert.Null(resumed.Hunt.LastClear);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DungeonAdmission_FreezesAtEntryAndKeepsOnlyTheRewardEarnedBeforeEntry(bool clearedBeforeEntry)
    {
        var game = new Game { Attack = 2000 };
        var start = await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(clearedBeforeEntry ? TimeSpan.FromMinutes(1) : TimeSpan.FromMilliseconds(500));

        await game.EnterDungeon(() =>
        {
            Assert.Equal(clearedBeforeEntry ? 1 : 0, game.SettlementCalls);
            game.Clock.Advance(TimeSpan.FromMinutes(1));
            var run = new DungeonAdmission(Guid.NewGuid(), 1, DungeonRunStatus.InProgress, 10, 0, 10, 0);
            return Task.FromResult(new DungeonAdmissionResult(ErrorCode.None, run));
        });

        var stopped = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Stopped, stopped.Hunt!.Status);
        Assert.Equal(stopped, await game.Command(FieldHuntAction.Stop));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Next)).ErrorCode);

        if (clearedBeforeEntry)
        {
            Assert.Equal(new PlayerFieldHuntClear(start.Hunt!.HuntId, 1, 1, true, 10, 10), stopped.Hunt.LastClear);
            Assert.Equal(1, game.SettlementCalls);
        }
        else
        {
            Assert.InRange(stopped.Hunt.PlayerPositionMm, 1, 1000);
            Assert.Equal(9, stopped.Hunt.RemainingFieldMonsters);
            Assert.Null(stopped.Hunt.LastClear);
            Assert.Equal(0, game.SettlementCalls);
        }
    }

    [Fact]
    public async Task RejectedAdmissionAndReplayingAFinishedDungeonKeepTheFieldHuntRunning()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        await game.EnterDungeon(() => Task.FromResult(new DungeonAdmissionResult(ErrorCode.NotEnoughStarCandy, null)));
        var oldRun = new DungeonAdmission(Guid.NewGuid(), 1, DungeonRunStatus.Cleared, 10, 0, 10, 0);
        await game.EnterDungeon(() => Task.FromResult(new DungeonAdmissionResult(ErrorCode.None, oldRun)));

        game.Clock.Advance(TimeSpan.FromMinutes(1));
        var cleared = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Cleared, cleared.Hunt!.Status);
        Assert.True(cleared.Hunt.LastClear!.IsFirstClear);
        Assert.Equal(1, game.SettlementCalls);
    }

    [Fact]
    public async Task UnknownAdmissionOutcome_FreezesTheHuntUntilThePlayerStartsANewOne()
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        await Assert.ThrowsAsync<IOException>(() => game.EnterDungeon(() => throw new IOException("입장 결과 유실")));

        game.Clock.Advance(TimeSpan.FromMinutes(1));
        var stopped = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Stopped, stopped.Hunt!.Status);
        Assert.Equal(0, stopped.Hunt.PlayerPositionMm);
        Assert.Null(stopped.Hunt.LastClear);
        Assert.Equal(0, game.SettlementCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task YachtEntry_SettlesBeforeStoppingAndDoesNotPayAgain(bool cleared)
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(cleared ? TimeSpan.FromMinutes(1) : TimeSpan.FromMilliseconds(500));
        Assert.Equal(ErrorCode.None, await game.StopForYacht());
        var stopped = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Stopped, stopped.Hunt!.Status);
        Assert.Equal(cleared ? 1 : 0, game.SettlementCalls);
        Assert.Equal(cleared ? 1 : 0, game.HighestCleared);
        Assert.Equal(cleared ? 0 : 9500, stopped.Hunt.SkillCooldownRemainingMs);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(ErrorCode.None, await game.StopForYacht());
        Assert.Equal(stopped with { Hunt = stopped.Hunt with { SkillCooldownRemainingMs = 0 } }, await game.Command(FieldHuntAction.Poll));
        Assert.Equal(cleared ? 1 : 0, game.SettlementCalls);
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Next)).ErrorCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task YachtEntry_FailedSettlementLeavesTheHuntAvailableForRetry(bool throws)
    {
        var game = new Game { Attack = 2000 };
        await game.Command(FieldHuntAction.Start);
        game.Clock.Advance(TimeSpan.FromMinutes(1));
        game.FailNextSettlement = throws;
        game.SettlementError = throws ? ErrorCode.None : ErrorCode.StageBattleRequestConflict;
        Guid current = Guid.NewGuid();

        if (throws)
            await Assert.ThrowsAsync<InvalidOperationException>(() => game.StopForYacht(current, 2));
        else
            Assert.Equal(ErrorCode.StageBattleRequestConflict, await game.StopForYacht(current, 2));

        Assert.Equal(0, game.HighestCleared);
        game.SettlementError = ErrorCode.None;
        var retried = await game.Command(FieldHuntAction.Poll);
        Assert.Equal(FieldHuntStatus.Cleared, retried.Hunt!.Status);
        Assert.Equal(2, game.SettlementCalls);
        Assert.Equal(ErrorCode.None, await game.StopForYacht(current, 2));
        Assert.Equal(FieldHuntStatus.Stopped, (await game.Command(FieldHuntAction.Poll, connection: current)).Hunt!.Status);
        Assert.Equal(2, game.SettlementCalls);
    }

    [Fact]
    public async Task YachtEntry_NewBindingStopsOldHuntAndRejectsLateOldInput()
    {
        var game = new Game();
        await game.Command(FieldHuntAction.Start);
        Guid current = Guid.NewGuid();
        Assert.Equal(ErrorCode.None, await game.StopForYacht(current, 2));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Poll)).ErrorCode);
        Assert.Equal(FieldHuntStatus.Stopped, (await game.Command(FieldHuntAction.Poll, connection: current)).Hunt!.Status);
        Assert.Equal(ErrorCode.StageBattleRequestConflict, await game.StopForYacht());
        Assert.Equal(ErrorCode.StageBattleRequestConflict, await game.StopForYacht(Guid.NewGuid(), 2));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Start, hunt: Guid.NewGuid())).ErrorCode);
        Assert.Equal(FieldHuntStatus.Active, (await game.Command(FieldHuntAction.Start, hunt: Guid.NewGuid(), connection: current)).Hunt!.Status);
    }

    [Fact]
    public async Task YachtEntry_WithoutAHuntStillRejectsLateOldStart()
    {
        var game = new Game();
        Guid current = Guid.NewGuid();
        Assert.Equal(ErrorCode.None, await game.StopForYacht(current, 2));
        Assert.Equal(ErrorCode.StageBattleRequestConflict, (await game.Command(FieldHuntAction.Start)).ErrorCode);
        Assert.Equal(0, game.FormationReads);
        Assert.Equal(0, game.SettlementCalls);
        Assert.Equal(FieldHuntStatus.Active, (await game.Command(FieldHuntAction.Start, connection: current)).Hunt!.Status);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [InlineData(false, -1)]
    public async Task YachtEntry_RejectsInvalidConnectionBeforeTouchingTheHunt(bool empty, long version)
    {
        var game = new Game();
        Assert.Equal(ErrorCode.InvalidStageRequest, await game.StopForYacht(empty ? Guid.Empty : Guid.NewGuid(), version));
        Assert.Equal(0, game.FormationReads);
        Assert.Equal(0, game.SettlementCalls);
        Assert.Equal(FieldHuntStatus.Active, (await game.Command(FieldHuntAction.Start)).Hunt!.Status);
    }

    private static void EqualState(PlayerFieldHuntResult expected, PlayerFieldHuntResult actual)
    {
        Assert.Equal(expected.Hunt?.AliveMonsters, actual.Hunt?.AliveMonsters);
        Assert.Equal(expected with { Hunt = expected.Hunt is null ? null : expected.Hunt with { AliveMonsters = actual.Hunt!.AliveMonsters } }, actual);
    }

    private sealed class Game : IFieldHuntRewardStore
    {
        private readonly Guid _hunt = Guid.NewGuid();
        private readonly Guid _connection = Guid.NewGuid();
        private readonly Guid _account = Guid.NewGuid();
        private readonly Dictionary<(Guid, Guid, int), FieldHuntClearReceipt> _receipts = new();
        private FieldHuntSession _session = new();
        private readonly HuntSkillState _skill;

        internal FakeTimeProvider Clock { get; } = new();
        internal long Attack { get; init; } = 1;
        internal long Health { get; init; } = 10000;
        internal int FormationReads { get; private set; }
        internal ErrorCode StartError { get; set; }
        internal int HighestCleared { get; set; }
        internal int SettlementCalls { get; private set; }
        internal bool FailNextSettlement { get; set; }
        internal ErrorCode SettlementError { get; set; }

        internal Game() => _skill = new(Clock);

        internal void NewSession() => _session = new();

        internal Task<DungeonAdmissionResult> EnterDungeon(Func<Task<DungeonAdmissionResult>> enter) =>
            _session.EnterDungeonAsync(_account, this, enter);

        internal Task<ErrorCode> StopForYacht(Guid? connection = null, long bindingVersion = 1) =>
            _session.StopForYachtAsync(_account, this, connection ?? _connection, bindingVersion);

        internal Task<PlayerFieldHuntResult> Command(FieldHuntAction action, int attempt = 1, Guid? hunt = null, Guid? connection = null, HuntControlInfo? control = null) =>
            _session.HandleAsync(_account, this, connection ?? _connection, connection.HasValue ? 2 : 1, hunt ?? _hunt, attempt, action, Start, control);

        public Task<int> GetHighestClearedStageIdAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(HighestCleared);

        public Task<FieldHuntClearReceipt?> FindReceiptAsync(Guid accountId, Guid huntId, int? attemptNumber, CancellationToken cancellationToken)
            => Task.FromResult(_receipts.Values.Where(x => x.AccountId == accountId && x.HuntId == huntId &&
                (!attemptNumber.HasValue || x.AttemptNumber == attemptNumber.Value)).MaxBy(x => x.AttemptNumber));

        public Task<(ErrorCode ErrorCode, FieldHuntClearReceipt? Receipt)> SettleAsync(Guid accountId, PlayerFieldHuntSnapshot victory, CancellationToken cancellationToken)
        {
            SettlementCalls++;

            if (FailNextSettlement)
            {
                FailNextSettlement = false;
                throw new InvalidOperationException("테스트용 정산 실패");
            }

            if (SettlementError != ErrorCode.None)
                return Task.FromResult<(ErrorCode, FieldHuntClearReceipt?)>((SettlementError, null));

            Assert.Equal(FieldHuntStatus.Cleared, victory.Status);
            bool first = victory.StageId > HighestCleared;
            HighestCleared = Math.Max(victory.StageId, HighestCleared);
            var receipt = new FieldHuntClearReceipt
            {
                AccountId = accountId, HuntId = victory.HuntId, AttemptNumber = victory.AttemptNumber,
                StageId = victory.StageId, StageName = victory.StageName, PlayerHp = victory.PlayerHp,
                PlayerMaxHp = victory.PlayerMaxHp, PlayerPositionMm = victory.PlayerPositionMm, IsFirstClear = first,
                HighestClearedStageId = HighestCleared, GoldGranted = victory.StageId * 10L, ElifGranted = first ? 10 : 0
            };
            _receipts.Add((accountId, victory.HuntId, victory.AttemptNumber), receipt);
            return Task.FromResult<(ErrorCode, FieldHuntClearReceipt?)>((ErrorCode.None, receipt));
        }

        private Task<(ErrorCode ErrorCode, FieldHuntCombat? Combat)> Start(FieldHuntStage stage)
        {
            FormationReads++;
            var formation = new PlayerFormationSnapshot(1001, null, null, 0, Health, Attack, 0, 0, 0);
            var combat = StartError == ErrorCode.None ? new FieldHuntCombat(stage, formation, Clock, _skill) : null;
            return Task.FromResult((StartError, combat));
        }
    }
}
