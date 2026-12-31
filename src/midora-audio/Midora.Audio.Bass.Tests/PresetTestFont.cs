using System.Text;

namespace Midora.Audio.Bass.Tests;

// Small independent test tones: same program, different banks. No external
// presets, play device or recordings are needed to check the actual note.
internal static class PresetTestFont
{
    public const int Frames = 12_000;

    public static void Write(string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        void Tag(string code) => writer.Write(Encoding.ASCII.GetBytes(code));
        void Name(string text) => Tag(text.PadRight(20, '\0'));
        void U(params int[] words) { foreach (var word in words) writer.Write((ushort)word); }
        void Chunk(string name, Action fill)
        {
            Tag(name);
            var pos = stream.Position;
            writer.Write(0);
            fill();
            var end = stream.Position;
            stream.Position = pos;
            writer.Write((int)(end - pos - 4));
            stream.Position = end;
            if (end % 2 == 1) writer.Write((byte)0);
        }

        (int Bank, int Program, int Hz)[] tones = [(0, 0, 200), (5, 12, 400), (9, 12, 800)];
        Chunk("RIFF", () =>
        {
            Tag("sfbk");
            Chunk("LIST", () =>
            {
                Tag("INFO");
                Chunk("ifil", () => U(2, 1));
                Chunk("isng", () => Tag("EMU8000\0"));
                Chunk("INAM", () => Tag("Preset test\0"));
            });
            Chunk("LIST", () =>
            {
                Tag("sdta");
                Chunk("smpl", () =>
                {
                    foreach (var tone in tones)
                    {
                        for (int i = 0; i < Frames; i++)
                            writer.Write((short)(4096 * Math.Sin(2 * Math.PI * tone.Hz * i / 48000)));
                        writer.Write(new byte[92]);
                    }
                });
            });
            Chunk("LIST", () =>
            {
                Tag("pdta");
                Chunk("phdr", () =>
                {
                    int bag = 0;
                    foreach (var tone in tones)
                    {
                        Name(tone.Hz + " Hz");
                        U(tone.Program, tone.Bank, bag++);
                        writer.Write(new byte[12]);
                    }
                    Name("EOP"); U(0, 0, bag); writer.Write(new byte[12]);
                });
                Chunk("pbag", () => U(0, 0, 1, 0, 2, 0, 3, 0));
                Chunk("pmod", () => writer.Write(new byte[10]));
                Chunk("pgen", () => U(41, 0, 41, 1, 41, 2, 0, 0));
                Chunk("inst", () =>
                {
                    for (int i = 0; i < tones.Length; i++) { Name("Tone " + i); U(i); }
                    Name("EOI"); U(tones.Length);
                });
                Chunk("ibag", () => U(0, 0, 1, 0, 2, 0, 3, 0));
                Chunk("imod", () => writer.Write(new byte[10]));
                Chunk("igen", () => U(53, 0, 53, 1, 53, 2, 0, 0));
                Chunk("shdr", () =>
                {
                    int pos = 0;
                    foreach (var tone in tones)
                    {
                        Name(tone.Hz + " Hz");
                        writer.Write(pos); writer.Write(pos + Frames);
                        writer.Write(pos + 1200); writer.Write(pos + Frames - 1200);
                        writer.Write(48000); U(60, 0, 1);
                        pos += Frames + 46;
                    }
                    Name("EOS"); writer.Write(new byte[26]);
                });
            });
        });
    }
}
