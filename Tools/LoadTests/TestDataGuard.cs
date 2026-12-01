using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using OrleansGameServer.Common.Protocol;
using StackExchange.Redis;

namespace OrleansGameServer.LoadTests;

// 새로 예약한 부하 계정만 검증·정리한다. 기존 DB 행이나 Redis 키는 초기화하지 않는다.
internal sealed class TestDataGuard : IAsyncDisposable
{
    private static readonly string[] ChildTables = ["field_hunt_clear_receipts", "field_hunt_progress", "dungeon_runs", "stage_battles", "player_stage_progress", "character_acquisitions", "player_formations", "player_characters", "player_wallets"];
    private static readonly string[] Tables = ["accounts", .. ChildTables, "__EFMigrationsHistory"];
    private static readonly string[] RequiredMigrations = ["20260830012309_InitialAccounts", "20260915114342_AddPlayerWallets", "20260929041316_AddWalletRechargeTimes", "20260929073935_AddPlayerCharacters", "20261006133858_AddCharacterAcquisitions", "20261026061829_AddPlayerFormations", "20261103100028_AddStageProgressAndBattles", "20261105053718_AddDungeonRuns", "20261111032849_AllowCanceledDungeonRuns", "20261117043903_AddFieldHuntClearReceipts"];
    private readonly NpgsqlConnection _connection;
    private readonly string[] _names;
    private readonly string[] _normalizedNames;
    private readonly Dictionary<string, Guid> _owned = [];
    private readonly HashSet<Guid> _existingAccounts = [];
    private Dictionary<string, TableSnapshot>? _baseline;
    private ConnectionMultiplexer? _redis;
    private long _preparedAtMs;

    internal int VerifiedAccountCount { get; private set; }
    internal int ClearReceiptCount { get; private set; }
    internal bool CleanupSucceeded { get; private set; }

    internal TestDataGuard(string postgresConnectionString, string[] names)
    {
        if (!IsAllowedPostgres(postgresConnectionString))
            throw new ArgumentException("로컬 orleans_game_test 연결만 허용합니다.", nameof(postgresConnectionString));

        if (!IsAllowedNames(names))
            throw new ArgumentException("한 실행의 load_ 임시 이름 1~160개가 필요합니다.", nameof(names));

        _connection = new NpgsqlConnection(NormalizePostgres(postgresConnectionString));
        _names = (string[])names.Clone();
        _normalizedNames = _names.Select(name => name.ToUpperInvariant()).ToArray();
    }

