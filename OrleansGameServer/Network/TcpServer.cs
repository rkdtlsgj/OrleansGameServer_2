using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Services;

namespace OrleansGameServer.Networking;


internal class TcpServer : BackgroundService
{
    private const int Port = 7777;

    private readonly RequestDispatcher _dispatcher;
    private readonly SessionService _sessionService;
    private readonly ILogger<TcpServer> _logger;
    
    private readonly TcpListener _listener = new(IPAddress.Loopback, Port);

    public TcpServer(RequestDispatcher dispatcher, SessionService sessionService, ILogger<TcpServer> logger)
    {
        _dispatcher = dispatcher;
        _sessionService = sessionService;
        _logger = logger;
    }


    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sessionTasks = new List<Task>();

        //오류나 종료 토큰
        using CancellationTokenSource sessionStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        try
        {
            _listener.Start();

            _logger.LogInformation("서버 시작 {Address}:{Port}", IPAddress.Loopback, Port);

            while (sessionStop.IsCancellationRequested == false)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(sessionStop.Token);

                sessionTasks.RemoveAll(static task => task.IsCompleted);

                Task sessionTask = RunSessionAsync(client, sessionStop.Token);

                sessionTasks.Add(sessionTask);
            }
        }
        catch (OperationCanceledException) when (sessionStop.IsCancellationRequested)
        {

        }
        finally
        {
            _listener.Stop();

            sessionStop.Cancel();

            await Task.WhenAll(sessionTasks);

            _logger.LogInformation("서버 끝");
        }
    }

    private async Task RunSessionAsync(TcpClient client, CancellationToken stoppingToken)
    {
        string clientAddress = client.Client.RemoteEndPoint?.ToString() ?? "Unknown";

        using (client)
        {
            var session = new ClientSession(client);

            try
            {
                client.NoDelay = true;

                _logger.LogInformation("클라이언트 연결 : {Address}, {ConnectionId}", clientAddress, session.ConnectionId);

                await session.RunAsync((request, token) => _dispatcher.DispatchAsync(session, request, token), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // 서버 종료에 따른 취소는 장애로 기록하지 않는다.
            }
            catch (ProtocolException exception)
            {
                // 요청 본문이나 JSON 내부 예외를 기록하지 않는다.
                _logger.LogWarning("패킷 처리 거부: {ConnectionId}, {Reason}",
                    session.ConnectionId, exception.Code);
            }
            catch (IOException exception) when (exception.InnerException is SocketException socketException)
            {
                _logger.LogInformation("TCP 통신 종료: {ConnectionId}, {SocketError}",
                    session.ConnectionId, socketException.SocketErrorCode);
            }
            catch (SocketException exception)
            {
                _logger.LogInformation("TCP 소켓 오류로 연결 종료: {ConnectionId}, {SocketError}",
                    session.ConnectionId, exception.SocketErrorCode);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "세션 처리 중 내부 오류: {ConnectionId}", session.ConnectionId);
            }
            finally
            {
                _sessionService.UnbindConnection(session);

                session.Close();

                try
                {
                    await _dispatcher.DisconnectYachtAsync(session);
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "야추 연결 종료 전달 실패: {ConnectionId}", session.ConnectionId);
                }

                try
                {
                    await _dispatcher.DisconnectDungeonAsync(session);
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "던전 종료 정산 실패: {ConnectionId}", session.ConnectionId);
                }

                _logger.LogInformation("클라이언트 종료 : {Address}, {ConnectionId}", clientAddress, session.ConnectionId);
            }

        }
    }
}
