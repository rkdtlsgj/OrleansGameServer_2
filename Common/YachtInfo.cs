using System.Text.Json.Serialization;

namespace OrleansGameServer.Common.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter<YachtMatchState>))]
public enum YachtMatchState { None, Waiting, Preparing, Matched, Completed, Unavailable }

[JsonConverter(typeof(JsonStringEnumConverter<YachtGameState>))]
public enum YachtGameState { Playing, WaitingForReconnect, Completed }

[JsonConverter(typeof(JsonStringEnumConverter<YachtFinishReason>))]
public enum YachtFinishReason { ScoresCompleted, DisconnectTimeout, BothDisconnected }

public enum YachtScoreCategory { Aces, Deuces, Threes, Fours, Fives, Sixes, Choice, FourOfAKind, FullHouse, SmallStraight, LargeStraight, Yacht }

// Scores의 순서는 YachtScoreCategory이며 선택하지 않은 칸은 null이다.
public sealed record YachtPlayerInfo(Guid AccountId, int?[] Scores, int Total, bool IsConnected, long? ReconnectRemainingMilliseconds);

// 상대 화면도 같은 주사위를 고정하도록 마지막 성공한 굴림의 보관 비트를 전달한다.
public sealed record YachtGameInfo(YachtGameState Status, long Version, int TurnNumber, Guid? CurrentPlayerId,
    int RollCount, int[] Dice, YachtPlayerInfo[] Players, Guid? WinnerId, YachtFinishReason? EndReason, int LastHeldDiceMask = 0);

public sealed record YachtInfo(YachtMatchState Status, Guid? TicketId, Guid? RoomId, YachtGameInfo? Game);