    internal static bool IsAllowedPostgres(string value)
    {
        try
        {
            var options = new NpgsqlConnectionStringBuilder(value);
            return options.Database == "orleans_game_test" && options.Host is "localhost" or "127.0.0.1" or "::1" &&
                options.SearchPath is null or "" or "public" && string.IsNullOrEmpty(options.Options);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static string NormalizePostgres(string value)
    {
        if (!IsAllowedPostgres(value))
            throw new ArgumentException("승인된 테스트 DB 설정이 아닙니다.", nameof(value));

        return new NpgsqlConnectionStringBuilder(value) { SearchPath = "public", Options = "", IncludeErrorDetail = false, LogParameters = false, Timeout = 10, CommandTimeout = 30 }.ConnectionString;
    }

    internal static bool IsAllowedNames(string[]? names)
    {
        if (names is null || names.Length is < 1 or > 160)
            return false;

        if (names.Any(name => name is null || !Regex.IsMatch(name, "\\Aload_[0-9a-f]{8}_[0-9]{3}\\z") || int.Parse(name[^3..], CultureInfo.InvariantCulture) >= 160))
            return false;

        return names.Distinct(StringComparer.Ordinal).Count() == names.Length && names.Select(name => name[..13]).Distinct(StringComparer.Ordinal).Count() == 1;
    }

    internal async Task PrepareAsync()
    {
        Require(_baseline is null && _connection.State == ConnectionState.Closed, "이미 준비한 실행입니다.");
        await _connection.OpenAsync();
        await using (var target = new NpgsqlCommand("SELECT current_database() = 'orleans_game_test' AND (inet_server_addr() <<= '127.0.0.0/8'::inet OR inet_server_addr() = '::1'::inet)", _connection))
            Require(await target.ExecuteScalarAsync() is true, "실제 접속 대상이 로컬 테스트 DB가 아닙니다.");

        _redis = await ConnectionMultiplexer.ConnectAsync("127.0.0.1:16389,defaultDatabase=0,abortConnect=true,connectTimeout=5000,asyncTimeout=5000");
        IServer redisServer = _redis.GetServer("127.0.0.1", 16389);
        Require(redisServer.ServerType == ServerType.Standalone && await redisServer.DatabaseSizeAsync(0) == 0, "테스트 Redis DB0가 비어 있는 독립 서버여야 합니다.");

        await using var transaction = await _connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        await using (var migrations = new NpgsqlCommand("SELECT \"MigrationId\" FROM public.\"__EFMigrationsHistory\"", _connection, transaction))
        await using (var rows = await migrations.ExecuteReaderAsync())
        {
            var applied = new HashSet<string>();
            while (await rows.ReadAsync())
                applied.Add(rows.GetString(0));

            Require(RequiredMigrations.All(applied.Contains), "필요한 기존 마이그레이션이 없습니다. 스키마를 변경하지 않습니다.");
        }

        await using (var names = new NpgsqlCommand("SELECT count(*) FROM public.accounts WHERE normalized_user_name = ANY(@names)", _connection, transaction))
        {
            names.Parameters.AddWithValue("names", _normalizedNames);
            Require((long)(await names.ExecuteScalarAsync())! == 0, "예약한 임시 이름이 이미 존재합니다.");
        }

        await using (var accounts = new NpgsqlCommand("SELECT id FROM public.accounts", _connection, transaction))
        await using (var rows = await accounts.ExecuteReaderAsync())
            while (await rows.ReadAsync())
                _existingAccounts.Add(rows.GetGuid(0));

        Dictionary<string, TableSnapshot> baseline = await SnapshotAsync(transaction);
        await transaction.CommitAsync();
        _preparedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _baseline = baseline;
    }

    internal async Task VerifyAsync(IReadOnlyList<LoadUser> users)
    {
        Require(_baseline is not null && !CleanupSucceeded, "검증할 준비 기록이 없습니다.");
        Require(users.Count == _names.Length && users.Select(user => user.Name).Distinct(StringComparer.Ordinal).Count() == _names.Length, "전체 임시 계정의 클라이언트 결과가 필요합니다.");
        await using var transaction = await _connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        await ResolveOwnedAsync(transaction);
        Require(_owned.Count == _names.Length && users.All(user => _owned.TryGetValue(user.Name, out Guid id) && id == user.AccountId), "회원가입·플레이어 조회·DB의 계정 ID가 다릅니다.");
        var usersById = users.ToDictionary(user => user.AccountId);
        var totals = users.ToDictionary(user => user.AccountId, _ => (Gold: 0L, Elif: 0L));
        var found = new HashSet<(Guid AccountId, Guid HuntId, int AttemptNumber)>();
        var firstClears = new HashSet<(Guid AccountId, int StageId)>();
        Guid[] ids = _owned.Values.ToArray();
        await using (var receipts = new NpgsqlCommand("SELECT account_id, hunt_id, attempt_number, stage_id, is_first_clear, gold_granted, elif_granted FROM public.field_hunt_clear_receipts WHERE account_id = ANY(@ids)", _connection, transaction))
        {
            receipts.Parameters.AddWithValue("ids", ids);
            await using var rows = await receipts.ExecuteReaderAsync();
            while (await rows.ReadAsync())
            {
                Guid accountId = rows.GetGuid(0);
                Guid huntId = rows.GetGuid(1);
                int attempt = rows.GetInt32(2);
                int stage = rows.GetInt32(3);
                bool first = rows.GetBoolean(4);
                long gold = rows.GetInt64(5);
                long elif = rows.GetInt64(6);
                Require(found.Add((accountId, huntId, attempt)), "같은 필드 판의 보상 기록이 중복되었습니다.");
                Require(usersById[accountId].Clears.TryGetValue((huntId, attempt), out FieldHuntClearInfo? observed), "클라이언트가 확인하지 못한 필드 보상 기록이 있습니다.");
                Require(observed!.StageId == stage && observed.IsFirstClear == first, "응답과 DB의 필드 클리어 정보가 다릅니다.");
                Require(observed.Rewards.All(reward => reward.Type is RewardType.Gold or RewardType.Elif && reward.Amount > 0 && reward.CharacterId is null), "예상하지 않은 필드 보상 항목이 있습니다.");
                Require(observed.Rewards.Where(reward => reward.Type == RewardType.Gold).Sum(reward => reward.Amount) == gold && observed.Rewards.Where(reward => reward.Type == RewardType.Elif).Sum(reward => reward.Amount) == elif, "응답과 DB의 지급액이 다릅니다.");
                Require(first ? firstClears.Add((accountId, stage)) : elif == 0, "최초 클리어 또는 반복 클리어 엘리프가 중복 지급되었습니다.");
                (long previousGold, long previousElif) = totals[accountId];
                totals[accountId] = (checked(previousGold + gold), checked(previousElif + elif));
            }
        }

        Require(found.Count > 0 && found.Count == users.Sum(user => user.Clears.Count), "실제 클리어 기록이 없거나 응답의 영수증 수와 DB가 다릅니다.");
        var wallets = new HashSet<Guid>();
        await using (var query = new NpgsqlCommand("SELECT account_id, gold, elif, draw_points FROM public.player_wallets WHERE account_id = ANY(@ids)", _connection, transaction))
        {
            query.Parameters.AddWithValue("ids", ids);
            await using var rows = await query.ExecuteReaderAsync();
            while (await rows.ReadAsync())
            {
                Guid id = rows.GetGuid(0);
                (long gold, long elif) = totals[id];
                Require(wallets.Add(id) && rows.GetInt64(1) == gold && rows.GetInt64(2) == elif && rows.GetInt64(3) == 0, "지갑 잔액이 필드 보상 합계와 다릅니다.");
            }
        }

        Require(wallets.Count == users.Count, "생성되지 않은 임시 계정 지갑이 있습니다.");
        foreach (string table in new[] { "character_acquisitions", "dungeon_runs", "stage_battles" })
        {
            await using var query = new NpgsqlCommand($"SELECT count(*) FROM public.\"{table}\" WHERE account_id = ANY(@ids)", _connection, transaction);
            query.Parameters.AddWithValue("ids", ids);
            Require((long)(await query.ExecuteScalarAsync())! == 0, "승인한 부하 시나리오 외 활동 기록이 있습니다.");
        }

        Require(SameSnapshots(_baseline!, await SnapshotAsync(transaction, ids)), "부하 계정 외 DB 데이터가 기준과 다릅니다.");
        await transaction.CommitAsync();
        VerifiedAccountCount = users.Count;
        ClearReceiptCount = found.Count;
    }

    internal async Task CleanupAsync(string ownedAccountsFile)
    {
        if (_baseline is null || CleanupSucceeded)
            return;

        await using var transaction = await _connection.BeginTransactionAsync(IsolationLevel.Serializable);
        await ResolveOwnedAsync(transaction);
        Guid[] ownedIds = _owned.Values.ToArray();
        // DB 정리 이후 Redis 장애가 나도 이 실행의 계정 ID로만 후속 정리할 수 있다.
        await File.WriteAllTextAsync(ownedAccountsFile, JsonSerializer.Serialize(_owned));

        // 다른 사용자의 변경이 있어도 소유가 확인된 테스트 행부터 정리하고 차이를 보고한다.
        foreach (string table in ChildTables)
        {
            await using var delete = new NpgsqlCommand($"DELETE FROM public.\"{table}\" WHERE account_id = ANY(@ids)", _connection, transaction);
            delete.Parameters.AddWithValue("ids", ownedIds);
            await delete.ExecuteNonQueryAsync();
        }

        foreach ((string name, Guid id) in _owned)
        {
            await using var delete = new NpgsqlCommand("DELETE FROM public.accounts WHERE id=@id AND username=@name AND normalized_user_name=@normalized", _connection, transaction);
            delete.Parameters.AddWithValue("id", id);
            delete.Parameters.AddWithValue("name", name);
            delete.Parameters.AddWithValue("normalized", name.ToUpperInvariant());
            await delete.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
        await RemoveOwnedSessionsAsync(ownedIds);
        bool unchanged = SameSnapshots(_baseline, await SnapshotAsync());
        bool redisEmpty = await _redis!.GetServer("127.0.0.1", 16389).DatabaseSizeAsync(0) == 0;
        Require(unchanged && redisEmpty, "소유 계정 정리는 끝났지만 기존 데이터의 기준값 또는 Redis 잔여 키가 다릅니다.");
        CleanupSucceeded = true;
    }

    private async Task ResolveOwnedAsync(NpgsqlTransaction transaction)
    {
        await using var query = new NpgsqlCommand("SELECT id, username, normalized_user_name FROM public.accounts WHERE normalized_user_name = ANY(@names) FOR UPDATE", _connection, transaction);
        query.Parameters.AddWithValue("names", _normalizedNames);
        await using var rows = await query.ExecuteReaderAsync();
        while (await rows.ReadAsync())
        {
            Guid id = rows.GetGuid(0);
            string name = rows.GetString(1);
            long createdAtMs = long.Parse(id.ToString("N")[..12], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Require(_names.Contains(name, StringComparer.Ordinal) && rows.GetString(2) == name.ToUpperInvariant(), "임시 이름의 원본·정규화 값이 다릅니다.");
            Require(id.Version == 7 && !_existingAccounts.Contains(id) && createdAtMs >= _preparedAtMs && createdAtMs <= DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds(), "이번 준비 이후 만든 계정임을 확인하지 못했습니다.");
            Require(!_owned.TryGetValue(name, out Guid previousId) || previousId == id, "예약한 이름의 계정 ID가 바뀌었습니다.");
            _owned[name] = id;
        }
    }

    private async Task<Dictionary<string, TableSnapshot>> SnapshotAsync(NpgsqlTransaction? transaction = null, Guid[]? excludedIds = null)
    {
        var result = new Dictionary<string, TableSnapshot>();
        foreach (string table in Tables)
        {
            bool exclude = table != "__EFMigrationsHistory" && excludedIds is { Length: > 0 };
            string filter = exclude ? $" WHERE NOT ({(table == "accounts" ? "id" : "account_id")} = ANY(@ids))" : "";
            await using var query = new NpgsqlCommand($"SELECT to_jsonb(t)::text FROM public.\"{table}\" t{filter} ORDER BY to_jsonb(t)::text COLLATE \"C\"", _connection, transaction);

            if (exclude)
                query.Parameters.AddWithValue("ids", excludedIds!);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long count = 0;
            await using var rows = await query.ExecuteReaderAsync();
            while (await rows.ReadAsync())
            {
                hash.AppendData(Encoding.UTF8.GetBytes(rows.GetString(0) + "\n"));
                count++;
            }

            result[table] = new(count, Convert.ToHexString(hash.GetHashAndReset()));
        }

        return result;
    }

    private async Task RemoveOwnedSessionsAsync(Guid[] ids)
    {
        IDatabase database = _redis!.GetDatabase(0);
        IServer server = _redis.GetServer("127.0.0.1", 16389);
        var accountKeys = ids.ToDictionary(id => "orleans-game:session:account:" + id.ToString("N"));
        var ownerIds = ids.Select(id => id.ToString("N")).ToHashSet(StringComparer.Ordinal);
        var keys = new List<RedisKey>();
        ITransaction remove = database.CreateTransaction();
        foreach (RedisKey key in server.Keys(0))
        {
            string name = key.ToString();

            if (!accountKeys.ContainsKey(name) && !Regex.IsMatch(name, "\\Aorleans-game:session:token:[0-9A-F]{64}\\z"))
                continue;

            RedisValue value = await database.StringGetAsync(key);

            if (!value.HasValue)
                continue;

            if (accountKeys.TryGetValue(name, out Guid ownerId))
            {
                Require(Regex.IsMatch(value.ToString(), "\\A[0-9A-F]{64}\\z"), "소유 세션 해시 형식이 잘못되었습니다.");
                RedisKey tokenKey = "orleans-game:session:token:" + value.ToString();
                Require(await database.StringGetAsync(tokenKey) == ownerId.ToString("N"), "소유 세션의 역참조가 다릅니다.");
                remove.AddCondition(Condition.StringEqual(tokenKey, ownerId.ToString("N")));
            }
            else if (!Regex.IsMatch(name, "\\Aorleans-game:session:token:[0-9A-F]{64}\\z") || !ownerIds.Contains(value.ToString()))
                continue;

            remove.AddCondition(Condition.StringEqual(key, value));
            keys.Add(key);
        }

        if (keys.Count == 0)
            return;

        Task<long> deleted = remove.KeyDeleteAsync(keys.ToArray());
        Require(await remove.ExecuteAsync() && await deleted == keys.Count, "Redis 세션 소유가 변경되어 정리를 중단했습니다.");
    }

    private static bool SameSnapshots(Dictionary<string, TableSnapshot> expected, Dictionary<string, TableSnapshot> actual)
        => expected.Count == actual.Count && expected.All(pair => actual.TryGetValue(pair.Key, out TableSnapshot? value) && pair.Value == value);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    public async ValueTask DisposeAsync()
    {
        _redis?.Dispose();
        await _connection.DisposeAsync();
    }

    private sealed record TableSnapshot(long Count, string Sha256);
}
