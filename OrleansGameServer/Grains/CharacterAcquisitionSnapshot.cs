using Orleans;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

[GenerateSerializer]
public sealed record CharacterAcquisitionSnapshot(
    [property: Id(0)] Guid OperationId,
    [property: Id(1)] int CharacterId,
    [property: Id(2)] bool IsNew,
    [property: Id(3)] long ShardsGranted,
    [property: Id(4)] long ElifSpent,
    [property: Id(5)] long DrawPointsGranted,
    [property: Id(6)] long DrawPointsSpent);

// 성공 시 None과 결과, 실패시 오류와 NULL
[GenerateSerializer]
public sealed record CharacterAcquisitionResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] CharacterAcquisitionSnapshot? Acquisition);