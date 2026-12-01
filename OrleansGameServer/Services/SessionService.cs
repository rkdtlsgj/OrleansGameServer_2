using System.Security.Cryptography;
using OrleansGameServer.Networking;
using StackExchange.Redis;
using System.Buffers;

namespace OrleansGameServer.Services;

internal class SessionService
{
    private const string AccountKeyPrefix = "orleans-game:session:account:";

    private const string TokenKeyPrefix = "orleans-game:session:token:";

    private const int SessionTokenByteLength = 32;

    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7); // 인증기간

    private readonly IDatabase _database;

    // Redis 갱신과 메모리 연결 교체의 순서를 같은 프로세스 안에서 유지한다.
    // 모든 계정을 직렬화한다. 처리량 확장 시 계정별 직렬화와 다중 서버의 원자적 갱신을 함께 설계한다.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private readonly Lock _connectionLock = new();

    private readonly Dictionary<Guid, ClientSession> _sessionsByAccount = [];
    private readonly Dictionary<Guid, Guid> _accountsByConnection = [];
    private long _lastBindingVersion;


    public SessionService(IConnectionMultiplexer connectionMultiplexer)
    {
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);

        _database = connectionMultiplexer.GetDatabase();
    }

    // 연결 소유권과 Redis 만료를 함께 확인한다. 조회만으로 토큰 유효기간을 연장하지 않는다.
    internal async Task<Guid?> GetAuthenticatedAccountIdAsync(ClientSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            if (!TryGetCurrentAccountId(session, out Guid accountId))
                return null;

            RedisValue tokenHash = await _database.StringGetAsync(CreateAccountKey(accountId));

            if (!tokenHash.HasValue)
                return null;

            RedisValue tokenAccount = await _database.StringGetAsync(CreateTokenKey(tokenHash.ToString()));
            cancellationToken.ThrowIfCancellationRequested();

            if (tokenAccount != accountId.ToString("N"))
                return null;

            // Redis를 기다리는 동안 연결 종료로 매핑이 해제됐을 수 있다.
            return TryGetCurrentAccountId(session, out Guid currentAccountId) && currentAccountId == accountId
                ? accountId
                : null;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<string> CreateSessionAsync(Guid accountId, ClientSession session, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
        {
            throw new ArgumentException("계정 ID는 비어 있을 수 없습니다.", nameof(accountId));
        }

        ArgumentNullException.ThrowIfNull(session);



        string? sessionToken = await CreateSessionCoreAsync(accountId, session, expectedTokenHash: null, cancellationToken: cancellationToken);

        if (sessionToken == null)
        {
            throw new InvalidOperationException("세션 생성에 실패했습니다.");
        }

        return sessionToken;

    }

    public async Task<string?> ResumeSessionAsync(string? sessionToken, ClientSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        cancellationToken.ThrowIfCancellationRequested();

        string? tokenHash = ComputeTokenHash(sessionToken);

        if (tokenHash is null)
            return null;

        RedisValue accountValue = await _database.StringGetAsync(
       CreateTokenKey(tokenHash));

        if (!accountValue.HasValue || !Guid.TryParseExact(accountValue.ToString(), "N", out Guid accountId) || accountId == Guid.Empty)
            return null;

        return await CreateSessionCoreAsync(accountId, session, tokenHash, cancellationToken);
    }

    public async Task<bool> LogoutSessionAsync(string? sessionToken, ClientSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);

        string? tokenHash = ComputeTokenHash(sessionToken);

        if (tokenHash is null)
            return false;

        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            if (!TryGetCurrentAccountId(session, out Guid accountId))
                return false;

            RedisKey accountKey = CreateAccountKey(accountId);
            RedisKey tokenKey = CreateTokenKey(tokenHash);

            ITransaction transaction = _database.CreateTransaction();

            // 제출한 토큰이 이 계정의 현재 토큰일 때만 삭제한다.
            transaction.AddCondition(Condition.StringEqual(accountKey, tokenHash));

            transaction.AddCondition(Condition.StringEqual(tokenKey, accountId.ToString("N")));

            // 삭제 명령을 예약한다.
            Task<bool> deleteAccountTask = transaction.KeyDeleteAsync(accountKey);

            Task<bool> deleteTokenTask = transaction.KeyDeleteAsync(tokenKey);

            cancellationToken.ThrowIfCancellationRequested();

            bool committed = await transaction.ExecuteAsync();

            if (committed == false)
                return false;

            bool accountDeleted = await deleteAccountTask;
            bool tokenDeleted = await deleteTokenTask;

            if (accountDeleted == false || tokenDeleted == false)
            {
                throw new InvalidOperationException("Redis 세션 삭제 결과가 예상과 다릅니다.");
            }
            
            UnbindConnection(session);

            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<string?> CreateSessionCoreAsync(Guid accountId, ClientSession session, string? expectedTokenHash, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);

        try
        {
            RedisKey accountKey = CreateAccountKey(accountId);

            RedisValue previousTokenHash = await _database.StringGetAsync(accountKey);

            if (expectedTokenHash is not null && previousTokenHash != expectedTokenHash)
            {
                return null;
            }

            byte[] tokenBytes = RandomNumberGenerator.GetBytes(SessionTokenByteLength);

            string newSessionToken = Convert.ToHexString(tokenBytes);

            string newTokenHash =
                Convert.ToHexString(SHA256.HashData(tokenBytes));

            RedisKey newTokenKey = CreateTokenKey(newTokenHash);

            ITransaction transaction = _database.CreateTransaction();

            if (expectedTokenHash is not null)
            {
                transaction.AddCondition(Condition.StringEqual(accountKey, expectedTokenHash));

                transaction.AddCondition(Condition.StringEqual(CreateTokenKey(expectedTokenHash), accountId.ToString("N")));
            }

            Task<bool>? deletePreviousTokenTask = null;

            if (previousTokenHash.HasValue)
            {
                deletePreviousTokenTask = transaction.KeyDeleteAsync(CreateTokenKey(previousTokenHash.ToString()));
            }

            Task<bool> saveAccountTask = transaction.StringSetAsync(accountKey, newTokenHash, SessionLifetime);

            Task<bool> saveTokenTask = transaction.StringSetAsync(newTokenKey, accountId.ToString("N"), SessionLifetime);

            cancellationToken.ThrowIfCancellationRequested();

            bool committed = await transaction.ExecuteAsync();

            if (committed == false)
            {
                // 재접속 조건이 맞지 않으면 토큰을 교체하지 않는다.
                if (expectedTokenHash is not null)
                    return null;

                throw new InvalidOperationException(
                    "Redis 세션 트랜잭션 실패.");
            }

            if (deletePreviousTokenTask is not null)
                await deletePreviousTokenTask;

            bool accountSaved = await saveAccountTask;
            bool tokenSaved = await saveTokenTask;

            if (accountSaved == false || tokenSaved == false)
            {
                throw new InvalidOperationException("Redis 세션 저장 실패.");
            }

            BindConnection(accountId, session);

            return newSessionToken;
        }
        finally
        {
            _writeLock.Release();
        }

    }


    private void BindConnection(Guid accountId, ClientSession session)
    {
        ClientSession? previousSessoin = null;

        lock (_connectionLock)
        {
            bool wasBound = _accountsByConnection.TryGetValue(session.ConnectionId, out Guid previousAccountId);

            // 동일한 계정으로 인증을 재확인할 때는 기존 바인딩의 순서를 유지한다.
            if (!wasBound || previousAccountId != accountId)
                session.BindingVersion = checked(++_lastBindingVersion);

            if (wasBound && previousAccountId != Guid.Empty)
            {
                if (_sessionsByAccount.TryGetValue(previousAccountId, out ClientSession? mappedSession) && ReferenceEquals(mappedSession, session) == true)
                {
                    _sessionsByAccount.Remove(previousAccountId);
                }
            }

            if (_sessionsByAccount.TryGetValue(accountId, out ClientSession? connectionSession) && ReferenceEquals(connectionSession, session) == false)
            {
                previousSessoin = connectionSession;
                _accountsByConnection.Remove(connectionSession.ConnectionId);
            }

            _sessionsByAccount[accountId] = session;

            _accountsByConnection[session.ConnectionId] = accountId;
        }

        previousSessoin?.Close();
    }

    public void UnbindConnection(ClientSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        lock (_connectionLock)
        {
            if (!_accountsByConnection.Remove(session.ConnectionId, out Guid accountId))
            {
                return;
            }

            if (_sessionsByAccount.TryGetValue(accountId, out ClientSession? currentSession) && ReferenceEquals(currentSession, session))
            {
                _sessionsByAccount.Remove(accountId);
            }
        }
    }

    // 조회와 로그아웃이 동일한 현재 연결 판정 규칙을 사용한다.
    private bool TryGetCurrentAccountId(ClientSession session, out Guid accountId)
    {
        lock (_connectionLock)
        {
            accountId = Guid.Empty;
            return !session.IsClosed
                && _accountsByConnection.TryGetValue(session.ConnectionId, out accountId)
                && _sessionsByAccount.TryGetValue(accountId, out ClientSession? currentSession)
                && ReferenceEquals(currentSession, session);
        }
    }

    private static string? ComputeTokenHash(string? sessionToken)
    {
        if (sessionToken is null || sessionToken.Length != SessionTokenByteLength * 2)
            return null;

        Span<byte> tokenBytes = stackalloc byte[SessionTokenByteLength];

        OperationStatus status = Convert.FromHexString(sessionToken, tokenBytes, out _, out _);

        if (status != OperationStatus.Done)
            return null;

        return Convert.ToHexString(SHA256.HashData(tokenBytes));
    }

    private static RedisKey CreateAccountKey(Guid accountId)
    {
        return $"{AccountKeyPrefix}{accountId:N}";
    }

    private static RedisKey CreateTokenKey(string tokenHash)
    {
        return $"{TokenKeyPrefix}{tokenHash}";
    }
}
