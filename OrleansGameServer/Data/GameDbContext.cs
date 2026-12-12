using Microsoft.EntityFrameworkCore;

namespace OrleansGameServer.Data;


public class GameDbContext(DbContextOptions<GameDbContext> options) : DbContext(options)
{
    internal DbSet<Account> Accounts => Set<Account>();
    internal DbSet<PlayerWallet> PlayerWallets => Set<PlayerWallet>();

    internal DbSet<PlayerCharacter> PlayerCharacters => Set<PlayerCharacter>();

    internal DbSet<CharacterAcquisition> CharacterAcquisitions => Set<CharacterAcquisition>();

    internal DbSet<PlayerFormation> PlayerFormations => Set<PlayerFormation>();

    internal DbSet<PlayerStageProgress> PlayerStageProgresses => Set<PlayerStageProgress>();
    internal DbSet<StageBattle> StageBattles => Set<StageBattle>();
    internal DbSet<FieldHuntProgress> FieldHuntProgresses => Set<FieldHuntProgress>();
    internal DbSet<FieldHuntClearReceipt> FieldHuntClearReceipts => Set<FieldHuntClearReceipt>();

    internal DbSet<DungeonRun> DungeonRuns => Set<DungeonRun>();
    internal DbSet<PlayerEquipment> PlayerEquipment => Set<PlayerEquipment>();
    internal DbSet<EquipmentOperation> EquipmentOperations => Set<EquipmentOperation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var account = modelBuilder.Entity<Account>();

        account.ToTable("accounts");

        account.HasKey(x => x.Id).HasName("pk_accounts");

        account.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();

        account.Property(x => x.UserName).HasColumnName("username").HasMaxLength(20).IsRequired();

        account.Property(x => x.NormalizedUserName).HasColumnName("normalized_user_name").HasMaxLength(20).IsRequired();

        account.Property(x => x.PasswordHash).HasColumnName("password_hash").HasMaxLength(512).IsRequired();

        account.Property(x => x.StarterCharactersGranted).HasColumnName("starter_characters_granted").HasDefaultValue(false);

        account.HasIndex(x=>x.NormalizedUserName).IsUnique().HasDatabaseName("ux_accounts_normalized_user_name");

        var wallet = modelBuilder.Entity<PlayerWallet>();
        wallet.ToTable("player_wallets", table => table.HasCheckConstraint(
            "ck_player_wallets_non_negative", "gold >= 0 AND elif >= 0 AND star_candy >= 0 AND dungeon_ticket >= 0 AND draw_points >= 0 AND enhancement_stones >= 0"));
        wallet.HasKey(x => x.AccountId).HasName("pk_player_wallets");
        wallet.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        wallet.Property(x => x.Gold).HasColumnName("gold");
        wallet.Property(x => x.EnhancementStones).HasColumnName("enhancement_stones").HasDefaultValue(0L);
        wallet.Property(x => x.Elif).HasColumnName("elif");
        wallet.Property(x => x.DrawPoints)
            .HasColumnName("draw_points")
            .HasDefaultValue(0L);
        wallet.Property(x => x.StarCandy).HasColumnName("star_candy");
        wallet.Property(x => x.DungeonTicket).HasColumnName("dungeon_ticket");

        wallet.Property(x => x.StarCandyRechargeBaseUtc)
            .HasColumnName("star_candy_recharge_base_utc")
            .HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        wallet.Property(x => x.DungeonTicketResetAtUtc)
            .HasColumnName("dungeon_ticket_reset_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        wallet.HasOne<Account>().WithOne().HasForeignKey<PlayerWallet>(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_player_wallets_accounts");

        var character = modelBuilder.Entity<PlayerCharacter>();

        character.ToTable("player_characters", table =>
            table.HasCheckConstraint(
                "ck_player_characters_valid",
                "character_id > 0 AND level >= 1 " +
                "AND current_star BETWEEN 1 AND 5 AND shard_count >= 0 AND equipment_version >= 0"));

        character.HasKey(x => new { x.AccountId, x.CharacterId }).HasName("pk_player_characters");

        character.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();

        character.Property(x => x.CharacterId).HasColumnName("character_id").ValueGeneratedNever();

        character.Property(x => x.Level).HasColumnName("level");

        character.Property(x => x.CurrentStar).HasColumnName("current_star");

