using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Orleans.Hosting;
using Microsoft.Extensions.Configuration;
using OrleansGameServer.Networking;
using OrleansGameServer.Services;
using Orleans;
using OrleansGameServer.Data;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,

    ContentRootPath = AppContext.BaseDirectory
});

Console.WriteLine($"캐릭터 기본 정보 {CharacterCatalog.Count}종 로드 완료.");
Console.WriteLine($"몬스터 기본 정보 {MonsterCatalog.Count}종 로드 완료.");
Console.WriteLine($"스테이지 기본 정보 {StageCatalog.Count}종 로드 완료.");
Console.WriteLine($"1챕터 필드 사냥 {FieldHuntCatalog.Count}단계 로드 완료.");
Console.WriteLine($"던전 기본 정보 {DungeonCatalog.Count}종 로드 완료.");
Console.WriteLine($"장비 기본 정보 {EquipmentCatalog.Count}종 로드 완료.");

builder.Configuration.AddJsonFile("appsettings.Local.json",optional:true);
// 로컬 파일보다 실행 환경의 명시적 설정이 우선한다. 비밀 값은 로그에 출력하지 않는다.
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(args);

string? dbConnectionString = builder.Configuration.GetConnectionString("GameDatabase");
string? redisConnectionString = builder.Configuration.GetConnectionString("Redis");

if (string.IsNullOrWhiteSpace(dbConnectionString) == true)
{
    throw new InvalidOperationException("DB 주소파일이 없습니다");
}

if (string.IsNullOrWhiteSpace(redisConnectionString) == true)
{
    throw new InvalidOperationException("ConnectionStrings:Redis 설정이 없습니다.");
}

builder.Services.AddDbContextFactory<GameDbContext>(options =>
{
    options.UseNpgsql(dbConnectionString);
});

builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConnectionString));

builder.Services.AddSingleton<IPasswordHasher<Account>, PasswordHasher<Account>>();

builder.Services.AddSingleton<AccountService>();
builder.Services.AddSingleton<SessionService>();
builder.Services.AddSingleton<PlayerService>();
builder.Services.AddSingleton<CharacterService>();
builder.Services.AddSingleton<EquipmentService>();
builder.Services.AddSingleton<BattleService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<StageService>();
builder.Services.AddSingleton<FieldHuntRewardService>();
builder.Services.AddSingleton<DungeonService>();

builder.UseOrleans(siloBuilder =>
{
    siloBuilder.UseLocalhostClustering();
});


builder.Services.AddSingleton<RequestDispatcher>(static services => new RequestDispatcher(services.GetRequiredService<IClusterClient>(),
                                                                                            services.GetRequiredService<AccountService>(),
                                                                                            services.GetRequiredService<SessionService>()));

builder.Services.AddHostedService<TcpServer>();

using var host = builder.Build();

await host.RunAsync();
