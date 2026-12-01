using System.Collections.Concurrent;
using Orleans;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Support;

// 방 초기화는 끝났지만 응답을 못 받은 경우와 생성된 방의 소실을 재현한다.
public sealed class YachtRoomFaultFilter : IIncomingGrainCallFilter
{
    internal int FailInitializationOnce;
    internal int MissingRoomOnce;
    internal int FailDisconnectOnce;
    internal ConcurrentQueue<string> InitializedRooms { get; } = new();

    public async Task Invoke(IIncomingGrainCallContext context)
    {
        if (context.InterfaceMethod?.DeclaringType == typeof(IYachtRoomGrain) &&
            context.InterfaceMethod.Name == nameof(IYachtRoomGrain.DisconnectAsync) && Interlocked.Exchange(ref FailDisconnectOnce, 0) == 1)
            throw new TimeoutException("검증용 종료 전달 실패");

        await context.Invoke();

        if (context.InterfaceMethod?.DeclaringType != typeof(IYachtRoomGrain))
            return;

        if (context.InterfaceMethod.Name == nameof(IYachtRoomGrain.InitializeAsync))
        {
            InitializedRooms.Enqueue(context.TargetContext.GrainId.ToString());

            if (Interlocked.Exchange(ref FailInitializationOnce, 0) == 1)
                throw new TimeoutException("검증용 방 초기화 응답 유실");
        }

        if (context.InterfaceMethod.Name == nameof(IYachtRoomGrain.GetAsync) && Interlocked.Exchange(ref MissingRoomOnce, 0) == 1)
            context.Result = new YachtRoomResult(YachtError.RoomNotFound, null);
    }
}
