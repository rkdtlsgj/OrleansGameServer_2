using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Services;

internal static class HuntControlValidation
{
    internal static bool IsValid(HuntControlInfo? control) => control is null ||
        (control.Sequence > 0 && control.Horizontal is >= -1 and <= 1 && !(control.Jump && control.DropThrough));
}
