using Midora.Persistence;
using System.Security.Cryptography;

var packages = new MidoraProjectPackageV1("1.0.0-dev");
foreach (var file in new[] { "Midora.Persistence.dll","Midora.Domain.dll","Midora.Common.dll" })
{
    byte[] Digest(string path) => SHA256.HashData(File.ReadAllBytes(Path.Combine(path, file)));
    if (!Digest(AppContext.BaseDirectory).SequenceEqual(Digest(args[0])))
        throw new InvalidDataException($"Wrong library {file}");
}
foreach (string name in new[] { "A", "B", "Orbit", "Lock", "Denied" })
{
    string path = Path.Combine(args[1], name == "Denied" ? "Restricted" : "Projects", name + ".midora");
    await using var result = await packages.OpenAsync(path);
    var project = result.Project;
    if (name == "Orbit")
    {
        if (project.EventInstruments[0].Name != "Orbit" || project.EventInstruments[0].RootNote != 60)
            throw new InvalidDataException("Wrong instrument.");
    }
    else
    {
        var midi = project.PureMidiTracks.Single().Segments.Single();
        int count = name is "A" or "Lock" ? 2 : 1;
        if (midi.Notes.Count != count || midi.ChannelEvents.Count != count)
            throw new InvalidDataException("Wrong note count.");
    }
    Console.WriteLine("Verified " + name);
}
