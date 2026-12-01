namespace OrleansGameServer.Common.Protocol;

// 클라이언트에 전달할 편성과 최종 능력치다.
public record PlayerFormationInfo(int MainCharacterId, int? SubCharacter1Id, int? SubCharacter2Id, long Version, long MaxHp, long PhysicalAttack, long MagicAttack, long PhysicalDefense, long MagicDefense);