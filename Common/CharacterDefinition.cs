namespace OrleansGameServer.Common;

public enum AttackType
{
    Physical = 1,
    Magic = 2
}

public enum BattlePosition
{
    Front = 1, 
    Middle = 2,
    Back = 3
}


public sealed record CharacterDefinition(
    int Id,                  // 캐릭터 종류 ID
    string Name,             // 표시 이름
    int BaseStar,            // 최초 획득 시 기본 성급
    AttackType AttackType,   // 물리 또는 마법 공격
    BattlePosition Position, // 기본 배치 위치
    int MaxHp,               // 최대 체력
    int PhysicalAttack,      // 물리 공격력
    int MagicAttack,         // 마법 공격력
    int PhysicalDefense,     // 물리 방어력
    int MagicDefense);       // 마법 방어력