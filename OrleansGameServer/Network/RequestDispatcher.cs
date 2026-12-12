using System.Text.Json;
using Orleans;
using OrleansGameServer.Grains;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Networking;


internal partial class RequestDispatcher
{

    private const long PingGrainKey = 0;

    private readonly IClusterClient _clusterClient;
    private readonly AccountService _accountService;
    private readonly SessionService _sessionService;

    internal RequestDispatcher(IClusterClient clusterClient, AccountService accountService, SessionService sessionService)
    {
        ArgumentNullException.ThrowIfNull(clusterClient);
        ArgumentNullException.ThrowIfNull(accountService);
        ArgumentNullException.ThrowIfNull(sessionService);

        _clusterClient = clusterClient;
        _accountService = accountService;
        _sessionService = sessionService;
    }

    internal async ValueTask DispatchAsync(ClientSession session, OwnedRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);

        cancellationToken.ThrowIfCancellationRequested();

        Protocol responseProtocol;
        Common.Protocol.Response response;

        if (session.Dungeon is not null && request.Protocol is not
            (Protocol.Ping or Protocol.GetPlayer or Protocol.EnterDungeon or Protocol.BattleDungeon or Protocol.ResolveDungeon or Protocol.Logout))
        {
            responseProtocol = request.Protocol;
            response = new Common.Protocol.Response(false, ErrorCode.DungeonAlreadyInProgress, null);
        }
        else if (session.Yacht is not null && request.Protocol is Protocol.Login or Protocol.Resume)
        {
            responseProtocol = request.Protocol;
            response = new Common.Protocol.Response(false, ErrorCode.YachtAlreadyInProgress, null);
        }
        else if (CreateYachtCommand(request) is { } yachtCommand)
        {
            responseProtocol = request.Protocol;
            response = await HandleYachtAsync(session, yachtCommand, cancellationToken);
        }
        else if (request is OwnedRequest<PingRequest>)
        {
            IPingGrain pingGrain = _clusterClient.GetGrain<IPingGrain>(PingGrainKey);

            string pong = await pingGrain.PingAsync().WaitAsync(cancellationToken);

            responseProtocol = Protocol.Ping;
            response = new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: pong);
        }
        else if (request is OwnedRequest<GetEquipmentRequest> getEquipment)
        {
            responseProtocol = Protocol.GetEquipment;
            response = await GetEquipmentAsync(session, getEquipment.Payload, cancellationToken);
        }
        else if (request is OwnedRequest<SetCharacterEquipmentRequest> setEquipment)
        {
            responseProtocol = Protocol.SetCharacterEquipment;
            response = await SetEquipmentAsync(session, setEquipment.Payload, cancellationToken);
        }
        else if (request is OwnedRequest<ProcessEquipmentRequest> processEquipment)
        {
            responseProtocol = Protocol.ProcessEquipment;
            response = await ProcessEquipmentAsync(session, processEquipment.Payload, cancellationToken);
        }
        else if (request is OwnedRequest<RegisterRequest> registerRequest)
        {
            responseProtocol = Protocol.Register;
            response = await _accountService.RegisterAsync(registerRequest.Payload, cancellationToken);
        }
        else if (request is OwnedRequest<LoginRequest> loginRequest)
        {
            responseProtocol = Protocol.Login;

            Guid? accountId = await _accountService.AuthenticateAsync(loginRequest.Payload, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.InvalidCredentials, Data: null);
            }
            else
            {
                //성공
                string sessionToken = await _sessionService.CreateSessionAsync(accountId.Value, session, cancellationToken);

                response = new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: sessionToken);
            }
        }
        else if (request is OwnedRequest<ResumeRequest> resumeRequest)
        {
            responseProtocol = Protocol.Resume;

            string? newSessionToken = await _sessionService.ResumeSessionAsync(resumeRequest.Payload.SessionToken, session, cancellationToken);

            if (newSessionToken is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.InvalidSession, Data: null);
            }
            else
            {
                response = new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: newSessionToken);
            }
        }
        else if (request is OwnedRequest<GetPlayerRequest>)
        {
            responseProtocol = Protocol.GetPlayer;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                // Grain 키는 클라이언트 입력이 아니라 서버가 검증한 계정 ID로만 선택한다.
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                PlayerSnapshot? snapshot = await player.GetPlayerAsync().WaitAsync(cancellationToken);

                if (snapshot == null)
                {
                    response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
                }
                else
                {
                    // 서버 내부 조회 결과를 클라이언트에 전달할 데이터로 옮긴다.
                    PlayerInfo playerInfo = new PlayerInfo(snapshot.PlayerId)
                    {
                        Gold = snapshot.Gold,
                        Elif = snapshot.Elif,
                        StarCandy = snapshot.StarCandy,
                        DungeonTicket = snapshot.DungeonTicket,
                        DrawPoints = snapshot.DrawPoints
                    };

                    response = new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: playerInfo);
                }
            }
        }
        else if (request is OwnedRequest<GetCharactersRequest>)
        {
            responseProtocol = Protocol.GetCharacters;

            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                // 인증된 계정의 Grain만 조회한다.
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);

                PlayerCharacterSnapshot[]? snapshots = await player.GetCharactersAsync().WaitAsync(cancellationToken);

                if (snapshots is null)
                {
                    response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
                }
                else
                {
                    PlayerCharacterInfo[] characters = snapshots.Select(ToCharacterInfo).ToArray();

                    response = new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: characters);
                }
            }
        }
        else if (request is OwnedRequest<UpgradeCharacterStarRequest> upgradeRequest)
        {
            responseProtocol = Protocol.UpgradeCharacterStar;

            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);

                CharacterUpgradeResult result = await player.UpgradeCharacterStarAsync(upgradeRequest.Payload.CharacterId, upgradeRequest.Payload.ExpectedCurrentStar).WaitAsync(cancellationToken);

                if (result.ErrorCode != ErrorCode.None)
                {
                    response = new Common.Protocol.Response(Ok: false, ErrorCode: result.ErrorCode, Data: null);
                }
                else
                {
                    if (result.Character is null || result.Gold is null)
                        throw new InvalidDataException("승급 성공 결과 오류.");

                    var info = new UpgradeCharacterStarInfo(ToCharacterInfo(result.Character), result.Gold.Value);

                    response = new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: info);
                }
            }
        }
        else if (request is OwnedRequest<LogoutRequest> logoutRequest)
        {
            responseProtocol = Protocol.Logout;

            bool loggedOut = await _sessionService.LogoutSessionAsync(logoutRequest.Payload.SessionToken, session, cancellationToken);

            if (loggedOut)
            {
                try
                {
                    await DisconnectDungeonAsync(session);
                }
                finally
                {
                    await DisconnectYachtAsync(session);
                }
            }

            response = new Common.Protocol.Response(Ok: loggedOut, ErrorCode: loggedOut ? ErrorCode.None : ErrorCode.InvalidSession, Data: null);
        }
        else if (request is OwnedRequest<DrawCharacterRequest> drawRequest)
        {
            responseProtocol = Protocol.DrawCharacter;

            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);

                CharacterAcquisitionResult result = await player
                    .DrawCharacterAsync(drawRequest.Payload.DrawId)
                    .WaitAsync(cancellationToken);

                response = ToAcquisitionResponse(result);
            }
        }
        else if (request is OwnedRequest<ExchangeCharacterRequest> exchangeRequest)
        {
            responseProtocol = Protocol.ExchangeCharacter;

            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);

                CharacterAcquisitionResult result = await player
                    .ExchangeCharacterAsync(exchangeRequest.Payload.ExchangeId, exchangeRequest.Payload.CharacterId)
                    .WaitAsync(cancellationToken);

                response = ToAcquisitionResponse(result);
            }
        }
        else if (request is OwnedRequest<GetFormationRequest>)
        {
            responseProtocol = Protocol.GetFormation;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                PlayerFormationResult result = await player.GetFormationAsync().WaitAsync(cancellationToken);
                response = ToFormationResponse(result);
            }
        }
        else if (request is OwnedRequest<SetFormationRequest> formationRequest)
        {
            responseProtocol = Protocol.SetFormation;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                SetFormationRequest selection = formationRequest.Payload;
                PlayerFormationResult result = await player.SetFormationAsync(selection.MainCharacterId, selection.SubCharacter1Id, selection.SubCharacter2Id, selection.ExpectedVersion).WaitAsync(cancellationToken);
                response = ToFormationResponse(result);
            }
        }
        else if (request is OwnedRequest<SimulateBattleRequest> battleRequest)
        {
            responseProtocol = Protocol.SimulateBattle;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                PlayerBattleResult result = await player.SimulateBattleAsync(battleRequest.Payload.MonsterId).WaitAsync(cancellationToken);
                response = ToBattleResponse(result);
            }
        }
        else if (request is OwnedRequest<FieldHuntRequest> fieldHuntRequest)
        {
            responseProtocol = Protocol.FieldHunt;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(false, ErrorCode.NotAuthenticated, null);
            }
            else
            {
                FieldHuntRequest hunt = fieldHuntRequest.Payload;
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                PlayerFieldHuntResult result = await player.FieldHuntAsync(session.ConnectionId, session.BindingVersion, hunt.HuntId, hunt.AttemptNumber, hunt.Action, ToHuntControl(hunt.Control)).WaitAsync(cancellationToken);
                response = ToFieldHuntResponse(result);
            }
        }
        else if (request is OwnedRequest<GetStagesRequest>)
        {
            responseProtocol = Protocol.GetStages;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                PlayerStagesResult result = await player.GetStagesAsync().WaitAsync(cancellationToken);
                response = ToStagesResponse(result);
            }
        }
        else if (request is OwnedRequest<EnterDungeonRequest> enterDungeonRequest)
        {
            responseProtocol = Protocol.EnterDungeon;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(false, ErrorCode.NotAuthenticated, null);
            }
            else
            {
                EnterDungeonRequest entry = enterDungeonRequest.Payload;
                var previous = session.Dungeon;

                if (entry.RunId == Guid.Empty || entry.DungeonId <= 0)
                {
                    response = new Common.Protocol.Response(false, ErrorCode.InvalidDungeonRequest, null);
                }
                else if (previous is not null && previous.Value != (accountId.Value, entry.RunId))
                {
                    response = new Common.Protocol.Response(false, ErrorCode.DungeonAlreadyInProgress, null);
                }
                else
                {
                    // 입장 저장 뒤 응답을 잃어도 종료 처리가 원래 판을 찾을 수 있어야 한다.
                    session.Dungeon = (accountId.Value, entry.RunId);
                    IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                    PlayerDungeonAdmissionResult result = await player.EnterDungeonAsync(entry.RunId, session.ConnectionId, entry.DungeonId);
                    response = ToDungeonAdmissionResponse(result);

                    if ((result.ErrorCode != ErrorCode.None && previous is null) ||
                        result.Run?.Status is DungeonStatus.Cleared or DungeonStatus.Refunded or DungeonStatus.Canceled)
                        session.Dungeon = null;
                }
            }
        }
        else if (request is OwnedRequest<BattleDungeonRequest> battleDungeonRequest)
        {
            responseProtocol = Protocol.BattleDungeon;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(false, ErrorCode.NotAuthenticated, null);
            }
            else
            {
                Guid runId = battleDungeonRequest.Payload.RunId;
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                // 진행 응답 뒤에도 해당 판을 추적해야 연결 종료 시 실제 입장비를 환불할 수 있다.
                PlayerDungeonSettlementResult result = await player.BattleDungeonAsync(runId, session.ConnectionId, ToHuntControl(battleDungeonRequest.Payload.Control));
                response = ToDungeonSettlementResponse(result);

                if (result.ErrorCode == ErrorCode.None && result.Settlement?.Status == DungeonStatus.InProgress)
                    session.Dungeon ??= (accountId.Value, runId);
                else if (result.ErrorCode == ErrorCode.None && session.Dungeon == (accountId.Value, runId))
                    session.Dungeon = null;
            }
        }
        else if (request is OwnedRequest<ResolveDungeonRequest> resolveDungeonRequest)
        {
            responseProtocol = Protocol.ResolveDungeon;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(false, ErrorCode.NotAuthenticated, null);
            }
            else
            {
                ResolveDungeonRequest pending = resolveDungeonRequest.Payload;
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                PlayerDungeonSettlementResult result = await player.ResolveDungeonAsync(pending.RunId, session.ConnectionId, pending.DungeonId);
                response = ToDungeonSettlementResponse(result);

                if (result.ErrorCode == ErrorCode.None && session.Dungeon == (accountId.Value, pending.RunId))
                    session.Dungeon = null;
            }
        }
        else if (request is OwnedRequest<BattleStageRequest> stageBattleRequest)
        {
            responseProtocol = Protocol.BattleStage;
            Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

            if (accountId is null)
            {
                response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotAuthenticated, Data: null);
            }
            else
            {
                IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
                BattleStageRequest battle = stageBattleRequest.Payload;
                // 대기가 취소되어도 서버 저장은 끝날 수 있으므로 재연결 후 같은 작업 ID로 재시도한다.
                PlayerStageBattleResult result = await player.BattleStageAsync(battle.OperationId, battle.StageId).WaitAsync(cancellationToken);
                response = ToStageBattleResponse(result);
            }
        }
        else
        {
            responseProtocol = Protocol.Error;
            response = new Common.Protocol.Response(Ok: false, ErrorCode: ErrorCode.NotImplemented, Data: null);
        }

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(response);

        var responsePacket = new Packet(request.Id, responseProtocol, payload);

        session.TrySend(responsePacket);
    }

    // 중복 로그인이나 로그아웃으로 인증 매핑이 없어져도 입장 당시 식별자를 사용한다.
    internal async Task DisconnectDungeonAsync(ClientSession session)
    {
        if (session.Dungeon is not { } dungeon)
            return;

        IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(dungeon.AccountId);
        PlayerDungeonSettlementResult result = await player.DisconnectDungeonAsync(dungeon.RunId, session.ConnectionId);

        if (result.ErrorCode is not (ErrorCode.None or ErrorCode.DungeonRunNotFound or ErrorCode.NotAuthenticated))
            throw new InvalidDataException("종료된 연결의 던전 정산을 확인해야 합니다.");

        if (result.ErrorCode == ErrorCode.None && result.Settlement is null)
            throw new InvalidDataException("던전 종료 성공 영수증이 없습니다.");

        session.Dungeon = null;
    }

    private static Common.Protocol.Response ToDungeonAdmissionResponse(PlayerDungeonAdmissionResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new Common.Protocol.Response(false, result.ErrorCode, null);

        PlayerDungeonAdmissionSnapshot run = result.Run ?? throw new InvalidDataException("던전 입장 성공 기록이 없습니다.");
        var info = new DungeonAdmissionInfo(run.RunId, run.DungeonId, run.Status, run.StarCandyPaid, run.TicketsPaid, run.GoldOnClear, run.ElifOnClear)
        {
            EquipmentDefinitionId = run.EquipmentDefinitionId,
            EquipmentName = run.EquipmentName
        };
        return new Common.Protocol.Response(true, ErrorCode.None, info);
    }

    private static Common.Protocol.Response ToDungeonSettlementResponse(PlayerDungeonSettlementResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new Common.Protocol.Response(false, result.ErrorCode, null);

        PlayerDungeonSettlementSnapshot settlement = result.Settlement ?? throw new InvalidDataException("던전 정산 성공 영수증이 없습니다.");
        RewardItem[] rewards = ClearRewards(settlement.GoldGranted, settlement.ElifGranted);

        if (settlement.EquipmentDefinitionId.HasValue || settlement.EquipmentId.HasValue)
        {
            if (settlement.Status != DungeonStatus.Cleared || settlement.EquipmentDefinitionId is not > 0 || settlement.EquipmentId is not Guid equipmentId || equipmentId == Guid.Empty)
                throw new InvalidDataException("장비 보상에는 승리 기록과 장비 번호가 모두 필요합니다.");

            rewards = [.. rewards, new(RewardType.Equipment, 1, EquipmentDefinitionId: settlement.EquipmentDefinitionId, EquipmentId: equipmentId)];
        }

        var refunds = new List<RewardItem>();

        if (settlement.StarCandyRefunded > 0)
            refunds.Add(new(RewardType.StarCandy, settlement.StarCandyRefunded));

        if (settlement.TicketsRefunded > 0)
            refunds.Add(new(RewardType.DungeonTicket, settlement.TicketsRefunded));

        PlayerDungeonCombatSnapshot? combat = settlement.Combat;
        if (settlement.Status == DungeonStatus.InProgress && (combat == null || rewards.Length != 0 || refunds.Count != 0))
            throw new InvalidDataException("진행 중인 던전에는 전투 상태만 있어야 합니다.");

        var info = new DungeonSettlementInfo(settlement.RunId, settlement.DungeonId, settlement.Status, rewards, refunds.ToArray())
        {
            Combat = combat == null ? null : new DungeonCombatInfo(combat.MainCharacterId, combat.MonsterId, combat.PlayerPositionMm, combat.MonsterPositionMm,
                combat.PlayerHp, combat.PlayerMaxHp, combat.MonsterHp, combat.MonsterMaxHp)
            {
                TargetSlot = combat.TargetSlot,
                AliveMonsters = ToHuntMonsters(combat.AliveMonsters),
                PlayerHeightMm = combat.PlayerHeightMm,
                MonsterHeightMm = combat.MonsterHeightMm,
                IsAirborne = combat.IsAirborne,
                Platforms = ToHuntPlatforms(combat.Platforms),
                AutoHunt = combat.AutoHunt,
                MonsterAttackSequence = combat.MonsterAttackSequence,
                LastAttackerSlot = combat.LastAttackerSlot,
                LastMonsterHit = ToMonsterHit(combat.LastMonsterHit),
                LastMonsterHits = ToMonsterHits(combat.LastMonsterHits),
                RecentMonsterHits = ToMonsterHits(combat.RecentMonsterHits),
                SkillCooldownRemainingMs = combat.SkillCooldownRemainingMs
            }
        };
        return new Common.Protocol.Response(true, ErrorCode.None, info);
    }

    private static Common.Protocol.Response ToAcquisitionResponse(CharacterAcquisitionResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new Common.Protocol.Response(Ok: false, ErrorCode: result.ErrorCode, Data: null);

        if (result.Acquisition is null)
            throw new InvalidDataException("캐릭터 획득 성공 결과가 없습니다.");

        CharacterAcquisitionSnapshot snapshot = result.Acquisition;
        var rewards = new List<RewardItem>
        {
            snapshot.IsNew
                ? new(RewardType.Character, 1, snapshot.CharacterId)
                : new(RewardType.CharacterShard, snapshot.ShardsGranted, snapshot.CharacterId)
        };

        if (snapshot.DrawPointsGranted > 0)
            rewards.Add(new(RewardType.DrawPoints, snapshot.DrawPointsGranted));

        var info = new CharacterAcquisitionInfo(
            snapshot.OperationId,
            snapshot.CharacterId,
            snapshot.IsNew,
            snapshot.ElifSpent,
            snapshot.DrawPointsSpent,
            rewards.ToArray());

        return new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: info);
    }

    private static PlayerCharacterInfo ToCharacterInfo(PlayerCharacterSnapshot snapshot)
    {
        return new PlayerCharacterInfo(snapshot.CharacterId, snapshot.Name, snapshot.Level, snapshot.BaseStar, snapshot.CurrentStar, snapshot.ShardCount, snapshot.MaxHp, snapshot.PhysicalAttack, snapshot.MagicAttack, snapshot.PhysicalDefense, snapshot.MagicDefense);
    }

    // 서버 결과를 공통 JSON 응답 자료형으로 옮긴다.
    private static Common.Protocol.Response ToFormationResponse(PlayerFormationResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new Common.Protocol.Response(Ok: false, ErrorCode: result.ErrorCode, Data: null);

        if (result.Formation is null)
            throw new InvalidDataException("편성 성공 결과가 없습니다.");

        PlayerFormationSnapshot snapshot = result.Formation;
        var info = new PlayerFormationInfo(snapshot.MainCharacterId, snapshot.SubCharacter1Id, snapshot.SubCharacter2Id, snapshot.Version, snapshot.MaxHp, snapshot.PhysicalAttack, snapshot.MagicAttack, snapshot.PhysicalDefense, snapshot.MagicDefense);
        return new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: info);
    }

    private static Common.Protocol.Response ToBattleResponse(PlayerBattleResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new Common.Protocol.Response(Ok: false, ErrorCode: result.ErrorCode, Data: null);

        PlayerBattleSnapshot battle = result.Battle ?? throw new InvalidDataException("전투 계산 성공 결과가 없습니다.");
        var info = new BattleInfo(battle.MonsterId, battle.Outcome, battle.Rounds, battle.PlayerHp, battle.EnemyHp);
        return new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: info);
    }

    // 서버의 목록 스냅샷을 Orleans 의존성이 없는 Common 응답으로 변환한다.
    private static Common.Protocol.Response ToStagesResponse(PlayerStagesResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new Common.Protocol.Response(Ok: false, ErrorCode: result.ErrorCode, Data: null);

        PlayerStagesSnapshot snapshot = result.Stages ?? throw new InvalidDataException("성공한 스테이지 조회 결과가 없습니다.");
        StageInfo[] stages = snapshot.Stages.Select(stage => new StageInfo(stage.Id, stage.Name, stage.MonsterId, stage.GoldReward, stage.FirstClearElifReward, stage.IsUnlocked, stage.IsCleared)).ToArray();
        var info = new StagesInfo(snapshot.HighestClearedStageId, snapshot.NextBattleAtUtc, stages)
        {
            FieldHuntHighestClearedStageId = snapshot.FieldHuntHighestClearedStageId
        };
        return new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: info);
    }

    // 현재 잔액으로 재계산하지 않고 저장된 당시 전투 결과와 지급량을 전달한다.
    private static Common.Protocol.Response ToFieldHuntResponse(PlayerFieldHuntResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new(false, result.ErrorCode, null);

        PlayerFieldHuntSnapshot hunt = result.Hunt ?? throw new InvalidDataException("성공한 필드 사냥 결과가 없습니다.");
        PlayerFieldHuntClear? clear = hunt.LastClear;
        var info = new FieldHuntInfo(hunt.HuntId, hunt.AttemptNumber, hunt.StageId, hunt.StageName, hunt.Status, hunt.PlayerHp, hunt.PlayerMaxHp,
            hunt.PlayerPositionMm, hunt.RemainingFieldMonsters, hunt.BossActive, hunt.TargetSlot, hunt.MonsterId, hunt.TargetHp)
        {
            HighestClearedStageId = hunt.HighestClearedStageId,
            AliveMonsters = ToHuntMonsters(hunt.AliveMonsters),
            PlayerHeightMm = hunt.PlayerHeightMm,
            IsAirborne = hunt.IsAirborne,
            Platforms = ToHuntPlatforms(hunt.Platforms),
            AutoHunt = hunt.AutoHunt,
            MonsterAttackSequence = hunt.MonsterAttackSequence,
            LastAttackerSlot = hunt.LastAttackerSlot,
            LastMonsterHit = ToMonsterHit(hunt.LastMonsterHit),
            LastMonsterHits = ToMonsterHits(hunt.LastMonsterHits),
            RecentMonsterHits = ToMonsterHits(hunt.RecentMonsterHits),
            SkillCooldownRemainingMs = hunt.SkillCooldownRemainingMs,
            LastClear = clear is null ? null : new FieldHuntClearInfo(clear.HuntId, clear.AttemptNumber, clear.StageId,
                clear.IsFirstClear, ClearRewards(clear.GoldGranted, clear.ElifGranted))
        };
        return new(true, ErrorCode.None, info);
    }

    private static PlayerHuntControl? ToHuntControl(HuntControlInfo? control) => control is null ? null :
        new(control.Sequence, control.Horizontal, control.Jump, control.DropThrough, control.AutoHunt) { UseSkill = control.UseSkill };

    private static HuntMonsterInfo[] ToHuntMonsters(PlayerHuntMonsterSnapshot[] monsters) =>
        Array.ConvertAll(monsters, monster => new HuntMonsterInfo(monster.Slot, monster.MonsterId, monster.PositionMm)
        { HeightMm = monster.HeightMm, Hp = monster.Hp, MaxHp = monster.MaxHp });

    private static HuntMonsterHitInfo? ToMonsterHit(PlayerHuntMonsterHitSnapshot? hit) => hit is null ? null : new(hit.Sequence, hit.Slot, hit.Damage) { OccurredAtMs = hit.OccurredAtMs };

    private static HuntMonsterHitInfo[] ToMonsterHits(PlayerHuntMonsterHitSnapshot[] hits) =>
        Array.ConvertAll(hits, hit => new HuntMonsterHitInfo(hit.Sequence, hit.Slot, hit.Damage) { OccurredAtMs = hit.OccurredAtMs });

    private static HuntPlatformInfo[] ToHuntPlatforms(PlayerHuntPlatformSnapshot[] platforms) =>
        Array.ConvertAll(platforms, platform => new HuntPlatformInfo(platform.Id, platform.LeftMm, platform.RightMm, platform.HeightMm));

    private static Common.Protocol.Response ToStageBattleResponse(PlayerStageBattleResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new Common.Protocol.Response(Ok: false, ErrorCode: result.ErrorCode, Data: null);

        PlayerStageBattleSnapshot battle = result.Battle ?? throw new InvalidDataException("성공한 스테이지 전투 결과가 없습니다.");
        var info = new StageBattleInfo(battle.OperationId, battle.StageId, battle.MonsterId, battle.Outcome, battle.Rounds, battle.PlayerHp, battle.EnemyHp, battle.IsFirstClear,
            ClearRewards(battle.GoldGranted, battle.ElifGranted), battle.HighestClearedStageId, battle.CreatedAtUtc, battle.NextBattleAtUtc);
        return new Common.Protocol.Response(Ok: true, ErrorCode: ErrorCode.None, Data: info);
    }

    private static RewardItem[] ClearRewards(long gold, long elif)
    {
        var rewards = new List<RewardItem>();

        if (gold > 0)
            rewards.Add(new(RewardType.Gold, gold));

        if (elif > 0)
            rewards.Add(new(RewardType.Elif, elif));

        return rewards.ToArray();
    }
}
