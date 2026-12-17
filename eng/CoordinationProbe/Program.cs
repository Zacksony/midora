using Midora.CoordinationProbe;

try
{
    if (args is ["--c3h-samples"]) return await MusicSamples.WriteTrioAsync(includeTiming: true);
    if (args is ["--c3-samples"]) return await MusicSamples.WriteTrioAsync();
    if (args is ["--c2-samples"]) return await MusicSamples.WriteAsync();
    if (args is ["--participant", var run, var child] && Guid.TryParseExact(run, "N", out var id)
        && int.TryParse(child, out int role) && role is >= 0 and < 4 && Console.IsInputRedirected)
    {
        await using var participant = new Participant(new Fixtures(id), role);
        await participant.RunAsync();
        return 0;
    }

    bool benchmark = args is ["--project-io"];
    bool resources = args is ["--resources"];
    bool music = args is ["--music"];
    bool timeline = args is ["--timeline"];
    bool transactions = args is ["--transactions"];
    bool markerLoad = args is ["--marker-load"];
    bool parameterLoad = args is ["--parameter-load"];
    bool structureLoad = args is ["--structure-load"];
    bool arrangementLoad = args is ["--arrangement-load"];
    bool timingLoad = args is ["--timing-load"];
    bool logical = args is ["--logical-load"];
    bool load = logical || timingLoad || arrangementLoad || structureLoad || markerLoad || parameterLoad || args is ["--music-load"];
    if (!benchmark && !resources && !music && !timeline && !transactions && !load && args.Length != 0)
        throw new ArgumentException("Use no arguments, --project-io, --resources, --music, --timeline, --transactions, --music-load, --marker-load, --parameter-load, --structure-load, --arrangement-load, --timing-load, --logical-load, --c3h-samples, --c2-samples or --c3-samples.");

    var files = new Fixtures(Guid.NewGuid());
    files.Create();
    try
    {
        if (benchmark) return await ProjectIoProbe.RunAsync(files);
        if (resources) return await ResourceProbe.RunAsync(files);
        if (music || timeline || transactions || load) return await MusicProbe.RunAsync(files, timeline, transactions, load, markerLoad, parameterLoad, structureLoad, arrangementLoad, timingLoad, logical);
        return await new Probe(files).RunAsync();
    }
    finally
    {
        files.Cleanup();
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
