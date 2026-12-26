using Midora.CoordinationProbe;

try
{
    if (args is ["--batch-iii-samples", var folder]) return await BatchIIISamples.WriteAsync(folder);
    if (args is ["--playback-samples", var target]) return await PlaybackSamples.WriteAsync(target);
    if (args is ["--playback-audition-sample", var preview]) return await PlaybackSamples.WriteAuditionAsync(preview);
    if (args is ["--open-samples"]) return await OpenSamples.WriteAsync();
    if (args is ["--c3h-samples"]) return await MusicSamples.WriteTrioAsync(includeTiming: true);
    if (args is ["--c3-samples"]) return await MusicSamples.WriteTrioAsync();
    if (args is ["--c2-samples"]) return await MusicSamples.WriteAsync();
    if (args is ["--participant", var run, var child] && Guid.TryParseExact(run, "N", out var id)
        && int.TryParse(child, out int role) && role is (>= 0 and <= 4) or 6 && Console.IsInputRedirected)
    {
        await using var participant = new Participant(new Fixtures(id), role);
        await participant.RunAsync();
        return 0;
    }

    if (args is ["--music-faults"]) return await MusicFaultProbe.RunAsync();
    if (args is ["--music-faults", "reset"]) return await MusicFaultProbe.RunAsync(resetOnly: true);
    if (args is ["--music-baseline"]) return await MusicBaselineProbe.RunAsync();
    bool owners = args is ["--project-owners"];
    bool benchmark = args is ["--project-io"];
    bool resources = args is ["--resources"];
    bool music = args is ["--music"];
    bool released = args is ["--music-released"];
    bool timeline = args is ["--timeline"];
    bool transactions = args is ["--transactions"];
    bool markerLoad = args is ["--marker-load"];
    bool parameterLoad = args is ["--parameter-load"];
    bool structureLoad = args is ["--structure-load"];
    bool arrangementLoad = args is ["--arrangement-load"];
    bool mixedTracks = args is ["--mixed-tracks"];
    bool timingLoad = args is ["--timing-load"];
    bool logical = args is ["--logical-load"];
    bool load = logical || timingLoad || arrangementLoad || structureLoad || markerLoad || parameterLoad || args is ["--music-load"];
    if (args is ["--bulk", ..] and not ["--bulk", _, _, ..])
        throw new ArgumentException("Use --bulk <count> <case> [case ...]. See eng/Testing/BulkEditPerformance.md.");
    bool bulk = args is ["--bulk", _, _, ..];
    bool session = bulk || args is ["--music-guard" or "--music-smoke" or "--music-soak" or "--music-matrix" or "--music-sizes"]
        or ["--music-sizes" or "--music-paste", _];
    if (!owners && !benchmark && !resources && !music && !released && !timeline && !transactions && !load && !mixedTracks && args.Length != 0 && !session)
        throw new ArgumentException("Use no arguments, --project-owners, --project-io, --resources, --music, --music-released, --music-baseline, --music-faults, --timeline, --transactions, --music-guard, --music-smoke, --music-soak, --music-matrix, --music-sizes [family], --music-paste local|same|reopen|cross, --music-load, --mixed-tracks, --marker-load, --parameter-load, --structure-load, --arrangement-load, --timing-load, --logical-load, --playback-samples <new-directory>, --playback-audition-sample <new-directory>, --batch-iii-samples <new-directory>, --open-samples, --c3h-samples, --c2-samples or --c3-samples.");

    var files = new Fixtures(Guid.NewGuid());
    files.Create();
    bool clean = !session;
    bool ownsMidiCopy = false;
    try
    {
        if (session)
        {
            if (bulk && args is ["--bulk", _, "--9kx2", string midi, _, ..])
            {
                BulkProbe.CopyFixture(midi, files, out ownsMidiCopy);
                args = [args[0], args[1], .. args[4..]];
            }
            int exit = bulk ? await BulkProbe.RunAsync(files, args[1], args[2..])
                : await MusicSessionProbe.RunAsync(files, args[0], args.ElementAtOrDefault(1));
            clean = exit == 0;
            return exit;
        }
        if (mixedTracks)
        {
            try { return MusicArrangementProbe.MixedTrackLoad(files); }
            finally { MusicProbe.CleanupStorage(files); }
        }
        if (benchmark) return await ProjectIoProbe.RunAsync(files);
        if (resources) return await ResourceProbe.RunAsync(files);
        if (released) return await MusicProbe.AfterReleaseAsync(files);
        if (music || timeline || transactions || load) return await MusicProbe.RunAsync(files, timeline, transactions, load, markerLoad, parameterLoad, structureLoad, arrangementLoad, timingLoad, logical);
        return await new Probe(files).RunAsync(projectsOnly: owners);
    }
    finally
    {
        // The optional user's MIDI is not diagnostic evidence. Drop only our own
        // CreateNew copy, even when an assertion/guard retains the other fixtures.
        if (ownsMidiCopy)
        {
            files.Verify();
            File.Delete(files.Copy);
        }
        if (clean) files.Cleanup();
        else Console.Error.WriteLine($"Isolated fixture retained: {files.Id:N}");
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
