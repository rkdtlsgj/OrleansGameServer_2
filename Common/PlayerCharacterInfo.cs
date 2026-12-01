namespace OrleansGameServer.Common.Protocol;

// 클라이언트에 전달할 보유 캐릭터 정보
public record PlayerCharacterInfo(
    int CharacterId,
    string Name,
    int Level,
    int BaseStar,
    int CurrentStar,
    long ShardCount,
    long MaxHp,
    long PhysicalAttack,
    long MagicAttack,
    long PhysicalDefense,
    long MagicDefense);

// 승급 결과와 차감 후 남은 골드를 함께 전달한다.
public record UpgradeCharacterStarInfo(PlayerCharacterInfo Character, long Gold);