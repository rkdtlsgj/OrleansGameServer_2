namespace OrleansGameServer.Common.Protocol;

public record CharacterAcquisitionInfo(
    Guid OperationId,       // 요청의 DrawId 또는 ExchangeId
    int CharacterId,        // 획득한 캐릭터
    bool IsNew,             // 처음 획득한 캐릭터인지
    long ElifSpent,         // 소비한 재화
    long DrawPointsSpent,   // 소비한 뽑기 포인트
    RewardItem[] Rewards);  // 캐릭터 또는 조각과 뽑기 포인트의 지급 내역
