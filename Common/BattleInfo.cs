using System.Text.Json.Serialization;

namespace OrleansGameServer.Common.Protocol;

// 전투 결과는 플레이어 관점이며 JSON에서는 이름으로 전달한다.
[JsonConverter(typeof(JsonStringEnumConverter<BattleOutcome>))]
public enum BattleOutcome
{
    Victory = 1,
    Defeat = 2,
    RoundLimit = 3
}

public record BattleInfo(int MonsterId, BattleOutcome Outcome, int Rounds, long PlayerHp, long EnemyHp);