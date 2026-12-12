namespace OrleansGameServer.Common.Protocol;

using System.Text.Json.Serialization;

public enum Protocol : ushort
{
    Ping = 1,
    Register = 10,
    Login = 11,
    Resume = 12,
    Logout = 13,
    GetPlayer = 20,
    GetCharacters = 21,
    UpgradeCharacterStar = 22,
    DrawCharacter = 23,
    ExchangeCharacter = 24,
    GetFormation = 25,
    SetFormation = 26,
    SimulateBattle = 27,
    GetStages = 28,
    BattleStage = 29,
    EnterDungeon = 30,
    BattleDungeon = 31,
    ResolveDungeon = 32,
    FieldHunt = 33,
    GetEquipment = 34,
    SetCharacterEquipment = 35,
    ProcessEquipment = 36,
    JoinYacht = 40,
    GetYacht = 41,
    CancelYacht = 42,
    RollYacht = 43,
    ScoreYacht = 44,
    LeaveYacht = 45,
    Error = 65535
}

[JsonConverter(typeof(JsonStringEnumConverter<ErrorCode>))]
public enum ErrorCode : ushort
{
    None = 0,
    NotImplemented = 1,

    InvalidUserName = 2,
    InvalidPassword = 3,
    UserNameAlreadyExists = 4,

    InvalidCredentials = 5,
    InvalidSession = 6,
    NotAuthenticated = 7,

    InvalidCharacterRequest = 8, 
    CharacterNotFound = 9,         // 존재하지 않는 캐릭터
    CharacterNotOwned = 10,        // 보유하지 않은 캐릭터
    CharacterStarMismatch = 11,    // 등급 오류
    CharacterStarMaxReached = 12,  
    NotEnoughCharacterShards = 13, // 캐릭터 조각 부족
    NotEnoughGold = 14,             // 골드 부족
    InvalidDrawRequest = 15,        // 잘못된 뽑기 요청
    NotEnoughElif = 16,             // 엘리프 부족
    CharactersNotInitialized = 17,  // 최초 캐릭터 지급 오류
    InvalidExchangeRequest = 18,    // 잘못된 교환 요청
    NotEnoughDrawPoints = 19,       // 뽑기 포인트 부족
    AcquisitionRequestConflict = 20, // 성공한 뽑기 정보를 다른 요청에 사용
    InvalidFormationRequest = 21,   // 잘못된 ID, 중복 캐릭터, 음수 버전
    FormationNotSet = 22,           // 저장된 편성이 없음
    FormationVersionMismatch = 23,   // 현재 편성과 요청의 버전이 다름
    InvalidBattleRequest = 24, // 잘못된 몬스터 ID
    MonsterNotFound = 25,     // 등록되지 않은 몬스터
    InvalidStageRequest = 26,        // 잘못된 작업 ID 또는 스테이지 번호
    StageNotFound = 27,              // 등록되지 않은 스테이지
    StageLocked = 28,                // 아직 해금되지 않은 스테이지
    StageBattleCooldown = 29,        // 다음 전투 가능 시각 전의 요청
    StageBattleRequestConflict = 30, // 같은 작업 ID를 다른 스테이지에 사용
    InvalidDungeonRequest = 31,
    DungeonNotFound = 32,
    DungeonAlreadyInProgress = 33,
    NotEnoughStarCandy = 34,
    NotEnoughDungeonTicket = 35,
    DungeonRunConflict = 36, // 같은 입장 ID를 다른 던전에 사용
    DungeonRunNotFound = 37,
    DungeonConnectionMismatch = 38,
    YachtAlreadyInProgress = 40,
    InvalidYachtRequest = 41,
    YachtNotParticipant = 42,
    YachtStaleConnection = 43,
    YachtStateChanged = 44,
    YachtNotYourTurn = 45,
    YachtWaitingForReconnect = 46,
    YachtFinished = 47,
    YachtInvalidHold = 48,
    YachtRollLimit = 49,
    YachtRollRequired = 50,
    YachtInvalidCategory = 51,
    YachtCategoryUsed = 52,
    YachtReconnectExpired = 53,
    YachtConnectionInUse = 54,
    YachtRoomNotFound = 55,
    YachtRoomConflict = 56,
    YachtMatchNotFound = 57,
    YachtMatchAlreadyStarted = 58,
    YachtTicketMismatch = 59,
    InvalidEquipmentRequest = 60,
    EquipmentNotOwned = 61,
    EquipmentSlotMismatch = 62,
    EquipmentAlreadyEquipped = 63,
    EquipmentVersionMismatch = 64,
    FieldHuntInProgress = 65,
    EquipmentStaleConnection = 66,
    NotEnoughEnhancementStones = 67,
    EquipmentMaxLevel = 68,
    EquipmentActionConflict = 69,
}
