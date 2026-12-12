using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Common;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;
using System.Security.Cryptography;

namespace OrleansGameServer.Services;

public class CharacterService
{
    private static readonly int[] _starterCharacterIds = [1001, 1002, 1003];
    private readonly IDbContextFactory<GameDbContext> _dbContextFactory;

    // DB를 바로 연결하지 않고, 호출마다 사용할 DbContext 생성기를 보관한다.
    public CharacterService(IDbContextFactory<GameDbContext> dbContextFactory)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        _dbContextFactory = dbContextFactory;
    }

    // 미지급 계정에만 기본 캐릭터를 지급하고 보유 목록을 반환한다.
    public async Task<PlayerCharacterSnapshot[]?> GetOrCreateAsync(Guid accountId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);


        Account? account = await db.Accounts
            .FromSqlInterpolated($"""
                SELECT * FROM accounts WHERE id = {accountId} FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
            return null;

        if (!account.StarterCharactersGranted)
        {
            CharacterDefinition[] starters = _starterCharacterIds.Select(id => CharacterCatalog.Find(id)
                    ?? throw new InvalidDataException($"지급 오류 : {id}"))
                .ToArray();

            foreach (CharacterDefinition character in starters)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO player_characters
                        (account_id, character_id, level, current_star, shard_count)
                    VALUES
                        ({accountId}, {character.Id}, 1, {character.BaseStar}, 0)
                    ON CONFLICT (account_id, character_id) DO NOTHING
                    """, cancellationToken);
            }

            account.StarterCharactersGranted = true;
        }

        PlayerCharacter[] characters = await db.PlayerCharacters
            .AsNoTracking()
            .Where(character => character.AccountId == accountId)
            .OrderBy(character => character.CharacterId)
            .ToArrayAsync(cancellationToken);
        PlayerEquipment[] equipment = await ReadEquippedAsync(db, accountId, characters.Select(x => x.CharacterId).ToArray(), cancellationToken);

        // 데이터 검증과 능력치 계산이 성공해야 지급을 확정한다.
        PlayerCharacterSnapshot[] snapshots = characters
            .Select(character => CreateSnapshot(character, equipment))
            .ToArray();


        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return snapshots;
    }

    // 등급 업
    public async Task<CharacterUpgradeResult> UpgradeStarAsync(Guid accountId, int characterId, int expectedCurrentStar, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (characterId <= 0 || expectedCurrentStar < 1 || expectedCurrentStar > CharacterUpgradeCosts.MaxStar)
            return new CharacterUpgradeResult(ErrorCode.InvalidCharacterRequest, null, null);

        if (CharacterCatalog.Find(characterId) is null)
            return new CharacterUpgradeResult(ErrorCode.CharacterNotFound, null, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        await using var transaction =  await db.Database.BeginTransactionAsync(cancellationToken);

        // 잠금 순서: 계정 → 지갑 → 보유 캐릭터.
        Account? account = await db.Accounts
            .FromSqlInterpolated($"""
            SELECT * FROM accounts WHERE id = {accountId} FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
            return new CharacterUpgradeResult(ErrorCode.NotAuthenticated, null, null);

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return new CharacterUpgradeResult(ErrorCode.DungeonAlreadyInProgress, null, null);

        PlayerWallet? wallet = await db.PlayerWallets
            .FromSqlInterpolated($"""
            SELECT * FROM player_wallets WHERE account_id = {accountId} FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken);

        // 수정한 값을 SaveChangesAsync로 저장하므로 AsNoTracking()을 붙이지 않는다.
        PlayerCharacter? character = await db.PlayerCharacters
            .FromSqlInterpolated($"""
            SELECT * FROM player_characters
            WHERE account_id = {accountId} AND character_id = {characterId}
            FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken);

        if (character is null)
            return new CharacterUpgradeResult(ErrorCode.CharacterNotOwned, null, null);

        PlayerEquipment[] equipment = await ReadEquippedAsync(db, accountId, [characterId], cancellationToken);
        PlayerCharacterSnapshot current = CreateSnapshot(character, equipment);

        if (current.CurrentStar != expectedCurrentStar)
            return new CharacterUpgradeResult(ErrorCode.CharacterStarMismatch, null, null);

        if (current.CurrentStar == CharacterUpgradeCosts.MaxStar)
            return new CharacterUpgradeResult(ErrorCode.CharacterStarMaxReached, null, null);

        (long shardCost, long goldCost) = CharacterUpgradeCosts.ForCurrentStar(current.CurrentStar);

        if (character.ShardCount < shardCost)
            return new CharacterUpgradeResult(ErrorCode.NotEnoughCharacterShards, null, null);

        if (wallet is null || wallet.Gold < goldCost)
            return new CharacterUpgradeResult(ErrorCode.NotEnoughGold, null, null);

        character.ShardCount -= shardCost;
        wallet.Gold -= goldCost;
        character.CurrentStar++;

        PlayerCharacterSnapshot upgraded = CreateSnapshot(character, equipment);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CharacterUpgradeResult(ErrorCode.None, upgraded, wallet.Gold);
    }

    internal static PlayerCharacterSnapshot CreateSnapshot(PlayerCharacter character, PlayerEquipment[]? equipment = null)
    {
        CharacterDefinition definition = CharacterCatalog.Find(character.CharacterId) ?? throw new InvalidDataException($"캐릭터 마스터가 없습니다: {character.CharacterId}");

        if (character.Level < 1 || character.ShardCount < 0 || character.CurrentStar < definition.BaseStar || character.CurrentStar > 5)
        {
            throw new InvalidDataException($"보유 캐릭터 오류: {character.CharacterId}");
        }

        int baseStar = definition.BaseStar;
        int currentStar = character.CurrentStar;

        var snapshot = new PlayerCharacterSnapshot(
            character.CharacterId,
            definition.Name,
            character.Level,
            baseStar,
            currentStar,
            character.ShardCount,
            CharacterGrowthRules.CalculateStat(definition.MaxHp, baseStar, currentStar),
            CharacterGrowthRules.CalculateStat(definition.PhysicalAttack, baseStar, currentStar),
            CharacterGrowthRules.CalculateStat(definition.MagicAttack, baseStar, currentStar),
            CharacterGrowthRules.CalculateStat(definition.PhysicalDefense, baseStar, currentStar),
            CharacterGrowthRules.CalculateStat(definition.MagicDefense, baseStar, currentStar));

        if (equipment is null || equipment.Length == 0)
            return snapshot;

        _ = EquipmentService.CreateLoadout(character, equipment);

        foreach (PlayerEquipment item in equipment.Where(x => x.EquippedCharacterId == character.CharacterId))
        {
            PlayerEquipmentSnapshot bonus = EquipmentService.CreateSnapshot(item);
            snapshot = snapshot with
            {
                MaxHp = checked(snapshot.MaxHp + bonus.MaxHp),
                PhysicalAttack = checked(snapshot.PhysicalAttack + bonus.PhysicalAttack),
                MagicAttack = checked(snapshot.MagicAttack + bonus.MagicAttack),
                PhysicalDefense = checked(snapshot.PhysicalDefense + bonus.PhysicalDefense),
                MagicDefense = checked(snapshot.MagicDefense + bonus.MagicDefense)
            };
        }

        return snapshot;
    }

    // 목록·승급·편성에서 캐릭터마다 별도 쿼리를 보내지 않고 착용 장비를 한 번에 읽는다.
    private static Task<PlayerEquipment[]> ReadEquippedAsync(GameDbContext db, Guid accountId, int[] characterIds, CancellationToken cancellationToken) => db.PlayerEquipment.AsNoTracking()
        .Where(x => x.AccountId == accountId && x.EquippedCharacterId.HasValue && characterIds.Contains(x.EquippedCharacterId.Value)).ToArrayAsync(cancellationToken);

    public async Task<CharacterAcquisitionResult> DrawAsync(Guid accountId, Guid drawId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (drawId == Guid.Empty)
            return new CharacterAcquisitionResult(ErrorCode.InvalidDrawRequest, null);

        return await AcquireAsync(accountId, drawId, CharacterAcquisitionType.Draw, null, cancellationToken);
    }

    // 교환 요청의 작업 ID와 대상 캐릭터를 검사한다.
    public async Task<CharacterAcquisitionResult> ExchangeAsync(Guid accountId, Guid exchangeId, int characterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (exchangeId == Guid.Empty || !CharacterDrawRules.IsExchangeCharacter(characterId))
        {
            return new CharacterAcquisitionResult(ErrorCode.InvalidExchangeRequest, null);
        }

        return await AcquireAsync(accountId, exchangeId, CharacterAcquisitionType.Exchange, characterId, cancellationToken);
    }

    // 하나의 트랜잭션으로 확정한다.
    private async Task<CharacterAcquisitionResult> AcquireAsync(Guid accountId, Guid operationId, CharacterAcquisitionType acquisitionType, int? selectedCharacterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        bool isDraw = acquisitionType == CharacterAcquisitionType.Draw;

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // 기존 승급과 같은 잠금 순서: 계정 → 지갑 → 보유 캐릭터.
        Account? account = await db.Accounts
            .FromSqlInterpolated($"""
            SELECT * FROM accounts WHERE id = {accountId} FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
            return new CharacterAcquisitionResult(ErrorCode.NotAuthenticated, null);

        CharacterAcquisition? previous = await db.CharacterAcquisitions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.AccountId == accountId && x.OperationId == operationId,
                cancellationToken);

        if (previous is not null)
        {
            if (previous.AcquisitionType != acquisitionType || (!isDraw && previous.CharacterId != selectedCharacterId))
            {
                return new CharacterAcquisitionResult(ErrorCode.AcquisitionRequestConflict, null);
            }

            return new CharacterAcquisitionResult(ErrorCode.None, CreateAcquisitionSnapshot(previous));
        }

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return new CharacterAcquisitionResult(ErrorCode.DungeonAlreadyInProgress, null);

        if (!account.StarterCharactersGranted)
            return new CharacterAcquisitionResult(ErrorCode.CharactersNotInitialized, null);

        PlayerWallet? wallet = await db.PlayerWallets
            .FromSqlInterpolated($"""
            SELECT * FROM player_wallets
            WHERE account_id = {accountId} FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken);

        if (isDraw)
        {
            if (wallet is null || wallet.Elif < CharacterDrawRules.DrawCost)
                return new CharacterAcquisitionResult(ErrorCode.NotEnoughElif, null);
        }
        else
        {
            if (wallet is null || wallet.DrawPoints < CharacterDrawRules.ExchangePointCost)
            {
                return new CharacterAcquisitionResult(ErrorCode.NotEnoughDrawPoints, null);
            }
        }

        // 최초 지급 목록과 별개로, 이번 뽑기의 고정 대상 세 종류를 검사한다.
        foreach (int id in new[] { 1001, 1002, 1003 })
            CharacterDrawRules.ValidateDefinition(CharacterCatalog.Find(id), id);

        int characterId = isDraw
            ? CharacterDrawRules.SelectCharacterId(RandomNumberGenerator.GetInt32(100))
            : selectedCharacterId
                ?? throw new InvalidOperationException("교환 대상이 없습니다.");

        CharacterDefinition definition = CharacterCatalog.Find(characterId) ?? throw new InvalidDataException($"캐릭터 마스터가 없습니다: {characterId}");

        PlayerCharacter? character = await db.PlayerCharacters
            .FromSqlInterpolated($"""
            SELECT * FROM player_characters
            WHERE account_id = {accountId} AND character_id = {characterId}
            FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken);

        bool isNew = character is null;
        long shardsGranted = 0;

        if (character is null)
        {
            character = new PlayerCharacter
            {
                AccountId = accountId,
                CharacterId = characterId,
                Level = 1,
                CurrentStar = definition.BaseStar,
                ShardCount = 0
            };

            db.PlayerCharacters.Add(character);
        }
        else
        {
            // 이미 보유한 행이 손상되었다면 차감하기 전에 예외로 중단한다.
            _ = CreateSnapshot(character);

            shardsGranted = CharacterDrawRules.GetDuplicateShards(definition.BaseStar);

            character.ShardCount = checked(character.ShardCount + shardsGranted);
        }

        long elifSpent = isDraw ? CharacterDrawRules.DrawCost : 0;
        long pointsGranted = isDraw ? CharacterDrawRules.PointsPerDraw : 0;
        long pointsSpent = isDraw ? 0 : CharacterDrawRules.ExchangePointCost;

        wallet.Elif -= elifSpent;

        wallet.DrawPoints = checked(wallet.DrawPoints + pointsGranted - pointsSpent);

        var acquisition = new CharacterAcquisition
        {
            AccountId = accountId,
            OperationId = operationId,
            AcquisitionType = acquisitionType,
            CharacterId = characterId,
            IsNew = isNew,
            ShardsGranted = shardsGranted,
            ElifSpent = elifSpent,
            DrawPointsGranted = pointsGranted,
            DrawPointsSpent = pointsSpent,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        db.CharacterAcquisitions.Add(acquisition);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new CharacterAcquisitionResult(ErrorCode.None, CreateAcquisitionSnapshot(acquisition));
    }

    // DB 엔터티에서 당시 결과만 꺼내 Orleans 전달용 자료형으로 바꾼다.
    private static CharacterAcquisitionSnapshot CreateAcquisitionSnapshot(CharacterAcquisition acquisition)
    {
        return new CharacterAcquisitionSnapshot(
            acquisition.OperationId,
            acquisition.CharacterId,
            acquisition.IsNew,
            acquisition.ShardsGranted,
            acquisition.ElifSpent,
            acquisition.DrawPointsGranted,
            acquisition.DrawPointsSpent);
    }

    // 저장된 편성을 조회한다. 캐릭터나 기본 편성을 새로 생성하지 않는다.
    public async Task<PlayerFormationResult> GetFormationAsync(Guid accountId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // 기존 등급 변경과 같은 계정 잠금을 사용해 조회 중 값이 섞이지 않도록 한다.
        Account? account = await db.Accounts
            .FromSqlInterpolated($"""
            SELECT * FROM accounts
            WHERE id = {accountId}
            FOR UPDATE
            """)
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
            return new PlayerFormationResult(ErrorCode.NotAuthenticated, null);

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return new PlayerFormationResult(ErrorCode.DungeonAlreadyInProgress, null);

        PlayerFormationResult result = await ReadFormationAsync(db, account, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    // 호출자가 계정을 잠근 DbContext를 전달한다. 전투 저장에서도 같은 편성 계산을 사용한다.
    internal static async Task<PlayerFormationResult> ReadFormationAsync(GameDbContext db, Account account, CancellationToken cancellationToken)
    {
        if (!account.StarterCharactersGranted)
            return new PlayerFormationResult(ErrorCode.CharactersNotInitialized, null);

        PlayerFormation? formation = await db.PlayerFormations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.AccountId == account.Id,
                cancellationToken);

        if (formation is null)
            return new PlayerFormationResult(ErrorCode.FormationNotSet, null);

        // 이 계정의 편성에 포함된 캐릭터만 읽는다.
        PlayerCharacter[] characters = await db.PlayerCharacters
            .AsNoTracking()
            .Where(x =>
                x.AccountId == account.Id &&
                (x.CharacterId == formation.MainCharacterId ||
                 x.CharacterId == formation.SubCharacter1Id ||
                 x.CharacterId == formation.SubCharacter2Id))
            .ToArrayAsync(cancellationToken);

        PlayerEquipment[] equipment = await ReadEquippedAsync(db, account.Id, characters.Select(x => x.CharacterId).ToArray(), cancellationToken);
        PlayerFormationSnapshot snapshot = CreateFormationSnapshot(formation, characters, equipment);

        return new PlayerFormationResult(ErrorCode.None, snapshot);
    }

    // 편성에 선택된 캐릭터의 현재 능력치로 전투용 최종 값을 계산한다.
    internal static PlayerFormationSnapshot CreateFormationSnapshot(PlayerFormation formation, PlayerCharacter[] characters, PlayerEquipment[]? equipment = null)
    {
        // 선택한 캐릭터가 실제 보유 목록에 있어야 한다.
        PlayerCharacterSnapshot FindSnapshot(int characterId)
        {
            PlayerCharacter character = characters.SingleOrDefault(x => x.AccountId == formation.AccountId && x.CharacterId == characterId)
                ?? throw new InvalidDataException($"편성이 참조하는 보유 캐릭터가 없습니다: {characterId}");

            return CreateSnapshot(character, equipment);
        }

        PlayerCharacterSnapshot main = FindSnapshot(formation.MainCharacterId);

        PlayerCharacterSnapshot? sub1 = formation.SubCharacter1Id is int sub1Id ? FindSnapshot(sub1Id) : null;

        PlayerCharacterSnapshot? sub2 = formation.SubCharacter2Id is int sub2Id ? FindSnapshot(sub2Id) : null;

        return new PlayerFormationSnapshot(
            formation.MainCharacterId,
            formation.SubCharacter1Id,
            formation.SubCharacter2Id,
            formation.Version,
            FormationRules.CalculateStat(
                main.MaxHp, sub1?.MaxHp ?? 0, sub2?.MaxHp ?? 0),
            FormationRules.CalculateStat(
                main.PhysicalAttack,
                sub1?.PhysicalAttack ?? 0,
                sub2?.PhysicalAttack ?? 0),
            FormationRules.CalculateStat(
                main.MagicAttack,
                sub1?.MagicAttack ?? 0,
                sub2?.MagicAttack ?? 0),
            FormationRules.CalculateStat(
                main.PhysicalDefense,
                sub1?.PhysicalDefense ?? 0,
                sub2?.PhysicalDefense ?? 0),
            FormationRules.CalculateStat(
                main.MagicDefense,
                sub1?.MagicDefense ?? 0,
                sub2?.MagicDefense ?? 0));
    }

    // 버전을 확인한 뒤 메인과 서브 캐릭터 선택을 한 번에 저장한다.
    public async Task<PlayerFormationResult> SetFormationAsync(Guid accountId, int mainCharacterId, int? subCharacter1Id, int? subCharacter2Id, long expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (mainCharacterId <= 0 || subCharacter1Id is <= 0 || subCharacter2Id is <= 0 || expectedVersion < 0)
            return new PlayerFormationResult(ErrorCode.InvalidFormationRequest, null);

        // 빈 서브 두 칸은 중복으로 취급하지 않는다.
        if (mainCharacterId == subCharacter1Id || mainCharacterId == subCharacter2Id || (subCharacter1Id.HasValue && subCharacter1Id == subCharacter2Id))
        {
            return new PlayerFormationResult(ErrorCode.InvalidFormationRequest, null);
        }

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // 조회·등급 변경과 같은 계정 잠금을 사용한다.
        Account? account = await db.Accounts
            .FromSqlInterpolated($""" SELECT * FROM accounts WHERE id = {accountId} FOR UPDATE """)
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
            return new PlayerFormationResult(ErrorCode.NotAuthenticated, null);

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return new PlayerFormationResult(ErrorCode.DungeonAlreadyInProgress, null);

        if (!account.StarterCharactersGranted)
            return new PlayerFormationResult(ErrorCode.CharactersNotInitialized, null);

        // 이 엔터티는 수정해서 저장하므로 AsNoTracking을 사용하지 않는다.
        PlayerFormation? formation = await db.PlayerFormations.SingleOrDefaultAsync(x => x.AccountId == accountId, cancellationToken);

        // 미편성 상태의 버전은 0으로 비교한다.
        if ((formation?.Version ?? 0) != expectedVersion)
            return new PlayerFormationResult(ErrorCode.FormationVersionMismatch, null);

        List<int> characterIds = [mainCharacterId];

        if (subCharacter1Id is int sub1Id)
            characterIds.Add(sub1Id);

        if (subCharacter2Id is int sub2Id)
            characterIds.Add(sub2Id);

        foreach (int characterId in characterIds)
        {
            if (CharacterCatalog.Find(characterId) is null)
                return new PlayerFormationResult(ErrorCode.CharacterNotFound, null);
        }

        PlayerCharacter[] characters = await db.PlayerCharacters
            .AsNoTracking()
            .Where(x => x.AccountId == accountId && characterIds.Contains(x.CharacterId))
            .ToArrayAsync(cancellationToken);

        // 중복 ID를 이미 거부했으므로 개수가 다르면 미보유 캐릭터가 포함된 것이다.
        if (characters.Length != characterIds.Count)
            return new PlayerFormationResult(ErrorCode.CharacterNotOwned, null);

        if (formation is null)
        {
            formation = new PlayerFormation
            {
                AccountId = accountId,
                Version = 1
            };

            db.PlayerFormations.Add(formation);
        }
        else if (formation.MainCharacterId != mainCharacterId ||
                 formation.SubCharacter1Id != subCharacter1Id ||
                 formation.SubCharacter2Id != subCharacter2Id)
        {
            // 실제 선택이 달라졌을 때만 버전을 증가시킨다.
            formation.Version = checked(formation.Version + 1);
        }

        formation.MainCharacterId = mainCharacterId;
        formation.SubCharacter1Id = subCharacter1Id;
        formation.SubCharacter2Id = subCharacter2Id;

        // 캐릭터 데이터 검증과 능력치 계산도 저장을 확정하기 전에 수행한다.
        PlayerEquipment[] equipment = await ReadEquippedAsync(db, accountId, characters.Select(x => x.CharacterId).ToArray(), cancellationToken);
        PlayerFormationSnapshot snapshot = CreateFormationSnapshot(formation, characters, equipment);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new PlayerFormationResult(ErrorCode.None, snapshot);
    }
}
