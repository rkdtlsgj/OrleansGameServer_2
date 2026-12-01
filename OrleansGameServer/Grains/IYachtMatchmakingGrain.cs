using Orleans;
using OrleansGameServer.Services;

namespace OrleansGameServer.Grains;

public enum YachtMatchStatus { None, Waiting, Preparing, Matched, Completed, Unavailable }

[GenerateSerializer]
public sealed record YachtMatchResult([property: Id(0)] YachtError Error, [property: Id(1)] YachtMatchStatus Status,
    [property: Id(2)] Guid? TicketId, [property: Id(3)] Guid? RoomId, [property: Id(4)] YachtSnapshot? Game);

// 서버가 인증한 연결만 전달한다. 전체 야추 대기열은 키 0 하나를 사용한다.
public interface IYachtMatchmakingGrain : IGrainWithIntegerKey
{
    Task<bool> IsBusyAsync(Guid accountId);
    Task<YachtMatchResult> JoinAsync(YachtConnection connection);
    Task<YachtMatchResult> GetAsync(YachtConnection connection);
    Task<YachtMatchResult> CancelAsync(YachtConnection connection, Guid ticketId);
    Task<YachtMatchResult> LeaveAsync(YachtConnection connection, Guid roomId);
    Task<YachtMatchResult> DisconnectAsync(YachtConnection connection);
    Task<YachtMatchResult> ReconnectAsync(YachtConnection connection);
}
