namespace Radix;

/// <summary>Placement of an optional visible signature.</summary>
/// <param name="PageNumber">The one-based page number.</param>
/// <param name="X">The left coordinate in PDF points.</param>
/// <param name="Y">The bottom coordinate in PDF points.</param>
/// <param name="Width">The width in PDF points.</param>
/// <param name="Height">The height in PDF points.</param>
public sealed record SignatureAppearance(int PageNumber, double X, double Y, double Width, double Height);