        character.Property(x => x.ShardCount).HasColumnName("shard_count");
        character.Property(x => x.EquipmentVersion).HasColumnName("equipment_version").HasDefaultValue(0L);

        character.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_player_characters_accounts");

        var acquisition = modelBuilder.Entity<CharacterAcquisition>();

        acquisition.ToTable("character_acquisitions", table =>
            table.HasCheckConstraint(
                "ck_character_acquisitions_valid",
                "operation_id <> '00000000-0000-0000-0000-000000000000'::uuid " +
                "AND character_id > 0 " +
                "AND ((is_new AND shards_granted = 0) " +
                "OR (NOT is_new AND shards_granted > 0)) " +
                "AND ((acquisition_type = 1 AND elif_spent > 0 " +
                "AND draw_points_granted > 0 AND draw_points_spent = 0) " +
                "OR (acquisition_type = 2 AND elif_spent = 0 " +
                "AND draw_points_granted = 0 AND draw_points_spent > 0))"));

        acquisition.HasKey(x => new { x.AccountId, x.OperationId })
            .HasName("pk_character_acquisitions");

        acquisition.Property(x => x.AccountId)
            .HasColumnName("account_id").ValueGeneratedNever();

        acquisition.Property(x => x.OperationId)
            .HasColumnName("operation_id").ValueGeneratedNever();

        acquisition.Property(x => x.AcquisitionType)
            .HasColumnName("acquisition_type").HasConversion<int>();

        acquisition.Property(x => x.CharacterId).HasColumnName("character_id");
        acquisition.Property(x => x.IsNew).HasColumnName("is_new");
        acquisition.Property(x => x.ShardsGranted).HasColumnName("shards_granted");
        acquisition.Property(x => x.ElifSpent).HasColumnName("elif_spent");
        acquisition.Property(x => x.DrawPointsGranted).HasColumnName("draw_points_granted");
        acquisition.Property(x => x.DrawPointsSpent).HasColumnName("draw_points_spent");

        acquisition.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .HasColumnType("timestamp with time zone");

        acquisition.HasOne<Account>().WithMany()
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_character_acquisitions_accounts");

        var formation = modelBuilder.Entity<PlayerFormation>();

        formation.ToTable("player_formations", table =>
            table.HasCheckConstraint(
                "ck_player_formations_valid",
                "main_character_id > 0 AND version >= 1 " +
                "AND (sub_character_1_id IS NULL OR sub_character_1_id > 0) " +
                "AND (sub_character_2_id IS NULL OR sub_character_2_id > 0) " +
                "AND (sub_character_1_id IS NULL OR main_character_id <> sub_character_1_id) " +
                "AND (sub_character_2_id IS NULL OR main_character_id <> sub_character_2_id) " +
                "AND (sub_character_1_id IS NULL OR sub_character_2_id IS NULL " +
                "OR sub_character_1_id <> sub_character_2_id)"));

        formation.HasKey(x => x.AccountId).HasName("pk_player_formations");

        formation.Property(x => x.AccountId)
            .HasColumnName("account_id").ValueGeneratedNever();
        formation.Property(x => x.MainCharacterId).HasColumnName("main_character_id");
        formation.Property(x => x.SubCharacter1Id).HasColumnName("sub_character_1_id");
        formation.Property(x => x.SubCharacter2Id).HasColumnName("sub_character_2_id");
        formation.Property(x => x.Version).HasColumnName("version");

