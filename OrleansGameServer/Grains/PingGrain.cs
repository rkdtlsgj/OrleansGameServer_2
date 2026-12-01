using Orleans;


namespace OrleansGameServer.Grains;

public class PingGrain : Grain, IPingGrain
{
    public Task<string> PingAsync()
    {
        return Task.FromResult("pong");
    }

}