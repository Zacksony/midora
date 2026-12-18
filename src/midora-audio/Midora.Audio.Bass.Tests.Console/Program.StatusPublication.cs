using System.IO.MemoryMappedFiles;
using Terminal = System.Console;

namespace Midora.Audio.Bass.Tests.Console;

public static partial class Program
{
    // Silent IPC-only peer. No native audio libraries, device or playback.
    // Hand-stage one v8 publication to suspend the writer at exact instruction
    // boundaries without instrumenting the production audio path.
    private static unsafe int RunStatusPublicationPeer(string name)
    {
        using SharedAudioWorkerControl control = SharedAudioWorkerControl.Open(name);
        control.PublishPrepared(48_000, 2_400);
        control.PublishRuntimeStatus(AudioWorkerState.Playing, 500, 1_000, 1, 2, 3);
        using MemoryMappedFile mapping = MemoryMappedFile.OpenExisting(name);
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        try
        {
            pointer += view.PointerOffset;
            ref long active = ref *(long*)(pointer + 16);
            ref int writer = ref *(int*)(pointer + 68);
            const int slots = 128 + 1_024 * 16;
            const int stride = 128;
            int current = (byte)Volatile.Read(ref active);
            int next = current + 1; // fresh mapping, only two previous commits
            if (current != 2 || Interlocked.CompareExchange(ref writer, 5, 4) != 4)
            {
                throw new InvalidDataException("Unexpected status layout or writer.");
            }
            byte* previous = pointer + slots + current * stride;
            byte* staged = pointer + slots + next * stride;
            ref AudioWorkerStatus pending = ref *(AudioWorkerStatus*)(staged + 16);
            pending = *(AudioWorkerStatus*)(previous + 16);
            pending = pending with { PositionFrame = 501 };
            Terminal.WriteLine("staged");
            if (Terminal.ReadLine() != "commit")
            {
                return 10;
            }

            pending = pending with { RenderPositionFrame = 1_002 };
            long closed = Interlocked.Exchange(ref active, next);
            Terminal.WriteLine("committed");
            if (Terminal.ReadLine() != "finish")
            {
                return 11;
            }
            *(long*)(previous + 8) = closed & ~255L;
            Volatile.Write(ref writer, 6);
        }
        finally
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
        }

        for (int i = 502; i <= 100_000; i++)
        {
            control.PublishRuntimeStatus(AudioWorkerState.Playing, i, i * 2, 1, 2, 3);
        }
        control.PublishState(AudioWorkerState.Completed);
        return 0;
    }
}