        formation.HasOne<Account>().WithOne()
            .HasForeignKey<PlayerFormation>(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_player_formations_accounts");

        // 캐릭터 ID뿐 아니라 계정 ID도 함께 검사해 다른 계정의 보유 캐릭터를 참조하지 못하게 한다.
        formation.HasOne<PlayerCharacter>().WithMany()
            .HasForeignKey(x => new { x.AccountId, x.MainCharacterId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_player_formations_main_characters");

        formation.HasOne<PlayerCharacter>().WithMany()
            .HasForeignKey(x => new { x.AccountId, x.SubCharacter1Id })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_player_formations_sub1_characters");

        formation.HasOne<PlayerCharacter>().WithMany()
            .HasForeignKey(x => new { x.AccountId, x.SubCharacter2Id })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_player_formations_sub2_characters");

        var progress = modelBuilder.Entity<PlayerStageProgress>();
        progress.ToTable("player_stage_progress", table => table.HasCheckConstraint("ck_player_stage_progress_valid", "highest_cleared_stage_id >= 0"));
        progress.HasKey(x => x.AccountId).HasName("pk_player_stage_progress");
        progress.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        progress.Property(x => x.HighestClearedStageId).HasColumnName("highest_cleared_stage_id").HasDefaultValue(0);
        progress.Property(x => x.NextBattleAtUtc).HasColumnName("next_battle_at_utc").HasColumnType("timestamp with time zone").HasDefaultValue(DateTimeOffset.UnixEpoch);
        progress.HasOne<Account>().WithOne().HasForeignKey<PlayerStageProgress>(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_player_stage_progress_accounts");

        var stageBattle = modelBuilder.Entity<StageBattle>();
        stageBattle.ToTable("stage_battles", table => table.HasCheckConstraint(
            "ck_stage_battles_valid",
            "operation_id <> '00000000-0000-0000-0000-000000000000'::uuid " +
            "AND stage_id > 0 AND monster_id > 0 AND rounds BETWEEN 1 AND 100 " +
            "AND player_hp >= 0 AND enemy_hp >= 0 AND gold_granted >= 0 AND elif_granted >= 0 " +
            "AND highest_cleared_stage_id >= 0 AND next_battle_at_utc > created_at_utc " +
            "AND ((outcome = 1 AND player_hp > 0 AND enemy_hp = 0 AND highest_cleared_stage_id >= stage_id) " +
            "OR (outcome = 2 AND player_hp = 0 AND enemy_hp > 0) " +
            "OR (outcome = 3 AND rounds = 100 AND player_hp > 0 AND enemy_hp > 0)) " +
            "AND (outcome = 1 OR (gold_granted = 0 AND elif_granted = 0 AND NOT is_first_clear)) " +
            "AND (NOT is_first_clear OR (outcome = 1 AND highest_cleared_stage_id = stage_id)) " +
            "AND (is_first_clear OR elif_granted = 0)"));
        stageBattle.HasKey(x => new { x.AccountId, x.OperationId }).HasName("pk_stage_battles");
        stageBattle.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        stageBattle.Property(x => x.OperationId).HasColumnName("operation_id").ValueGeneratedNever();
        stageBattle.Property(x => x.StageId).HasColumnName("stage_id");
        stageBattle.Property(x => x.MonsterId).HasColumnName("monster_id");
        stageBattle.Property(x => x.Outcome).HasColumnName("outcome").HasConversion<int>();
        stageBattle.Property(x => x.Rounds).HasColumnName("rounds");
        stageBattle.Property(x => x.PlayerHp).HasColumnName("player_hp");
        stageBattle.Property(x => x.EnemyHp).HasColumnName("enemy_hp");
        stageBattle.Property(x => x.IsFirstClear).HasColumnName("is_first_clear");
        stageBattle.Property(x => x.GoldGranted).HasColumnName("gold_granted");
        stageBattle.Property(x => x.ElifGranted).HasColumnName("elif_granted");
        stageBattle.Property(x => x.HighestClearedStageId).HasColumnName("highest_cleared_stage_id");
        stageBattle.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        stageBattle.Property(x => x.NextBattleAtUtc).HasColumnName("next_battle_at_utc").HasColumnType("timestamp with time zone");
        stageBattle.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_stage_battles_accounts");

        // 첫 클리어 기록에만 계정·스테이지 중복을 금지한다.
        stageBattle.HasIndex(x => new { x.AccountId, x.StageId }).IsUnique().HasFilter("is_first_clear")
            .HasDatabaseName("ux_stage_battles_first_clear");

        var fieldProgress = modelBuilder.Entity<FieldHuntProgress>();
        fieldProgress.ToTable("field_hunt_progress", table => table.HasCheckConstraint(
            "ck_field_hunt_progress_valid", "highest_cleared_stage_id BETWEEN 0 AND 10"));
        fieldProgress.HasKey(x => x.AccountId).HasName("pk_field_hunt_progress");
        fieldProgress.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        fieldProgress.Property(x => x.HighestClearedStageId).HasColumnName("highest_cleared_stage_id");
        fieldProgress.HasOne<Account>().WithOne().HasForeignKey<FieldHuntProgress>(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_field_hunt_progress_accounts");

        var receipt = modelBuilder.Entity<FieldHuntClearReceipt>();
        receipt.ToTable("field_hunt_clear_receipts", table => table.HasCheckConstraint("ck_field_hunt_clear_receipts_valid", """
            hunt_id <> '00000000-0000-0000-0000-000000000000'::uuid AND attempt_number > 0
            AND stage_id BETWEEN 1 AND 10 AND highest_cleared_stage_id BETWEEN stage_id AND 10
            AND player_hp > 0 AND player_max_hp >= player_hp AND player_position_mm >= 0
            AND gold_granted >= 0 AND elif_granted >= 0
            AND (NOT is_first_clear OR highest_cleared_stage_id = stage_id)
            AND (is_first_clear OR elif_granted = 0)
            """));
        receipt.HasKey(x => new { x.AccountId, x.HuntId, x.AttemptNumber }).HasName("pk_field_hunt_clear_receipts");
        receipt.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        receipt.Property(x => x.HuntId).HasColumnName("hunt_id").ValueGeneratedNever();
        receipt.Property(x => x.AttemptNumber).HasColumnName("attempt_number").ValueGeneratedNever();
        receipt.Property(x => x.StageId).HasColumnName("stage_id");
        receipt.Property(x => x.StageName).HasColumnName("stage_name");
        receipt.Property(x => x.PlayerHp).HasColumnName("player_hp");
        receipt.Property(x => x.PlayerMaxHp).HasColumnName("player_max_hp");
        receipt.Property(x => x.PlayerPositionMm).HasColumnName("player_position_mm");
        receipt.Property(x => x.IsFirstClear).HasColumnName("is_first_clear");
        receipt.Property(x => x.GoldGranted).HasColumnName("gold_granted");
        receipt.Property(x => x.ElifGranted).HasColumnName("elif_granted");
        receipt.Property(x => x.HighestClearedStageId).HasColumnName("highest_cleared_stage_id");
        receipt.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_field_hunt_clear_receipts_accounts");
        receipt.HasIndex(x => new { x.AccountId, x.StageId }).IsUnique().HasFilter("is_first_clear")
            .HasDatabaseName("ux_field_hunt_clear_receipts_first_clear");

        var run = modelBuilder.Entity<DungeonRun>();
        run.ToTable("dungeon_runs", table => table.HasCheckConstraint("ck_dungeon_runs_valid", """
    account_id <> '00000000-0000-0000-0000-000000000000'::uuid
    AND run_id <> '00000000-0000-0000-0000-000000000000'::uuid
    AND connection_id <> '00000000-0000-0000-0000-000000000000'::uuid
    AND dungeon_id > 0
    AND (equipment_definition_id IS NULL OR equipment_definition_id > 0)
    AND (
        (
            status IN (1, 2, 3)
            AND (
                (star_candy_paid > 0 AND tickets_paid = 0)
                OR (star_candy_paid = 0 AND tickets_paid > 0)
            )
            AND gold_on_clear >= 0
            AND elif_on_clear >= 0
            AND (gold_on_clear > 0 OR elif_on_clear > 0)
        )
        OR (
            status = 4
            AND star_candy_paid = 0
            AND tickets_paid = 0
            AND gold_on_clear = 0
            AND elif_on_clear = 0
            AND equipment_definition_id IS NULL
        )
    )
    """));

        run.HasKey(x => new { x.AccountId, x.RunId }).HasName("pk_dungeon_runs");
        run.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        run.Property(x => x.RunId).HasColumnName("run_id").ValueGeneratedNever();
        run.Property(x => x.ConnectionId).HasColumnName("connection_id");
        run.Property(x => x.DungeonId).HasColumnName("dungeon_id");
        run.Property(x => x.StarCandyPaid).HasColumnName("star_candy_paid");
        run.Property(x => x.TicketsPaid).HasColumnName("tickets_paid");
        run.Property(x => x.GoldOnClear).HasColumnName("gold_on_clear");
        run.Property(x => x.ElifOnClear).HasColumnName("elif_on_clear");
        run.Property(x => x.EquipmentDefinitionId).HasColumnName("equipment_definition_id");
        run.Property(x => x.Status).HasColumnName("status").HasConversion<int>();
        run.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_dungeon_runs_accounts");
        // InProgress(1)인 행만 유일해야 하므로 이전에 종료된 기록은 보관할 수 있다.
        run.HasIndex(x => x.AccountId).IsUnique().HasFilter("status = 1").HasDatabaseName("ux_dungeon_runs_active_account");

        var equipment = modelBuilder.Entity<PlayerEquipment>();
        equipment.ToTable("player_equipment", table => table.HasCheckConstraint("ck_player_equipment_valid", """
            equipment_id <> '00000000-0000-0000-0000-000000000000'::uuid
            AND source_run_id <> '00000000-0000-0000-0000-000000000000'::uuid
            AND definition_id > 0 AND slot IN (1, 2)
            AND (equipped_character_id IS NULL OR equipped_character_id > 0)
            AND enhancement_level BETWEEN 0 AND 10
            AND (NOT is_disposed OR equipped_character_id IS NULL)
            """));
        equipment.HasKey(x => new { x.AccountId, x.EquipmentId }).HasName("pk_player_equipment");
        equipment.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        equipment.Property(x => x.EquipmentId).HasColumnName("equipment_id").ValueGeneratedNever();
        equipment.Property(x => x.DefinitionId).HasColumnName("definition_id");
        equipment.Property(x => x.Slot).HasColumnName("slot").HasConversion<int>();
        equipment.Property(x => x.SourceRunId).HasColumnName("source_run_id");
        equipment.Property(x => x.EquippedCharacterId).HasColumnName("equipped_character_id");
        equipment.Property(x => x.EnhancementLevel).HasColumnName("enhancement_level").HasDefaultValue(0);
        equipment.Property(x => x.IsDisposed).HasColumnName("is_disposed").HasDefaultValue(false);
        equipment.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_player_equipment_accounts");
        equipment.HasOne<DungeonRun>().WithMany().HasForeignKey(x => new { x.AccountId, x.SourceRunId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_player_equipment_source_runs");
        equipment.HasOne<PlayerCharacter>().WithMany().HasForeignKey(x => new { x.AccountId, x.EquippedCharacterId })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_player_equipment_characters");
        equipment.HasIndex(x => new { x.AccountId, x.SourceRunId }).IsUnique().HasDatabaseName("ux_player_equipment_source_run");
        equipment.HasIndex(x => new { x.AccountId, x.EquippedCharacterId, x.Slot }).IsUnique()
            .HasFilter("equipped_character_id IS NOT NULL").HasDatabaseName("ux_player_equipment_character_slot");
        equipment.HasIndex(x => new { x.AccountId, x.EquipmentId }).HasFilter("NOT is_disposed").HasDatabaseName("ix_player_equipment_inventory");

        var operation = modelBuilder.Entity<EquipmentOperation>();
        operation.ToTable("equipment_operations", table => table.HasCheckConstraint("ck_equipment_operations_valid", """
            operation_id <> '00000000-0000-0000-0000-000000000000'::uuid
            AND cardinality(equipment_ids) BETWEEN 1 AND 50
            AND cardinality(equipment_ids) = cardinality(expected_levels)
            AND 0 <= ALL(expected_levels) AND 10 >= ALL(expected_levels)
            AND ((action = 1 AND gold_delta = 0 AND stone_delta > 0 AND new_level IS NULL)
              OR (action = 2 AND gold_delta > 0 AND stone_delta = 0 AND new_level IS NULL)
              OR (action = 3 AND cardinality(equipment_ids) = 1 AND gold_delta < 0 AND stone_delta < 0
                  AND new_level IS NOT NULL AND new_level BETWEEN 1 AND 10 AND new_level = expected_levels[1] + 1))
            """));
        operation.HasKey(x => new { x.AccountId, x.OperationId }).HasName("pk_equipment_operations");
        operation.Property(x => x.AccountId).HasColumnName("account_id").ValueGeneratedNever();
        operation.Property(x => x.OperationId).HasColumnName("operation_id").ValueGeneratedNever();
        operation.Property(x => x.Action).HasColumnName("action").HasConversion<int>();
        operation.Property(x => x.EquipmentIds).HasColumnName("equipment_ids");
        operation.Property(x => x.ExpectedLevels).HasColumnName("expected_levels");
        operation.Property(x => x.GoldDelta).HasColumnName("gold_delta");
        operation.Property(x => x.StoneDelta).HasColumnName("stone_delta");
        operation.Property(x => x.NewLevel).HasColumnName("new_level");
        operation.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        operation.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_equipment_operations_accounts");
    }
}
