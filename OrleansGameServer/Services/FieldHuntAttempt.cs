using OrleansGameServer.Data;

namespace OrleansGameServer.Services;

// 같은 몬스터 종류라도 한 판에 동시에 등장한 각 개체는 별도 슬롯으로 구분한다.
internal sealed class FieldHuntAttempt
{
    private readonly HashSet<int> _aliveFieldSlots;

    internal FieldHuntStage Stage { get; }
    internal int RemainingFieldMonsters => _aliveFieldSlots.Count;
    internal bool IsCleared { get; private set; }
    internal bool IsFailed { get; private set; }
    internal bool BossActive => !IsCleared && !IsFailed && RemainingFieldMonsters == 0 && Stage.BossMonsterId.HasValue;

    internal FieldHuntAttempt(FieldHuntStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        if (stage.Id <= 0 || stage.FieldMonsterCount is < 10 or > 20)
            throw new ArgumentOutOfRangeException(nameof(stage), "스테이지 번호와 일반 몬스터 수를 확인하세요.");

        Stage = stage;
        _aliveFieldSlots = Enumerable.Range(1, stage.FieldMonsterCount).ToHashSet();
    }

    internal bool IsAlive(int slot)
    {
        if (IsCleared || IsFailed)
            return false;

        return _aliveFieldSlots.Contains(slot) || (BossActive && slot == Stage.FieldMonsterCount + 1);
    }

    // 서버 전투가 처치를 확정한 뒤 호출한다. 같은 슬롯을 다시 알려도 두 번 집계하지 않는다.
    internal bool ReportDefeat(int slot)
    {
        if (!IsAlive(slot))
            return false;

        if (BossActive)
        {
            IsCleared = true;
            return true;
        }

        _aliveFieldSlots.Remove(slot);
        IsCleared = RemainingFieldMonsters == 0 && !Stage.BossMonsterId.HasValue;
        return true;
    }

    internal bool Fail()
    {
        if (IsCleared || IsFailed)
            return false;

        IsFailed = true;
        return true;
    }

    internal int NextStageId(int lastStageId)
    {
        if (lastStageId < Stage.Id)
            throw new ArgumentOutOfRangeException(nameof(lastStageId));

        if (!IsCleared && !IsFailed)
            throw new InvalidOperationException("현재 판의 결과가 확정돼야 다음 스테이지를 선택할 수 있습니다.");

        if (IsFailed || Stage.Id == lastStageId)
            return Stage.Id;

        return Stage.Id + 1;
    }
}
