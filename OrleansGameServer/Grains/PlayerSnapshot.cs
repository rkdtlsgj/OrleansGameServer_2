using Orleans;

namespace OrleansGameServer.Grains;

[GenerateSerializer]
public sealed record PlayerSnapshot(
    [property: Id(0)] Guid PlayerId,
    [property: Id(1)] long Gold,
    [property: Id(2)] long Elif,
    [property: Id(3)] long StarCandy,
    [property: Id(4)] long DungeonTicket,
    [property: Id(5)] long DrawPoints);