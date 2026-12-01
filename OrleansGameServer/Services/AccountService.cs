using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;


namespace OrleansGameServer.Services;

internal class AccountService
{
    private const string UserNameUniqueConstraint = "ux_accounts_normalized_user_name";

    private readonly IDbContextFactory<GameDbContext> _dbContextFactory;
    private readonly IPasswordHasher<Account> _passwordHasher;

    private readonly Account _dummyAccount = new Account();
    private readonly string _dummyPasswordHash;

    public AccountService(IDbContextFactory<GameDbContext> dbContextFactory, IPasswordHasher<Account> passwordHasher)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        ArgumentNullException.ThrowIfNull(passwordHasher);

        _dbContextFactory = dbContextFactory;
        _passwordHasher = passwordHasher;

        // 없는 계정도 비밀번호 해시 검증을 수행해 응답 시간 차이를 줄인다.
        _dummyPasswordHash = _passwordHasher.HashPassword(_dummyAccount, Guid.NewGuid().ToString("N"));
    }


    internal async Task<Response> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.UserName) == true)
            return Failure(Common.Protocol.ErrorCode.InvalidUserName);

        string userName = request.UserName.Trim();

        if (IsValidUserName(userName) == false)
            return Failure(Common.Protocol.ErrorCode.InvalidUserName);

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length is < 8 or > 64)
            return Failure(Common.Protocol.ErrorCode.InvalidPassword);

        var account = new Account
        {
            UserName = userName,
            NormalizedUserName = userName.ToUpperInvariant()
        };

        account.PasswordHash = _passwordHasher.HashPassword(account, request.Password);

        await using GameDbContext dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        dbContext.Accounts.Add(account);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsDuplicateUserName(exception) == true)
        {
            return Failure(Common.Protocol.ErrorCode.UserNameAlreadyExists);
        }

        return new Response(Ok: true, ErrorCode: Common.Protocol.ErrorCode.None, Data: account.Id);
        
    }

    internal async Task<Guid?> AuthenticateAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.UserName) == true)
            return null;

        string userName = request.UserName.Trim();

        if (IsValidUserName(userName) == false)
            return null;

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length is < 8 or > 64)
            return null;

        string normalizedUserName = userName.ToUpperInvariant();

        await using GameDbContext dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        Account? account = await dbContext.Accounts.SingleOrDefaultAsync(account => account.NormalizedUserName == normalizedUserName, cancellationToken);

        if (account is null)
        {
            _passwordHasher.VerifyHashedPassword(_dummyAccount, _dummyPasswordHash, request.Password);

            return null;
        }

        PasswordVerificationResult passwordResult = _passwordHasher.VerifyHashedPassword(account, account.PasswordHash, request.Password);

        if (passwordResult == PasswordVerificationResult.Failed)
        {
            return null;
        }

        if (passwordResult == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.PasswordHash = _passwordHasher.HashPassword(account, request.Password);

            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return account.Id;


    }


    //아이디 검사
    private static bool IsValidUserName(string userName)
    {
        if (userName.Length is < 4 or > 20)
            return false;

        foreach (char character in userName)
        {
            if (!char.IsLetterOrDigit(character) && character != '_')
                return false;
        }

        return true;
    }

    // 사용자명 유일성 위반만 입력 오류로 바꾸고 다른 DB 장애는 호출자에게 전달한다.
    private static bool IsDuplicateUserName(DbUpdateException exception)
    {
        return exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: UserNameUniqueConstraint
        };
    }

    //공통에러
    private static Response Failure(Common.Protocol.ErrorCode errorCode)
    {
        return new Response(Ok: false, ErrorCode: errorCode, Data: null);

    }
}
