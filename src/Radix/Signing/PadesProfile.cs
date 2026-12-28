namespace Radix;

/// <summary>PAdES baseline profile applied to a signed document.</summary>
public enum PadesProfile
{
    /// <summary>Basic signature.</summary>
    BaselineB,

    /// <summary>Signature with a trusted timestamp.</summary>
    BaselineT,

    /// <summary>Signature with long-term validation data.</summary>
    BaselineLT,

    /// <summary>Signature with long-term validation data and an archive timestamp.</summary>
    BaselineLTA
}
