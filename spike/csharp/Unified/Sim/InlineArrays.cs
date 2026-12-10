using System.Runtime.CompilerServices;

namespace Unified.Sim;

// Fixed-length arrays held inline in a struct, so the state block stays one pointer-free value: a save is a struct
// copy (a memcpy) and its bytes are the checksum. C# has no length parameter for a generic type, so each length a
// game or the library uses is its own type; index one like an array, or slice it to a Span.

#pragma warning disable CS0169, IDE0044, IDE0051 // the element field is the array's storage

[InlineArray(4096)]
public struct Inline4096<T>
{
    private T _element;
}

[InlineArray(2048)]
public struct Inline2048<T>
{
    private T _element;
}

[InlineArray(128)]
public struct Inline128<T>
{
    private T _element;
}

[InlineArray(64)]
public struct Inline64<T>
{
    private T _element;
}

[InlineArray(16)]
public struct Inline16<T>
{
    private T _element;
}

[InlineArray(8)]
public struct Inline8<T>
{
    private T _element;
}

[InlineArray(4)]
public struct Inline4<T>
{
    private T _element;
}

#pragma warning restore CS0169, IDE0044, IDE0051
