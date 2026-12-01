using Orleans;

namespace OrleansGameServer.Grains;


public interface IPingGrain : IGrainWithIntegerKey
{
    Task<string> PingAsync();
}