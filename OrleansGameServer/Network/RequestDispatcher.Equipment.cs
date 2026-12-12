using Orleans;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Networking;

internal partial class RequestDispatcher
{
    private async Task<Response> GetEquipmentAsync(ClientSession session, GetEquipmentRequest request, CancellationToken cancellationToken)
    {
        Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

        if (accountId is null)
            return new(false, ErrorCode.NotAuthenticated, null);

        PlayerEquipmentResult result = await _clusterClient.GetGrain<IPlayerGrain>(accountId.Value).GetEquipmentAsync(request.AfterEquipmentId).WaitAsync(cancellationToken);

        if (result.ErrorCode != ErrorCode.None)
            return new(false, result.ErrorCode, null);

        PlayerEquipmentInventorySnapshot inventory = result.Inventory ?? throw new InvalidDataException("장비 조회 성공 결과가 없습니다.");
        var items = inventory.Items.Select(item => new EquipmentInfo(item.EquipmentId, item.DefinitionId, item.Name, item.Slot,
            item.MaxHp, item.PhysicalAttack, item.MagicAttack, item.PhysicalDefense, item.MagicDefense, item.EquippedCharacterId)
            { EnhancementLevel = item.EnhancementLevel }).ToArray();
        var characters = inventory.Characters.Select(ToEquipmentInfo).ToArray();
        var rewards = inventory.DungeonRewards.Select(item => new DungeonEquipmentRewardInfo(item.DungeonId, item.DefinitionId, item.Name)).ToArray();
        return new(true, ErrorCode.None, new EquipmentInventoryInfo(items, characters, inventory.NextEquipmentId, inventory.TotalCount, rewards)
            { EnhancementStones = inventory.EnhancementStones });
    }

    private async Task<Response> SetEquipmentAsync(ClientSession session, SetCharacterEquipmentRequest request, CancellationToken cancellationToken)
    {
        Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

        if (accountId is null)
            return new(false, ErrorCode.NotAuthenticated, null);

        // 요청 본문에 계정·연결 번호를 받지 않는다. 인증이 확인한 세션만 Grain에 전달한다.
        PlayerCharacterEquipmentResult result = await _clusterClient.GetGrain<IPlayerGrain>(accountId.Value).SetCharacterEquipmentAsync(
            session.ConnectionId, session.BindingVersion, request.CharacterId, request.WeaponEquipmentId, request.ArmorEquipmentId, request.ExpectedVersion).WaitAsync(cancellationToken);

        if (result.ErrorCode != ErrorCode.None)
            return new(false, result.ErrorCode, null);

        PlayerCharacterEquipmentSnapshot equipment = result.Equipment ?? throw new InvalidDataException("장비 저장 성공 결과가 없습니다.");
        return new(true, ErrorCode.None, ToEquipmentInfo(equipment));
    }

    private async Task<Response> ProcessEquipmentAsync(ClientSession session, ProcessEquipmentRequest request, CancellationToken cancellationToken)
    {
        Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

        if (accountId is null)
            return new(false, ErrorCode.NotAuthenticated, null);

        if (request.Targets is not { Length: >= 1 and <= EquipmentGrowth.MaxBatchSize } || request.Targets.Any(x => x is null))
            return new(false, ErrorCode.InvalidEquipmentRequest, null);

        Guid[] ids = Array.ConvertAll(request.Targets, x => x.EquipmentId);
        int[] levels = Array.ConvertAll(request.Targets, x => x.ExpectedLevel);
        PlayerEquipmentActionResult result = await _clusterClient.GetGrain<IPlayerGrain>(accountId.Value).ProcessEquipmentAsync(
            session.ConnectionId, session.BindingVersion, request.OperationId, request.Action, ids, levels).WaitAsync(cancellationToken);

        if (result.ErrorCode != ErrorCode.None)
            return new(false, result.ErrorCode, null);

        PlayerEquipmentActionSnapshot receipt = result.Receipt ?? throw new InvalidDataException("장비 처리 영수증이 없습니다.");
        return new(true, ErrorCode.None, new EquipmentActionInfo(receipt.OperationId, receipt.Action, receipt.ItemCount, receipt.GoldDelta, receipt.StoneDelta, receipt.NewLevel));
    }

    private static CharacterEquipmentInfo ToEquipmentInfo(PlayerCharacterEquipmentSnapshot equipment) =>
        new(equipment.CharacterId, equipment.WeaponEquipmentId, equipment.ArmorEquipmentId, equipment.Version);
}
