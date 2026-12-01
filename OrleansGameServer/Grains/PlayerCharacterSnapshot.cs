using Orleans;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

//보유 캐릭터 조회
[GenerateSerializer]
public sealed record PlayerCharacterSnapshot(
    [property: Id(0)] int CharacterId,
    [property: Id(1)] string Name,
    [property: Id(2)] int Level,
    [property: Id(3)] int BaseStar,
    [property: Id(4)] int CurrentStar,
    [property: Id(5)] long ShardCount,
    [property: Id(6)] long MaxHp,
    [property: Id(7)] long PhysicalAttack,
    [property: Id(8)] long MagicAttack,
    [property: Id(9)] long PhysicalDefense,
    [property: Id(10)] long MagicDefense);

// 등급 업 처리
[GenerateSerializer]
public sealed record CharacterUpgradeResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] PlayerCharacterSnapshot? Character,
    [property: Id(2)] long? Gold);