using Midora.Application;
using Midora.Audio.Bass.Tests.Console;
using Midora.Compiler;
using Midora.Domain;
using Midora.Midi;
using Midora.Playback;

namespace Midora.Audio.Bass.Tests;

public sealed partial class BassMidiRendererIntegrationTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void AdoptedBankIsLoadedBeforeANewNoteAndRemainsAudible(bool persistent, bool repeat, bool mapped)
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        var dir = Directory.CreateTempSubdirectory("midora-audio-presets-");
        try
        {
            string path = Path.Combine(dir.FullName, "keys.sf2");
            PresetTestFont.Write(path);
            byte lsb = mapped ? (byte)7 : (byte)0;
            SoundFontConfiguration[] fonts = mapped
                ? [new(path, new(5, lsb, 12)), new(path, new(9, lsb, 12))]
                : [new(path, null)];
            ScheduledMidiMessage[] events =
            [
                new(0, MidiMessage.ControlChange(0, 0, 5)),
                new(0, MidiMessage.ControlChange(0, 32, lsb)),
                new(0, MidiMessage.ProgramChange(0, 12)),
                new(50, MidiMessage.ControlChange(0, 0, 9)),
                repeat ? new(100, MidiMessage.ProgramChange(0, 12)) : new(100, MidiMessage.ControlChange(0, 11, 127)),
                new(150, MidiMessage.NoteOn(0, 60, 100)),
                new(4800, MidiMessage.NoteOff(0, 60, 0))
            ];
            MidiRenderPlan plan = new(SampleRate, 5200, [new MidiPortRenderPlan(0, events)]);
            Assert.Equal([0, (repeat ? 9 : 5) * 128 + 12], plan.ReferencedPresetKeys.ToArray());
            if (!persistent)
            {
                CheckTone(RenderWithSoundFonts(plan, fonts), 150, 400);
                return;
            }

            using var font = new PersistentBassMidiSoundFont(fonts);
            if (mapped)
            {
                AssertPrepared(font, 0, 5 * 128 + 12);
                AssertPrepared(font, 1, 9 * 128 + 12);
            }
            else AssertPrepared(font, 0, 0);
            for (int pass = 0; pass < 2; pass++)
            {
                using var decoder = new BassMidiRenderer(plan, fonts,
                    new(256, 256), new(0, 1, 100, limiterEnabled: false), null, 1, null, font);
                if (mapped)
                {
                    AssertPrepared(font, 0, 5 * 128 + 12);
                    AssertPrepared(font, 1, 9 * 128 + 12);
                }
                else AssertPrepared(font, 0, 0, (repeat ? 9 : 5) * 128 + 12);
                var samples = new float[2 * 4800];
                AdvanceDecoder(decoder, 4800, samples);
                CheckTone(samples, 150, repeat ? 800 : 400);
            }
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MappedSfzAndMissingBankUseNativeSourceOrFallbackBeforeTheFirstPull(bool sfz)
    {
        NativeAudioIntegrationEnvironment.LoadBassMidi();
        var dir = Directory.CreateTempSubdirectory("midora-source-presets-");
        try
        {
            string path = Path.Combine(dir.FullName, sfz ? "tone.sfz" : "fallback.sf2");
            byte program = sfz ? (byte)12 : (byte)0;
            if (sfz)
            {
                WriteTestWave(Path.Combine(dir.FullName, "tone.wav"));
                File.WriteAllText(path, "<region> sample=tone.wav key=60 pitch_keycenter=60");
            }
            else
            {
                File.WriteAllBytes(path, [0, 1, 2, 3]);
                var failure = Assert.Throws<MidoraAudioException>(() => new PersistentBassMidiSoundFont(path));
                Assert.Contains("BASS_MIDI_FontInit", failure.Message);
                File.Delete(path);
                PresetTestFont.Write(path);
            }
            SoundFontConfiguration[] fonts = [new(path, sfz ? new(11, 0, program) : null)];
            ScheduledMidiMessage[] events =
            [
                new(0, MidiMessage.ControlChange(0, 0, 11)),
                new(0, MidiMessage.ProgramChange(0, program)),
                new(50, MidiMessage.ControlChange(0, 0, 5)),
                new(150, MidiMessage.NoteOn(0, 60, 100)),
                new(4800, MidiMessage.NoteOff(0, 60, 0))
            ];
            MidiRenderPlan plan = new(SampleRate, 5200, [new MidiPortRenderPlan(0, events)]);
            Assert.Equal([0, 11 * 128 + program], plan.ReferencedPresetKeys.ToArray());
            using var font = new PersistentBassMidiSoundFont(fonts);
            AssertPrepared(font, 0, 0);
            using var decoder = new BassMidiRenderer(plan, fonts, new(256, 256),
                new(0, 1, 100, limiterEnabled: false), null, 1, null, font);
            if (sfz) AssertPrepared(font, 0, 0);
            else Assert.True(font.GetPreparedPresets(0).AllPresetsLoaded);
            var samples = new float[2 * 4800];
            AdvanceDecoder(decoder, 4800, samples);
            CheckTone(samples, 150, sfz ? 440 : 200);
        }
        finally { dir.Delete(true); }
    }

    private static void AssertPrepared(PersistentBassMidiSoundFont font, int index, params int[] expected)
    {
        var (fallback, prepared) = font.GetPreparedPresets(index);
        Assert.False(fallback);
        Assert.Equal(expected, prepared);
    }

    private static void CheckTone(float[] samples, int frame, int hz)
    {
        // Count positive crossings over 75 ms after the initial transient.
        int crossings = 0;
        int start = (frame + 480) * 2;
        for (int i = start; i < start + 3600 * 2; i += 2)
            if (samples[i] > 0 && samples[i - 2] <= 0) crossings++;
        int expected = hz * 75 / 1000;
        Assert.InRange(crossings, expected - 1, expected + 1);
    }
}
