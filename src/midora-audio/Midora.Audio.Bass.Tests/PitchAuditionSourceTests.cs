using Midora.Audio.Bass.Internals;
using NativeBass = Midora.NativeInterops.Bass.BASS;
using NativeMidi = Midora.NativeInterops.BassMidi.BASSMIDI;

namespace Midora.Audio.Bass.Tests;

public sealed class PitchAuditionSourceTests
{
    private static PersistentBassMidiSoundFont Open()
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        return new PersistentBassMidiSoundFont(NativeAudioIntegrationEnvironment.RequireSoundFontPath());
    }

    [Theory]
    [InlineData(44100, 13, -90, true)]
    [InlineData(48000, 32, -12, false)]
    [InlineData(48000, 32, -90, true)]
    [InlineData(96000, 17, 0, true)]
    public unsafe void ActualProtectionMatchesUnpartitionedMasterAndDoesNotDecodeOnPull(int rate, int voices, float volume, bool limit)
    {
        using var fonts = Open();
        const int frames = 4800;
        var settings = new AudioMasterSettings(volume, AudioMasterSettings.LimiterCeilingV2,
            AudioMasterSettings.LimiterReleaseMillisecondsV2, limit);
        using var source = new PitchAuditionSource(fonts, rate, 128, 20, voices, settings);
        float attribute = 0;
        Assert.True(NativeBass.ChannelGetAttribute(source.Stream, NativeMidi.BASS_ATTRIB_MIDI_VOICES, &attribute) != 0);
        Assert.Equal(voices, attribute);
        Assert.True(NativeBass.ChannelGetAttribute(source.Stream, NativeMidi.BASS_ATTRIB_MIDI_SRC, &attribute) != 0);
        Assert.Equal(1, attribute);
        var limiter = new StereoLookAheadLimiter(rate, settings.LimiterCeiling,
            AudioMasterSettings.LimiterLookAheadMilliseconds, AudioMasterSettings.LimiterHoldMilliseconds,
            settings.LimiterReleaseMilliseconds, frames);
        float[] raw = new float[2 * (frames + limiter.RequiredFutureFrameCount)];
        float[] output = new float[2 * frames];
        float[] reference = new float[2 * frames];
        using var unprotected = new PitchAuditionSource(fonts, rate, 128, 20, voices, new(0, 1, 100, false));
        Assert.True(NativeMidi.StreamEvent(unprotected.Stream, 0, NativeMidi.MIDI_EVENT_NOTE, 60 | (100 << 8)) != 0);
        fixed (float* dst = raw)
        {
            for (int i = 0; i < raw.Length;)
            {
                uint bytes = (uint)Math.Min(raw.Length - i, i == 0 && limit ?
                    (256 + limiter.RequiredFutureFrameCount) * 2 : 512) * sizeof(float);
                Assert.Equal(bytes, NativeBass.ChannelGetData(unprotected.Stream, dst + i, bytes));
                i += (int)bytes / sizeof(float);
            }
        }
        float gain = MathF.Pow(10, volume / 20);
        for (int i = 0; i < raw.Length; i++) raw[i] *= gain;
        if (limit) Assert.True(limiter.Process(raw, frames, reference));
        else raw.AsSpan(0, reference.Length).CopyTo(reference);

        source.Update(60, 100);
        Assert.True(source.Active);
        fixed (float* dst = output)
        {
            for (int i = 0; i < frames;)
            {
                while (source.Pump()) { }
                int take = Math.Min(37 + (i % 451), frames - i);
                Assert.Equal(take, source.PullFrames(dst + 2 * i, take).FrameCount);
                i += take;
            }
            Assert.Equal(0, source.ShortReads);
            Assert.Equal(reference, output);
            source.End();
            Assert.False(source.Active);
            Assert.False(source.Pump());
            Assert.Equal(frames, source.PullFrames(dst, frames).FrameCount);
            Assert.True(output.AsSpan().IndexOfAnyExcept(0) < 0);

            // A pull beyond prepared PCM must not call the decoder.
            source.Update(60, 100);
            source.PullFrames(dst, frames);
            Assert.Equal(1, source.ShortReads);
            Assert.True(output.AsSpan(frames).IndexOfAnyExcept(0) < 0);
        }
    }

    [Fact]
    public unsafe void RepeatedKeyReplacementReleasesNotesAndDoesNotAllocate()
    {
        using var fonts = Open();
        using var source = new PitchAuditionSource(fonts, 48000, 64, 20, 20, AudioMasterSettings.LimiterV2);
        source.Update(60, 1);
        float* dst = stackalloc float[512];
        source.PullFrames(dst, 256);
        source.End();
        source.Pump();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 128; i++)
        {
            source.Update(i, 127);
            source.PullFrames(dst, 256);
            source.Pump();
            if ((i & 7) == 0) source.End();
        }
        source.End();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(0, source.ShortReads);
    }

    [Fact]
    public async Task ProducerCanReplaceManyTimesWhileCallbackOwnsOldFrames()
    {
        using var fonts = Open();
        using var source = new PitchAuditionSource(fonts, 44100, 128, 20, 20, AudioMasterSettings.LimiterV2);
        using var stop = new CancellationTokenSource();
        using var ready = new ManualResetEventSlim();
        var reader = Task.Factory.StartNew(() =>
        {
            unsafe
            {
            float* dst = stackalloc float[2048];
            int calls = 0;
            do
            {
                Assert.Equal(1024, source.PullFrames(dst, 1024).FrameCount);
                for (int i = 0; i < 2048; i++)
                    if (!float.IsFinite(dst[i])) throw new InvalidDataException("Non-finite callback PCM");
                if (++calls == 1) ready.Set();
            } while (!stop.IsCancellationRequested);
            }
        }, TaskCreationOptions.LongRunning);
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(5)));
            for (int i = 0; i < 512; i++)
            {
                source.Update(i % 128, 64);
                source.Pump();
                if ((i & 1) != 0) source.End();
            }
        }
        finally { stop.Cancel(); await reader; }
    }
}
