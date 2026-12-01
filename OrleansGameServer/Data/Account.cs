namespace OrleansGameServer.Data;

internal class Account
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public string UserName { get; set; } = string.Empty;

    public string NormalizedUserName { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public bool StarterCharactersGranted { get; set; }

}