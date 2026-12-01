using OrleansGameServer.Common;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Services;

// 전투 한 판에 사용할 플레이어 또는 적의 능력치다.
internal sealed record Battle(
    AttackType AttackType,
    long MaxHp,
    long PhysicalAttack,
    long MagicAttack,
    long PhysicalDefense,
    long MagicDefense)
{
    internal static Battle FromFormation(PlayerFormationSnapshot formation)
    {
        ArgumentNullException.ThrowIfNull(formation);
        CharacterDefinition main = CharacterCatalog.Find(formation.MainCharacterId) ?? throw new InvalidDataException("메인 캐릭터 정의가 없습니다.");
        return new(main.AttackType, formation.MaxHp, formation.PhysicalAttack, formation.MagicAttack, formation.PhysicalDefense, formation.MagicDefense);
    }

    internal static Battle FromMonster(MonsterDefinition monster)
        => new(monster.AttackType, monster.MaxHp, monster.PhysicalAttack, monster.MagicAttack, monster.PhysicalDefense, monster.MagicDefense);
}


internal sealed record BattleResult(BattleOutcome Outcome, int Rounds, long PlayerHp, long EnemyHp);

internal static class BattleSimulator
{
    private const int MaxRounds = 100;

    // 매 호출마다 최대 체력에서 시작해 한 판의 결과를 계산한다.
    internal static BattleResult Simulate(Battle player, Battle enemy)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(enemy);
        ValidateFighter(player, nameof(player));
        ValidateFighter(enemy, nameof(enemy));

        long playerHp = player.MaxHp;
        long enemyHp = enemy.MaxHp;
        long playerDamage = CalculateDamage(player, enemy);
        long enemyDamage = CalculateDamage(enemy, player);

        for (int round = 1; round <= MaxRounds; round++)
        {
            enemyHp = Math.Max(0L, enemyHp - playerDamage);

            // 처치된 적은 반격하지 않는다.
            if (enemyHp == 0)
            {
                return new BattleResult(BattleOutcome.Victory, round, playerHp, enemyHp);
            }

            playerHp = Math.Max(0L, playerHp - enemyDamage);

            if (playerHp == 0)
            {
                return new BattleResult(BattleOutcome.Defeat, round, playerHp, enemyHp);
            }
        }

        return new BattleResult(BattleOutcome.RoundLimit, MaxRounds, playerHp, enemyHp);
    }

    // 공격 유형에 맞는 공격력과 상대 방어력을 선택한다.
    internal static long CalculateDamage(Battle attacker, Battle defender)
    {
        bool isPhysical = attacker.AttackType == AttackType.Physical;
        long attack = isPhysical ? attacker.PhysicalAttack : attacker.MagicAttack;
        long defense = isPhysical ? defender.PhysicalDefense : defender.MagicDefense;

        return BattleRules.CalculateDamage(attack, defense);
    }

    // 사용하지 않는 공격력과 방어력도 포함해 입력 전체를 확인한다.
    internal static void ValidateFighter(Battle fighter, string parameterName)
    {
        if (fighter.AttackType is not (AttackType.Physical or AttackType.Magic))
        {
            throw new ArgumentOutOfRangeException(parameterName, "지원하지 않는 공격 유형입니다.");
        }

        if (fighter.MaxHp <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "최대 체력은 1 이상이어야 합니다.");
        }

        if (fighter.PhysicalAttack < 0 || fighter.MagicAttack < 0 ||
            fighter.PhysicalDefense < 0 || fighter.MagicDefense < 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "공격력과 방어력은 음수일 수 없습니다.");
        }
    }
}

    internal sealed record BattleAttemptResult(ErrorCode ErrorCode, BattleResult? Battle);

    public sealed class BattleService
    {
        private readonly CharacterService _characterService;

        public BattleService(CharacterService characterService)
        {
            ArgumentNullException.ThrowIfNull(characterService);
            _characterService = characterService;
        }

        // 저장된 현재 편성으로 전투를 계산한다. 재화나 편성을 변경하지 않는다.
        internal async Task<BattleAttemptResult> SimulateAsync(Guid accountId, int monsterId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (monsterId <= 0)
                return new BattleAttemptResult(ErrorCode.InvalidBattleRequest, null);

            MonsterDefinition? monster = MonsterCatalog.Find(monsterId);

            if (monster is null)
                return new BattleAttemptResult(ErrorCode.MonsterNotFound, null);

            PlayerFormationResult result = await _characterService.GetFormationAsync(accountId, cancellationToken);

            if (result.ErrorCode != ErrorCode.None)
                return new BattleAttemptResult(result.ErrorCode, null);

            PlayerFormationSnapshot formation = result.Formation ?? throw new InvalidDataException("성공한 편성 조회에 정보가 없습니다.");
            cancellationToken.ThrowIfCancellationRequested();

            return new BattleAttemptResult(ErrorCode.None, SimulateFormation(formation, monster));
        }

        // 호출자가 선택한 스테이지에서 인증된 계정의 편성을 한 번 읽고 사냥을 시작한다.
        internal async Task<(ErrorCode ErrorCode, FieldHuntCombat? Combat)> StartFieldHuntAsync(
            Guid accountId, FieldHuntStage stage, TimeProvider timeProvider, CancellationToken cancellationToken, HuntSkillState? skillState = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(stage);
            ArgumentNullException.ThrowIfNull(timeProvider);
            PlayerFormationResult result = await _characterService.GetFormationAsync(accountId, cancellationToken);

            if (result.ErrorCode != ErrorCode.None)
                return (result.ErrorCode, null);

            cancellationToken.ThrowIfCancellationRequested();
            PlayerFormationSnapshot formation = result.Formation ?? throw new InvalidDataException("성공한 편성 조회에 정보가 없습니다.");
            return (ErrorCode.None, new FieldHuntCombat(stage, formation, timeProvider, skillState));
        }

        // 편성의 최종 능력치와 몬스터 정의를 전투 입력으로 바꾼다.
        internal static BattleResult SimulateFormation(PlayerFormationSnapshot formation, MonsterDefinition monster)
        {
            ArgumentNullException.ThrowIfNull(formation);
            ArgumentNullException.ThrowIfNull(monster);

            return BattleSimulator.Simulate(Battle.FromFormation(formation), Battle.FromMonster(monster));
        }
    }
