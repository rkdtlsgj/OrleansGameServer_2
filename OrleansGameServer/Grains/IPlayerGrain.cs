using Orleans;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Grains;

public interface IPlayerGrain : IGrainWithGuidKey
{
    Task<PlayerYachtResult> YachtAsync(Guid connectionId, long bindingVersion, YachtCommand command);

    Task<Guid> GetPlayerIdAsync();

    Task<PlayerSnapshot?> GetPlayerAsync();

    Task<PlayerCharacterSnapshot[]?> GetCharactersAsync();

    Task<PlayerEquipmentResult> GetEquipmentAsync(Guid? afterEquipmentId);

    Task<PlayerCharacterEquipmentResult> SetCharacterEquipmentAsync(Guid connectionId, long bindingVersion, int characterId, Guid? weaponEquipmentId, Guid? armorEquipmentId, long expectedVersion);

    Task<PlayerEquipmentActionResult> ProcessEquipmentAsync(Guid connectionId, long bindingVersion, Guid operationId, EquipmentAction action, Guid[] equipmentIds, int[] expectedLevels);

    Task<CharacterUpgradeResult> UpgradeCharacterStarAsync(int characterId, int expectedCurrentStar);

    // 캐릭터 뽑기
    Task<CharacterAcquisitionResult> DrawCharacterAsync(Guid drawId);

    // 포인트 뽑기
    Task<CharacterAcquisitionResult> ExchangeCharacterAsync(Guid exchangeId, int characterId);

    Task<PlayerFormationResult> GetFormationAsync();

    Task<PlayerFormationResult> SetFormationAsync(int mainCharacterId, int? subCharacter1Id, int? subCharacter2Id, long expectedVersion);

    Task<PlayerBattleResult> SimulateBattleAsync(int monsterId);

    Task<PlayerStagesResult> GetStagesAsync();

    Task<PlayerStageBattleResult> BattleStageAsync(Guid operationId, int stageId);

    Task<PlayerFieldHuntResult> FieldHuntAsync(Guid connectionId, long bindingVersion, Guid huntId, int attemptNumber, OrleansGameServer.Common.Protocol.FieldHuntAction action, PlayerHuntControl? control = null);

    Task<PlayerDungeonAdmissionResult> EnterDungeonAsync(Guid runId, Guid connectionId, int dungeonId);

    Task<PlayerDungeonSettlementResult> BattleDungeonAsync(Guid runId, Guid connectionId, PlayerHuntControl? control = null);

    Task<PlayerDungeonSettlementResult> DisconnectDungeonAsync(Guid runId, Guid connectionId);

    Task<PlayerDungeonSettlementResult> ResolveDungeonAsync(Guid runId, Guid connectionId, int dungeonId);
}
