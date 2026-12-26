using Midora.Audio.Bass.Internals;
using Midora.AudioDevice;
using NativeBass = Midora.NativeInterops.Bass.BASS;
using NativeBassMidi = Midora.NativeInterops.BassMidi.BASSMIDI;

namespace Midora.Audio.Bass;

/// <summary>
/// An isolated one-channel hint, never a project voice. Only the command thread touches
/// BASSMIDI and the limiter. PullFrames is a single-consumer, non-blocking PCM copy.
/// </summary>
internal sealed unsafe class PitchAuditionSource : IAudioRenderSource, IDisposable
{
    private const int Block = InitialReleaseAudioRuntimePolicy.WorkFrameCount;
    private readonly int _capacity;
    private readonly float _gain;
    private readonly StereoLookAheadLimiter? _limiter;
    private readonly float[] _input;
    private readonly float[] _output = new float[2 * Block];
    private readonly Bank[] _banks;
    private int _reading = -1;
    private int _active = -1;
    private int _currentPitch = -1;
    private int _future;
    private long _shortReads;
    private uint _stream;

    private sealed class Bank(int capacity)
    {
        public readonly float[] Data = new float[capacity * 2];
        public long Read;
        public long Written;
    }

    internal PitchAuditionSource(PersistentBassMidiSoundFont fonts, int sampleRate, int deviceFrames,
        int renderAheadMilliseconds, int maximumVoices, AudioMasterSettings master)
    {
        if (renderAheadMilliseconds is < 20 or > 2000 || deviceFrames <= 0 || deviceFrames > sampleRate)
            throw new ArgumentOutOfRangeException(nameof(renderAheadMilliseconds));
        if (maximumVoices is < 1 or > BassMidiPolyphonyConfiguration.MaximumSampleVoicesPerUnitStream)
            throw new ArgumentOutOfRangeException(nameof(maximumVoices));
        Format = new(sampleRate, 2, AudioSampleFormat.Float32);
        _capacity = checked(Math.Max((sampleRate * renderAheadMilliseconds + 999) / 1000, deviceFrames * 2));
        _banks = [new(_capacity), new(_capacity), new(_capacity)];
        _gain = MathF.Pow(10f, master.VolumeDecibels / 20f);
        if (master.LimiterEnabled)
            _limiter = new(sampleRate, AudioMasterSettings.LimiterCeilingV2, AudioMasterSettings.LimiterLookAheadMilliseconds,
                AudioMasterSettings.LimiterHoldMilliseconds, AudioMasterSettings.LimiterReleaseMillisecondsV2, Block);
        _input = new float[2 * (Block + (_limiter?.RequiredFutureFrameCount ?? 0))];
        uint flags = NativeBass.BASS_SAMPLE_FLOAT | NativeBass.BASS_STREAM_DECODE
            | NativeBassMidi.BASS_MIDI_NOFX | NativeBassMidi.BASS_MIDI_NOTEOFF1;
        _stream = NativeBassMidi.StreamCreate(1, flags, checked((uint)sampleRate));
        if (_stream == 0) ThrowBass("BASS_MIDI_StreamCreate");
        try
        {
            fonts.ApplyToStream(_stream);
            SetAttribute(NativeBassMidi.BASS_ATTRIB_MIDI_SRC, 1f);
            SetAttribute(NativeBassMidi.BASS_ATTRIB_MIDI_VOICES, maximumVoices);
            SetAttribute(NativeBassMidi.BASS_ATTRIB_MIDI_CPU, 0f);
            Send(NativeBassMidi.MIDI_EVENT_NOTESOFF, 0);
            Send(NativeBassMidi.MIDI_EVENT_SOUNDOFF, 0);
            Send(NativeBassMidi.MIDI_EVENT_RESET, 0);
            Send(NativeBassMidi.MIDI_EVENT_DEFDRUMS, 0);
        }
        catch (Exception failure)
        {
            try { Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    public AudioFormat Format { get; }
    internal long ShortReads => Volatile.Read(ref _shortReads);
    internal uint Stream => _stream;
    internal bool Active => _currentPitch >= 0;

    internal void Update(int pitch, int velocity)
    {
        ObjectDisposedException.ThrowIf(_stream == 0, this);
        if (pitch is < 0 or > 127 || velocity is < 1 or > 127)
            throw new ArgumentOutOfRangeException(nameof(pitch));
        End();
        // A previous callback can still hold ONE bank after unpublication. A second
        // rapid replacement must not reuse that bank even if no callback has returned.
        int reading = Volatile.Read(ref _reading);
        int next = (_lastBank + 1) % 3;
        if (next == reading) next = (next + 1) % 3;
        _lastBank = next;
        Bank target = _banks[next];
        target.Read = target.Written = 0;
        _limiter?.Reset();
        _future = 0;
        Send(NativeBassMidi.MIDI_EVENT_NOTE, (uint)(pitch | (velocity << 8)));
        _currentPitch = pitch;
        int prefill = (_capacity * 3 + 3) / 4;
        while (target.Written < prefill) Produce(target);
        Interlocked.Exchange(ref _active, next);
    }

    private int _lastBank = -1;

    internal void End()
    {
        Interlocked.Exchange(ref _active, -1);
        if (_currentPitch < 0) return;
        int pitch = _currentPitch;
        _currentPitch = -1;
        Send(NativeBassMidi.MIDI_EVENT_NOTE, (uint)pitch);
        Send(NativeBassMidi.MIDI_EVENT_SOUNDOFF, 0);
    }

    // Service at most one block before polling the command ring again.
    internal bool Pump()
    {
        int active = Volatile.Read(ref _active);
        return active >= 0 && Produce(_banks[active]);
    }

    private bool Produce(Bank bank)
    {
        long write = bank.Written;
        int count = Math.Min(Block, _capacity - (int)(write - Volatile.Read(ref bank.Read)));
        if (count == 0) return false;
        int future = _limiter?.RequiredFutureFrameCount ?? 0;
        int required = count + future;
        Span<float> decode = _input.AsSpan(_future * 2, (required - _future) * 2);
        fixed (float* data = decode)
        {
            uint bytes = (uint)decode.Length * sizeof(float);
            uint received = NativeBass.ChannelGetData(_stream, data, bytes);
            if (received == uint.MaxValue) ThrowBass("BASS_ChannelGetData");
            if (received != bytes) throw new MidoraAudioException("Short pitch audition decode.");
        }
        for (int i = 0; i < decode.Length; i++)
        {
            float sample = decode[i] * _gain;
            if (!float.IsFinite(sample)) throw new MidoraAudioException("Non-finite pitch audition sample.");
            decode[i] = sample;
        }
        if (_limiter is not null)
        {
            if (!_limiter.Process(_input.AsSpan(0, 2 * required), count, _output))
                throw new MidoraAudioException("Invalid pitch audition limiter output.");
            _input.AsSpan(count * 2, future * 2).CopyTo(_input);
            _future = future;
        }
        var samples = (_limiter is null ? _input : _output).AsSpan(0, 2 * count);
        int offset = (int)(write % _capacity);
        int first = Math.Min(count, _capacity - offset) * 2;
        samples[..first].CopyTo(bank.Data.AsSpan(offset * 2));
        samples[first..].CopyTo(bank.Data);
        Volatile.Write(ref bank.Written, write + count);
        return true;
    }

    public AudioPullResult PullFrames(float* destination, int requestedFrameCount)
    {
        if (destination == null || requestedFrameCount < 0 || requestedFrameCount > int.MaxValue / 2)
            return AudioPullResult.Fault();
        var output = new Span<float>(destination, requestedFrameCount * 2);
        int active = Volatile.Read(ref _active);
        int copied = 0;
        if (active >= 0)
        {
            // Pin the selected bank before validating the publication. If it changed
            // during the handshake, silence this callback rather than spin on a switch.
            Interlocked.Exchange(ref _reading, active);
            if (Volatile.Read(ref _active) == active)
            {
                var bank = _banks[active];
                long read = bank.Read;
                copied = Math.Min(requestedFrameCount, (int)(Volatile.Read(ref bank.Written) - read));
                int offset = (int)(read % _capacity);
                int first = Math.Min(copied, _capacity - offset) * 2;
                bank.Data.AsSpan(offset * 2, first).CopyTo(output);
                bank.Data.AsSpan(0, copied * 2 - first).CopyTo(output[first..]);
                Volatile.Write(ref bank.Read, read + copied);
                if (copied != requestedFrameCount) Interlocked.Increment(ref _shortReads);
            }
            Volatile.Write(ref _reading, -1);
        }
        output[(2 * copied)..].Clear();
        return AudioPullResult.Continue(requestedFrameCount);
    }

    private void SetAttribute(uint attribute, float value)
    {
        if (NativeBass.ChannelSetAttribute(_stream, attribute, value) == 0)
            ThrowBass("BASS_ChannelSetAttribute");
    }

    private void Send(uint midiEvent, uint parameter)
    {
        if (NativeBassMidi.StreamEvent(_stream, 0, midiEvent, parameter) == 0)
            ThrowBass("BASS_MIDI_StreamEvent");
    }

    private static void ThrowBass(string operation) =>
        throw new MidoraAudioException($"{operation} for pitch audition failed with BASS error {NativeBass.ErrorGetCode()}.");

    public void Dispose()
    {
        if (_stream == 0) return;
        Exception? failure = null;
        try { End(); } catch (Exception error) { failure = error; }
        uint handle = _stream;
        _stream = 0;
        if (NativeBass.StreamFree(handle) == 0)
        {
            var error = new MidoraAudioException($"BASS_StreamFree for pitch audition failed with BASS error {NativeBass.ErrorGetCode()}.");
            throw failure is null ? error : new AggregateException(failure, error);
        }
        if (failure is not null) throw failure;
    }
}
