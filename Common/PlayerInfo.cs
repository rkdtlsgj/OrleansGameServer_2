namespace OrleansGameServer.Common.Protocol;

/// <summary>인증된 플레이어 조회 응답. 재화는 PostgreSQL에 저장된 정수 보유량이다.</summary>
public record PlayerInfo(Guid PlayerId)
{
    public long Gold { get; init; }
    public long Elif { get; init; }
    public long StarCandy { get; init; }
    public long DungeonTicket { get; init; }
    public long DrawPoints { get; init; }
}
