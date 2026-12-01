using Orleans;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

// 선택된 캐릭터와 서브 보너스를 반영한 최종 능력치를 전달한다.
[GenerateSerializer]
public sealed record PlayerFormationSnapshot(
    [property: Id(0)] int MainCharacterId,
    [property: Id(1)] int? SubCharacter1Id,
    [property: Id(2)] int? SubCharacter2Id,
    [property: Id(3)] long Version,
    [property: Id(4)] long MaxHp,
    [property: Id(5)] long PhysicalAttack,
    [property: Id(6)] long MagicAttack,
    [property: Id(7)] long PhysicalDefense,
    [property: Id(8)] long MagicDefense);

// 성공은 None과 편성 정보, 실패는 오류 코드와 null을 반환한다.
[GenerateSerializer]
public sealed record PlayerFormationResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] PlayerFormationSnapshot? Formation);