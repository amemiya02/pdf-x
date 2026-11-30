using System.Numerics;
using System.Runtime.InteropServices;

namespace PdfX.Core.Engine;

/// <summary>
/// Pool of 64-byte aligned native pixel buffers bucketed by power-of-two size class, so the steady
/// stream of 256x256 tiles reuses a handful of allocations.
/// </summary>
internal static unsafe class PixelPool
{
    private const int MinClassBytes = 64 * 1024;
    private const long MaxRetainedBytes = 48L * 1024 * 1024;
    private const int Alignment = 64;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<long, Stack<nint>> Free = new();
    private static long _retainedBytes;

    public static long SizeClass(long bytes) =>
        bytes <= MinClassBytes ? MinClassBytes : (long)BitOperations.RoundUpToPowerOf2((ulong)bytes);

    public static nint Rent(long bytes)
    {
        long size = SizeClass(bytes);
        lock (Gate)
        {
            if (Free.TryGetValue(size, out var stack) && stack.TryPop(out nint buffer))
            {
                _retainedBytes -= size;
                return buffer;
            }
        }
        return (nint)NativeMemory.AlignedAlloc((nuint)size, Alignment);
    }

    public static void Return(nint buffer, long bytes)
    {
        long size = SizeClass(bytes);
        lock (Gate)
        {
            if (_retainedBytes + size <= MaxRetainedBytes)
            {
                if (!Free.TryGetValue(size, out var stack))
                    Free[size] = stack = new Stack<nint>();
                stack.Push(buffer);
                _retainedBytes += size;
                return;
            }
        }
        NativeMemory.AlignedFree((void*)buffer);
    }
}
