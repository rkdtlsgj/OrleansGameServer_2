using Orleans;
using OrleansGameServer.Services;

namespace OrleansGameServer.Grains;

[GenerateSerializer]
public sealed record YachtRoomResult([property: Id(0)] YachtError Error, [property: Id(1)] YachtSnapshot? Game);

public interface IYachtRoomGrain : IGrainWithGuidKey
{
    Task<YachtRoomResult> InitializeAsync(YachtConnection first, YachtConnection second);
    Task<YachtRoomResult> GetAsync(Guid accountId);
    Task<YachtRoomResult> RollAsync(YachtConnection connection, long version, int heldDiceMask);
    Task<YachtRoomResult> SelectScoreAsync(YachtConnection connection, long version, YachtCategory category);
    Task<YachtRoomResult> ReconnectAsync(YachtConnection connection);
    Task<YachtRoomResult> DisconnectAsync(YachtConnection connection);
}
