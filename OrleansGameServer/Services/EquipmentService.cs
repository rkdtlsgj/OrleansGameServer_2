using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

public sealed partial class EquipmentService
{
    internal const int PageSize = 50;
    private readonly IDbContextFactory<GameDbContext> _dbContextFactory;

    public EquipmentService(IDbContextFactory<GameDbContext> dbContextFactory)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        _dbContextFactory = dbContextFactory;
    }

    // 페이지와 무관하게 모든 캐릭터의 장착 상태를 함께 읽어 숨겨진 장비를 해제하지 않게 한다.
    public async Task<PlayerEquipmentResult> GetAsync(Guid accountId, Guid? afterEquipmentId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (afterEquipmentId == Guid.Empty)
            return new(ErrorCode.InvalidEquipmentRequest, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Account? account = await StageService.LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new(ErrorCode.NotAuthenticated, null);

        if (!account.StarterCharactersGranted)
            return new(ErrorCode.CharactersNotInitialized, null);

        // UUID 비교는 PostgreSQL 정렬 규칙을 사용한다. 커서는 항상 인증 계정 조건 안에서만 사용한다.
        IQueryable<PlayerEquipment> query = afterEquipmentId is Guid after
            ? db.PlayerEquipment.FromSqlInterpolated($"SELECT * FROM player_equipment WHERE account_id = {accountId} AND equipment_id > {after}")
            : db.PlayerEquipment.Where(x => x.AccountId == accountId);
        PlayerEquipment[] page = await query.AsNoTracking().Where(x => !x.IsDisposed).OrderBy(x => x.EquipmentId).Take(PageSize + 1).ToArrayAsync(cancellationToken);
        long total = await db.PlayerEquipment.LongCountAsync(x => x.AccountId == accountId && !x.IsDisposed, cancellationToken);
        long stones = await db.PlayerWallets.Where(x => x.AccountId == accountId).Select(x => x.EnhancementStones).SingleOrDefaultAsync(cancellationToken);
        PlayerCharacter[] characters = await db.PlayerCharacters.AsNoTracking().Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(cancellationToken);
        PlayerEquipment[] equipped = await db.PlayerEquipment.AsNoTracking().Where(x => x.AccountId == accountId && x.EquippedCharacterId != null).ToArrayAsync(cancellationToken);
        PlayerEquipmentSnapshot[] items = page.Take(PageSize).Select(CreateSnapshot).ToArray();
        PlayerCharacterEquipmentSnapshot[] loadouts = characters.Select(character => CreateLoadout(character, equipped)).ToArray();
        PlayerDungeonEquipmentRewardSnapshot[] rewards = DungeonCatalog.All.Where(x => x.EquipmentDefinitionId.HasValue).OrderBy(x => x.Id).Select(dungeon =>
        {
            EquipmentDefinition definition = EquipmentCatalog.Find(dungeon.EquipmentDefinitionId!.Value)
                ?? throw new InvalidDataException("던전 보상 장비 정의가 없습니다.");
            return new PlayerDungeonEquipmentRewardSnapshot(dungeon.Id, definition.Id, definition.Name);
        }).ToArray();
        Guid? next = page.Length > PageSize ? items[^1].EquipmentId : null;

        await transaction.CommitAsync(cancellationToken);
        return new(ErrorCode.None, new(items, loadouts, next, total, rewards) { EnhancementStones = stones });
    }

    // 계정 잠금 안에서 전체 두 슬롯을 교체한다. 오래된 요청은 최신 구성을 덮어쓰지 못한다.
    public async Task<PlayerCharacterEquipmentResult> SetAsync(Guid accountId, int characterId, Guid? weaponEquipmentId, Guid? armorEquipmentId, long expectedVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (characterId <= 0 || expectedVersion < 0 || weaponEquipmentId == Guid.Empty || armorEquipmentId == Guid.Empty || (weaponEquipmentId.HasValue && weaponEquipmentId == armorEquipmentId))
            return new(ErrorCode.InvalidEquipmentRequest, null);

        if (CharacterCatalog.Find(characterId) is null)
            return new(ErrorCode.CharacterNotFound, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Account? account = await StageService.LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new(ErrorCode.NotAuthenticated, null);

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return new(ErrorCode.DungeonAlreadyInProgress, null);

        if (!account.StarterCharactersGranted)
            return new(ErrorCode.CharactersNotInitialized, null);

        PlayerCharacter? character = await db.PlayerCharacters.SingleOrDefaultAsync(x => x.AccountId == accountId && x.CharacterId == characterId, cancellationToken);

        if (character is null)
            return new(ErrorCode.CharacterNotOwned, null);

        if (character.EquipmentVersion != expectedVersion)
            return new(ErrorCode.EquipmentVersionMismatch, null);

        PlayerEquipment[] equipment = await db.PlayerEquipment.Where(x => x.AccountId == accountId && !x.IsDisposed &&
            (x.EquippedCharacterId == characterId || x.EquipmentId == weaponEquipmentId || x.EquipmentId == armorEquipmentId)).ToArrayAsync(cancellationToken);
        List<PlayerEquipment> selected = [];

        foreach ((Guid? id, EquipmentSlot slot) in new[] { (weaponEquipmentId, EquipmentSlot.Weapon), (armorEquipmentId, EquipmentSlot.Armor) })
        {
            if (id is not Guid equipmentId)
                continue;

            PlayerEquipment? item = equipment.SingleOrDefault(x => x.EquipmentId == equipmentId);

            if (item is null)
                return new(ErrorCode.EquipmentNotOwned, null);

            if (item.Slot != slot)
                return new(ErrorCode.EquipmentSlotMismatch, null);

            if (item.EquippedCharacterId is int owner && owner != characterId)
                return new(ErrorCode.EquipmentAlreadyEquipped, null);

            _ = CreateSnapshot(item);
            selected.Add(item);
        }

        PlayerCharacterEquipmentSnapshot current = CreateLoadout(character, equipment);

        if (current.WeaponEquipmentId == weaponEquipmentId && current.ArmorEquipmentId == armorEquipmentId)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(ErrorCode.None, current);
        }

        long nextVersion = checked(character.EquipmentVersion + 1);

        // 같은 슬롯의 새 장비가 먼저 UPDATE되어 유일 인덱스와 충돌하지 않도록 해제를 먼저 저장한다.
        // 두 SaveChanges 모두 하나의 트랜잭션에 속하므로 후반 저장 실패 시 해제도 롤백된다.
        foreach (PlayerEquipment item in equipment.Where(x => x.EquippedCharacterId == characterId))
            item.EquippedCharacterId = null;

        await db.SaveChangesAsync(cancellationToken);

        foreach (PlayerEquipment item in selected)
            item.EquippedCharacterId = characterId;

        character.EquipmentVersion = nextVersion;
        _ = CharacterService.CreateSnapshot(character, selected.ToArray());
        PlayerCharacterEquipmentSnapshot changed = CreateLoadout(character, selected);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(ErrorCode.None, changed);
    }

    internal static PlayerEquipmentSnapshot CreateSnapshot(PlayerEquipment equipment)
    {
        EquipmentDefinition definition = EquipmentCatalog.Find(equipment.DefinitionId)
            ?? throw new InvalidDataException($"장비 정의가 없습니다: {equipment.DefinitionId}");

        if (definition.Slot != equipment.Slot)
            throw new InvalidDataException("장비 정의와 저장된 슬롯이 다릅니다.");

        int level = equipment.EnhancementLevel;

        if (equipment.IsDisposed || level is < 0 or > EquipmentGrowth.MaxLevel)
            throw new InvalidDataException("사용할 수 없는 장비이거나 강화 단계가 잘못되었습니다.");

        int attack = equipment.Slot == EquipmentSlot.Weapon ? level * EquipmentGrowth.AttackPerLevel : 0;
        int hp = equipment.Slot == EquipmentSlot.Armor ? level * EquipmentGrowth.HpPerLevel : 0;
        int defense = equipment.Slot == EquipmentSlot.Armor ? level * EquipmentGrowth.DefensePerLevel : 0;

        checked
        {
            return new(equipment.EquipmentId, definition.Id, definition.Name, definition.Slot, definition.MaxHp + hp,
                definition.PhysicalAttack + attack, definition.MagicAttack + attack, definition.PhysicalDefense + defense,
                definition.MagicDefense + defense, equipment.EquippedCharacterId) { EnhancementLevel = level };
        }
    }

    internal static PlayerCharacterEquipmentSnapshot CreateLoadout(PlayerCharacter character, IEnumerable<PlayerEquipment> equipment)
    {
        Guid? weapon = null;
        Guid? armor = null;

        foreach (PlayerEquipment item in equipment.Where(x => x.EquippedCharacterId == character.CharacterId))
        {
            if (item.AccountId != character.AccountId || item.EquipmentId == Guid.Empty)
                throw new InvalidDataException("장착 장비의 소유 정보가 잘못되었습니다.");

            if (item.Slot == EquipmentSlot.Weapon && weapon is null)
                weapon = item.EquipmentId;
            else if (item.Slot == EquipmentSlot.Armor && armor is null)
                armor = item.EquipmentId;
            else
                throw new InvalidDataException("캐릭터 장비 슬롯이 중복되었거나 잘못되었습니다.");
        }

        if (character.EquipmentVersion < 0)
            throw new InvalidDataException("캐릭터 장비 버전이 잘못되었습니다.");

        return new(character.CharacterId, weapon, armor, character.EquipmentVersion);
    }
}
