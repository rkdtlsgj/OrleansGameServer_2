using Orleans;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

public enum YachtAction { Join, Get, Cancel, Roll, Score, Leave, Disconnect }

[GenerateSerializer]
public sealed record YachtCommand([property: Id(0)] YachtAction Action, [property: Id(1)] Guid TicketId = default,
    [property: Id(2)] Guid RoomId = default, [property: Id(3)] long ExpectedVersion = 0,
    [property: Id(4)] int HeldDiceMask = 0, [property: Id(5)] YachtCategory Category = default);

// ErrorCode는 다른 게임의 준비 오류, Match.Error는 야추 명령의 처리 결과다.
[GenerateSerializer]
public sealed record PlayerYachtResult([property: Id(0)] ErrorCode ErrorCode, [property: Id(1)] YachtMatchResult? Match);
