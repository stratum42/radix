using Microsoft.FSharp.Core;

namespace Radix.Compilation;

/// <summary>Reads values from F# option results.</summary>
internal static class FSharpOption
{
    internal static bool TryGet<T>(FSharpOption<T>? option, out T value)
        where T : notnull
    {
        if (option is not null && FSharpOption<T>.get_IsSome(option) && option.Value is not null)
        {
            value = option.Value;
            return true;
        }

        value = default!;
        return false;
    }
}
