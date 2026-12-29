#requires -Version 7.2
# Paired measurement build only. Hooks apply to exact, unique source spans.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Destination)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Inject([string] $source, [string] $at, [string] $replace) {
    $at=$at.Replace("`r","")
    $idx=$source.IndexOf($at,[StringComparison]::Ordinal)
    if ($idx -lt 0 -or $source.LastIndexOf($at,[StringComparison]::Ordinal) -ne $idx) {
        throw "Verify the startup probe anchor: $at"
    }
    $source.Replace($at,$replace)
}
$dir=(New-Item -Type Directory -Path "$Destination/startup").FullName
Copy-Item -LiteralPath "$PSScriptRoot/PlaybackStartupTrace.cs" -Destination $dir
$xml=@'
<Project>
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice'">
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackStartupTrace.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-desktop/Midora.Desktop/MainWindow.xaml.cs')).Replace("`r","")
$src=Inject $src '        if (!_session.CanPlayback || _pendingProjectStop || _operationInProgress) return;' '        StartupTrace.Write(2);
        if (!_session.CanPlayback || _pendingProjectStop || _operationInProgress) return;'
$src=Inject $src '            await _session.StartPlaybackAsync();
            if (request != _transportRequest) return;' '            StartupTrace.Write(3);
            await _session.StartPlaybackAsync();
            StartupTrace.Write(4);
            if (request != _transportRequest) return;'
if ($src.Contains("KeyboardGesture? _keyboardGesture")) {
    $src=Inject $src '            gesture = _keyboardGesture = new(sender, e, tempo, project.TicksPerQuarterNote);' '            gesture = _keyboardGesture = new(sender, e, tempo, project.TicksPerQuarterNote);
            StartupTrace.Write(65, e.Gesture, e.Note, e.Velocity);'
    $src=Inject $src '        gesture.Release(e.InputTimeTicks);' '        StartupTrace.Write(66, e.Gesture, e.Note, e.InputTimeTicks);
        gesture.Release(e.InputTimeTicks);'
    $src=Inject $src '            await _session.StartKeyboardPreviewAsync(new EventInstrumentPreviewRequest(' '            StartupTrace.Write(67, e.Gesture, e.Note, e.InputTimeTicks);
            await _session.StartKeyboardPreviewAsync(new EventInstrumentPreviewRequest('
}
[IO.File]::WriteAllText("$dir/MainWindow.xaml.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Desktop'">
  <Compile Remove="MainWindow.xaml.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)MainWindow.xaml.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-core/Midora.Playback/PlaybackController.cs')).Replace("`r","")
if ($src.Contains('StartKeyboardGate(')) {
    $src=Inject $src '                CanonicalCompiledResult result = compileOpen(initialWindowEndTick);' '                StartupTrace.Write(68, (int)taskKind, initialWindowEndTick);
                CanonicalCompiledResult result = compileOpen(initialWindowEndTick);
                StartupTrace.Write(69, result.Fingerprint);'
    $src=Inject $src '            CanonicalCompiledResult compiled = compile();' '            StartupTrace.Write(68, (int)taskKind);
            CanonicalCompiledResult compiled = compile();
            StartupTrace.Write(69, compiled.Fingerprint);'
    $src=Inject $src '            CanonicalCompiledResult continuation = _heldPreviewEndCompiler(' '            StartupTrace.Write(70, consumedFrame, producerFrontier, frozenGateLength);
            CanonicalCompiledResult continuation = _heldPreviewEndCompiler('
    $src=Inject $src '            _activeResult = continuation;' '            StartupTrace.Write(71, effectiveGateEndTick, producerFrontier, frozenGateLength);
            _activeResult = continuation;'
    $src=Inject $src '            auditionBackend.BeginPitchAudition(pitch, velocity, _masterConfiguration);' '            StartupTrace.Write(72, pitch, velocity);
            auditionBackend.BeginPitchAudition(pitch, velocity, _masterConfiguration);'
    # Optional delegates live only in this instrumented PlaybackController.
    # The process setting them owns one bounded, isolated synthetic fixture.
    $src=Inject $src '    public void ScheduleDefaultPlanIfReady() => HandleCompilationChangedForPrewarm(this, EventArgs.Empty);' @'
    public static Func<ProjectCompilationSession, long, long?, int, CanonicalCompiledResult?>? CandidateRange;
    public static Func<ProjectCompilationSession, EventInstrumentPreviewRequest, long, CanonicalCompiledResult?>? CandidateKey;
    public void ScheduleDefaultPlanIfReady()
    {
        if (StartupTrace.Read(6) == 0) HandleCompilationChangedForPrewarm(this, EventArgs.Empty);
    }
'@
    $src=Inject $src '            windowEndTick => new PreviewCompiler().CompileHeldEventInstrumentGateOpen(' @'
            windowEndTick => CandidateKey?.Invoke(_session, request, windowEndTick)
                ?? new PreviewCompiler().CompileHeldEventInstrumentGateOpen(
'@
    [IO.File]::WriteAllText("$dir/PlaybackController.cs",$src,[Text.UTF8Encoding]::new($false))
    $xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Playback'">
  <Compile Remove="PlaybackController.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackController.cs" />
</ItemGroup>
'@
    $src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-desktop/Midora.Desktop/InstrumentPresetAuditionSession.cs')).Replace("`r","")
    if ($src.Contains('key.ReleasedAt =')) {
        $src=Inject $src '            return _revision;' '            StartupTrace.Write(73, _revision, held ? 1 : 0, _latest!.PressedAt);
            return _revision;'
        $released='            key.ReleasedAt = inputTimeTicks ?? Environment.TickCount64 * TimeSpan.TicksPerMillisecond;'
        $src=Inject $src $released ($released+"`n            StartupTrace.Write(74, key.Revision, key.ReleasedAt.Value);")
    } else {
        $src=Inject $src '            return _revision;' '            StartupTrace.Write(73, _revision, held ? 1 : 0);
            return _revision;'
        $src=Inject $src '            key.Released = true;' '            StartupTrace.Write(74, key.Revision);
            key.Released = true;'
    }
    $src=Inject $src '                            target.Start(_owner, value, request.Held, token);' '                            StartupTrace.Write(75, request.Revision);
                            target.Start(_owner, value, request.Held, token);'
    [IO.File]::WriteAllText("$dir/InstrumentPresetAuditionSession.cs",$src,[Text.UTF8Encoding]::new($false))
    $xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Desktop'">
  <Compile Remove="InstrumentPresetAuditionSession.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)InstrumentPresetAuditionSession.cs" />
</ItemGroup>
'@
}
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-core/Midora.Playback/PlaybackController.Preparation.cs')).Replace("`r","")
$src=Inject $src '            SetState(PlaybackState.Preparing);' '            StartupTrace.Write(5);
            SetState(PlaybackState.Preparing);'
if ($src.Contains("TryObserveSourcePublication()")) {
    $src=Inject $src '                    if (!_session.TryObserveSourcePublication())' '                    StartupTrace.Write(6);
                    if (!_session.TryObserveSourcePublication())'
} else {
$src=Inject $src '                    await Task.Run(() => _session.WaitForSourcePublication(token), token);' '                    StartupTrace.Write(6);
                    await Task.Run(() => _session.WaitForSourcePublication(token), token);'
}
$src=Inject $src '                    var current = await _session.EnsureCurrentCompilationAsync(token);' '                    StartupTrace.Write(7);
                    var current = await _session.EnsureCurrentCompilationAsync(token);'
if ($src.Contains("var warm = DefaultPreparationFor(")) {
    $src=Inject $src '        var warm = DefaultPreparationFor(cursorTick, endTick);' '        StartupTrace.Write(8, previousRate);
        var warm = DefaultPreparationFor(cursorTick, endTick);'
    $src=Inject $src '            SupersedeDefaultPreparation();' '            SupersedeDefaultPreparation();
        StartupTrace.Write(9, sampleRate);'
} elseif ($src.Contains("DefaultPreparationFor(")) {
    $src=Inject $src '                await DefaultPreparationFor(cursorTick, endTick).WaitAsync(token);' '                StartupTrace.Write(8);
                await DefaultPreparationFor(cursorTick, endTick).WaitAsync(token);'
    $src=Inject $src '            else DefaultPreparationFor(cursorTick, endTick).GetAwaiter().GetResult();' '            else DefaultPreparationFor(cursorTick, endTick).GetAwaiter().GetResult();
            StartupTrace.Write(9);'
} else {
$src=Inject $src '                Task warm;' '                StartupTrace.Write(8);
                Task warm;'
$src=Inject $src '            else WaitForDefaultPlaybackPreparation();' '            else WaitForDefaultPlaybackPreparation();
            StartupTrace.Write(9);'
}
if ($src.Contains("PrepareTaskOutput(")) {
    $src=Inject $src '        int sampleRate = PrepareTaskOutput(PlaybackTaskKind.MainTimeline, token);' '        StartupTrace.Write(10);
        int sampleRate = PrepareTaskOutput(PlaybackTaskKind.MainTimeline, token);'
} else {
$src=Inject $src '        int sampleRate = PrepareBackend(token);' '        StartupTrace.Write(10);
        int sampleRate = PrepareBackend(token);'
}
$src=Inject $src '        CanonicalCompiledResult result = _session.CompileForPlayback(cursorTick, endTick, token);' '        StartupTrace.Write(11, sampleRate);
        CanonicalCompiledResult result = _session.CompileForPlayback(cursorTick, endTick, token);'
if ($src.Contains("var warm = DefaultPreparationFor(")) {
    $src=Inject $src '        CanonicalCompiledResult result = _session.CompileForPlayback(cursorTick, endTick, token);' @'
        CanonicalCompiledResult result = CandidateRange?.Invoke(_session, cursorTick, endTick, sampleRate)
            ?? _session.CompileForPlayback(cursorTick, endTick, token);
'@
}
$src=Inject $src '        if (result.EndTick < result.StartTick)' '        StartupTrace.Write(12, result.StartTick, result.EndTick);
        if (result.EndTick < result.StartTick)'
$planCall='        MidiRenderPlan plan = _session.GetOrCreateRealtimeRenderPlan(result, sampleRate, _audibleTracks);'
if($src.Contains('_audibleTracks, token);')){ $planCall=$planCall.Replace('_audibleTracks);','_audibleTracks, token);') }
$src=Inject $src $planCall ("        StartupTrace.Write(13);`n"+$planCall)
$src=Inject $src '        return new(result, plan, map);' '        StartupTrace.Write(14);
        return new(result, plan, map);'
$src=Inject $src '                buffered = _backend.IsBuffering;' '                buffered = _backend.IsBuffering;
                StartupTrace.Write(15);'
[IO.File]::WriteAllText("$dir/PlaybackController.Preparation.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Playback'">
  <Compile Remove="PlaybackController.Preparation.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PlaybackController.Preparation.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-core/Midora.Playback/ProjectCompilationSession.cs')).Replace("`r","")
$src=Inject $src '            if (_realtimePlans.TryGetValue(key, out MidiRenderPlan? cached))
            {
                return cached;
            }' '            if (_realtimePlans.TryGetValue(key, out MidiRenderPlan? cached))
            {
                StartupTrace.Write(16, result.StartTick, result.EndTick);
                return cached;
            }'
if ($src.Contains("CreateRealtime(result, sampleRate, token)")) {
    $src=Inject $src '        MidiRenderPlan created = MidiRenderPlanAdapter.CreateRealtime(result, sampleRate, token);' '        StartupTrace.Write(17, result.StartTick, result.EndTick);
        MidiRenderPlan created = MidiRenderPlanAdapter.CreateRealtime(result, sampleRate, token);
        StartupTrace.Write(59, result.StartTick, result.EndTick);'
} else {
$src=Inject $src '        MidiRenderPlan created = MidiRenderPlanAdapter.CreateRealtime(result, sampleRate);' '        StartupTrace.Write(17, result.StartTick, result.EndTick);
        MidiRenderPlan created = MidiRenderPlanAdapter.CreateRealtime(result, sampleRate);'
}
[IO.File]::WriteAllText("$dir/ProjectCompilationSession.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Playback'">
  <Compile Remove="ProjectCompilationSession.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)ProjectCompilationSession.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerHost.cs')).Replace("`r","")
$src=Inject $src '                _control.TryEnqueuePersistentProbe);' '                _control.TryEnqueuePersistentProbe);
                StartupTrace.Write(18, generation);'
$returnProbe='            return new(response.ActualSampleRate, response.ActualDeviceBufferFrameCount)'
if($src.Contains('EndpointId = response.EndpointId')) { $returnProbe+=' { EndpointId = response.EndpointId }' }
$returnProbe+=';'
$src=Inject $src $returnProbe ("            StartupTrace.Write(19, generation);`n"+$returnProbe)
$src=Inject $src '            _activePlaybackGeneration = generation;' '            StartupTrace.Write(20, generation);
            _activePlaybackGeneration = generation;'
[IO.File]::WriteAllText("$dir/PersistentBassMidiAudioWorkerHost.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
  <Compile Remove="PersistentBassMidiAudioWorkerHost.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PersistentBassMidiAudioWorkerHost.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio/Midora.Audio.Bass/PersistentBassMidiAudioWorkerSession.cs')).Replace("`r","")
$src=Inject $src '            if (plan.EventPageProvider is not null) playbackSpanCacheEnabled = false;' '            StartupTrace.Write(21);
            if (plan.EventPageProvider is not null) playbackSpanCacheEnabled = false;'
$src=Inject $src '            plan = _cacheStaging?.Plan ?? plan;' '            plan = _cacheStaging?.Plan ?? plan;
            StartupTrace.Write(22);'
$src=Inject $src '            MidiRenderPlanFile.Write(planPath, plan);' '            MidiRenderPlanFile.Write(planPath, plan);
            StartupTrace.Write(23);'
$src=Inject $src '            WaitUntilPlaybackStarted(preparingTimeout, cancellationToken);' '            WaitUntilPlaybackStarted(preparingTimeout, cancellationToken);
            StartupTrace.Write(26, _generation);'
[IO.File]::WriteAllText("$dir/PersistentBassMidiAudioWorkerSession.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
  <Compile Remove="PersistentBassMidiAudioWorkerSession.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PersistentBassMidiAudioWorkerSession.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio/Midora.Audio/MidiRenderEventStreamProtocol.cs')).Replace("`r","")
$src=Inject $src '        _control.RequestThrough(startupFrames);' '        StartupTrace.Write(24, startupFrames, totalFrameCount);
        _control.RequestThrough(startupFrames);'
$src=Inject $src '                _control.Publish(recordCount, producedThrough, terminal, generation, baseRecordOffset);' '                _control.Publish(recordCount, producedThrough, terminal, generation, baseRecordOffset);
                StartupTrace.Commit(producedThrough, recordCount, terminal, _cancellation.Token);'
$src=Inject $src '                        Volatile.Write(ref _safeThroughFrame, published.ThroughFrame);' '                        if (published.ThroughFrame <= 400000 && published.ThroughFrame != _safeThroughFrame) StartupTrace.Write(27, published.ThroughFrame, _loadedCount);
                        Volatile.Write(ref _safeThroughFrame, published.ThroughFrame);'
[IO.File]::WriteAllText("$dir/MidiRenderEventStreamProtocol.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio'">
  <Compile Remove="MidiRenderEventStreamProtocol.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)MidiRenderEventStreamProtocol.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio/Midora.Audio.Bass.Worker/Program.cs')).Replace("`r","")
$dx2=$src.Contains('using OutputUse use = new(OpenOutput());')
if ($src.Contains('class PreparedOutput')) {
    if ($dx2) {
        $src=Inject $src '                            var handoff = audition.SuspendForFormalPlayback(next);' '                            var handoff = audition.SuspendForFormalPlayback(next);
                            StartupTrace.Write(28, generation);'
    } else {
        $src=Inject $src '                            OutputPurpose purpose = (OutputPurpose)ParseInt32(request[2]);' '                            StartupTrace.Write(28, generation);
                            OutputPurpose purpose = (OutputPurpose)ParseInt32(request[2]);'
    }
    $src=Inject $src '            _device = (BassWasapiOutputDevice)factory.Open(endpoint, new SilentSource(endpoint.AudioFormat));' '            StartupTrace.Write(46);
            _device = (BassWasapiOutputDevice)factory.Open(endpoint, new SilentSource(endpoint.AudioFormat));
            StartupTrace.Write(43);'
    $src=Inject $src '            control.PublishPrepared(_device.Info.AudioFormat.SampleRate, checked((int)_device.ActualBufferFrameCount));' '            StartupTrace.Write(45, _device.Info.AudioFormat.SampleRate, _device.ActualBufferFrameCount);
            control.PublishPrepared(_device.Info.AudioFormat.SampleRate, checked((int)_device.ActualBufferFrameCount));'
} else {
$src=Inject $src '                            _ = RunProbe(probeArgs, control, librariesLoaded: true);' '                            StartupTrace.Write(28, generation);
                            _ = RunProbe(probeArgs, control, librariesLoaded: true);'
}
$src=Inject $src '                        control.PublishPersistentPlaybackAcceptance(generation);' '                        StartupTrace.Arm(generation);
                        control.PublishPersistentPlaybackAcceptance(generation);'
$src=Inject $src '        string? cacheStagingPath = EmptyToNull(args[15]);' '        StartupTrace.Write(30, plan.SampleRate, plan.TotalFrameCount);
        string? cacheStagingPath = EmptyToNull(args[15]);'
$src=Inject $src '        using BassMidiRenderer renderer = new(
            plan,
            persistentSoundFont?.Configurations' '        StartupTrace.Write(31);
        using BassMidiRenderer renderer = new(
            plan,
            persistentSoundFont?.Configurations'
$src=Inject $src '        using PlaybackSpanRenderSource? playbackSpanSource =' '        StartupTrace.Write(32);
        using PlaybackSpanRenderSource? playbackSpanSource ='
$src=Inject $src '        renderWorker.Start();' '        StartupTrace.Write(33, ringCapacityFrames, ring.PrefillFrameCount);
        renderWorker.Start();'
if ($src.Contains('renderer.HasStartupEventPrefix()')) {
    $src=Inject $src '        long startupDeadline = Environment.TickCount64 + 30_000;' '        bool prefixPending = false;
        long startupDeadline = Environment.TickCount64 + 30_000;'
    $src=Inject $src '            if (renderer.HasStartupEventPrefix() && pcmReady) break;' '            if (renderer.HasStartupEventPrefix() && pcmReady) break;
            if (pcmReady && !prefixPending) { prefixPending = true; StartupTrace.Write(55, ring.AvailableFrameCount); }'
}
if ($src.Contains('class PreparedOutput')) {
    $src=Inject $src '        BassWasapiOutputDevice OpenOutput()' '        StartupTrace.Write(34, ring.AvailableFrameCount);
        BassWasapiOutputDevice OpenOutput()'
    if ($dx2) {
        $src=Inject $src '        using OutputUse use = new(OpenOutput());' '        StartupTrace.Write(35);
        using OutputUse use = new(OpenOutput());'
    } else {
    $src=Inject $src '        using BassWasapiOutputDevice output = OpenOutput();' '        StartupTrace.Write(35);
        using BassWasapiOutputDevice output = OpenOutput();'
    }
} else {
$src=Inject $src '        if (CancelBeforeOutput()) return 0;
        BassWasapiOutputDeviceFactory factory = new(
            new BassWasapiAudioOutputDeviceSettings(deviceBufferRequestMilliseconds));' '        StartupTrace.Write(34, ring.AvailableFrameCount);
        if (CancelBeforeOutput()) return 0;
        BassWasapiOutputDeviceFactory factory = new(
            new BassWasapiAudioOutputDeviceSettings(deviceBufferRequestMilliseconds));'
$src=Inject $src '        using BassWasapiOutputDevice output = (BassWasapiOutputDevice)factory.Open(device, ring);' '        StartupTrace.Write(35);
        using BassWasapiOutputDevice output = (BassWasapiOutputDevice)factory.Open(device, ring);'
}
$src=Inject $src '        control.PublishPrepared(expectedSampleRate, checked((int)output.ActualBufferFrameCount));' '        StartupTrace.Write(36, output.ActualBufferFrameCount);
        control.PublishPrepared(expectedSampleRate, checked((int)output.ActualBufferFrameCount));'
$src=Inject $src '        if (CancelBeforeOutput()) return 0;
        output.Start();' '        if (CancelBeforeOutput()) return 0;
        StartupTrace.Write(37, ring.AvailableFrameCount);
        output.Start();
        StartupTrace.Write(38);'
$src=Inject $src '                completed = drain.Poll(output, ring, renderer.TotalFrameCount);' '                if (StartupTrace.Poll) {
                    long begin = System.Diagnostics.Stopwatch.GetTimestamp();
                    var progress = output.ReadProgress();
                    StartupTrace.Observe(progress.Presented, progress.Submitted, begin);
                }
                completed = drain.Poll(output, ring, renderer.TotalFrameCount);'
$src=Inject $src '                    renderer.ReplaceFuturePlan(replacement, frontier);' '                    renderer.ReplaceFuturePlan(replacement, frontier);
                    StartupTrace.Release(frontier);'
if ($dx2) {
$src=Inject $src '        AudioWorkerState terminal = deviceLost ? AudioWorkerState.OutputDeviceUnavailable' '        StartupTrace.Write(52, callbackBytes, GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer), ring.UnderrunCount);
        AudioWorkerState terminal = deviceLost ? AudioWorkerState.OutputDeviceUnavailable'
$src=Inject $src '        if (terminal == AudioWorkerState.Completed && consumed != renderer.TotalFrameCount)' '        StartupTrace.Write(53, consumed, renderer.TotalFrameCount, (int)terminal);
        if (terminal == AudioWorkerState.Completed && consumed != renderer.TotalFrameCount)'
} else {
$src=Inject $src '        AudioWorkerState terminal = output.DeviceLost ? AudioWorkerState.OutputDeviceUnavailable' '        StartupTrace.Write(52, output.CallbackAllocatedBytes, GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer), ring.UnderrunCount);
        AudioWorkerState terminal = output.DeviceLost ? AudioWorkerState.OutputDeviceUnavailable'
$src=Inject $src '        if (terminal == AudioWorkerState.Completed && output.ConsumedFrameCount != renderer.TotalFrameCount)' '        StartupTrace.Write(53, output.ConsumedFrameCount, renderer.TotalFrameCount, (int)terminal);
        if (terminal == AudioWorkerState.Completed && output.ConsumedFrameCount != renderer.TotalFrameCount)'
}
$src=Inject $src '        int actualSampleRate = probe.Info.AudioFormat.SampleRate;' '        StartupTrace.Write(43);
        int actualSampleRate = probe.Info.AudioFormat.SampleRate;'
$src=Inject $src '        probe.Dispose();' '        StartupTrace.Write(44);
        probe.Dispose();'
$src=Inject $src '        control.PublishPrepared(actualSampleRate, actualBufferFrames);' '        StartupTrace.Write(45, actualSampleRate, actualBufferFrames);
        control.PublishPrepared(actualSampleRate, actualBufferFrames);'
$src=Inject $src '        BassWasapiOutputDevice probe = (BassWasapiOutputDevice)factory.Open(device, source);' '        StartupTrace.Write(46);
        BassWasapiOutputDevice probe = (BassWasapiOutputDevice)factory.Open(device, source);'
# Isolated startup subject only. Mode is supplied through the lab's
# private QPC section, not through preferences or the product environment.
if ($src.Contains('class PreparedOutput')) {
if ($dx2) {
# The Worker owns DX2 now. Instrument the actual checkout, deadline and
# callback detach. Other policies remain private counterfactuals.
$src=Inject $src '                BassWasapiOutputDeviceFactory factory = new(new BassWasapiAudioOutputDeviceSettings(requestMs));' @'
                StartupTrace.Write(159);
                BassWasapiOutputDeviceFactory factory = new(new BassWasapiAudioOutputDeviceSettings(requestMs));
'@
$src=Inject $src '            var factory = new BassWasapiOutputDeviceFactory(new BassWasapiAudioOutputDeviceSettings(requestMs));
            var endpoint = SelectDevice(factory, selection, handoff);
            _request = new(selection, requestMs);' @'
            StartupTrace.Write(155);
            var factory = new BassWasapiOutputDeviceFactory(new BassWasapiAudioOutputDeviceSettings(requestMs));
            StartupTrace.Write(156);
            var endpoint = SelectDevice(factory, selection, handoff);
            StartupTrace.Write(157);
            _request = new(selection, requestMs);
'@
$src=Inject $src '        if (BassWasapiOutputDeviceFactory.ResolveHandoff(handoff, requestedDeviceId) is { } resolved)
            return resolved;' @'
        if (StartupTrace.Read(4) is 12 or 13 && BassWasapiOutputDeviceFactory.ResolveHandoff(handoff, requestedDeviceId) is { } resolved)
        {
            StartupTrace.Write(163);
            return resolved;
        }
'@
$src=Inject $src '                _source = new PitchAuditionSource(fonts, _output.Info.AudioFormat.SampleRate,' @'
                StartupTrace.Write(158);
                _source = new PitchAuditionSource(fonts, _output.Info.AudioFormat.SampleRate,
'@
$src=Inject $src '        private BassWasapiOutputDevice? _device;' @'
        private BassWasapiOutputDevice? _device;
        private OutputPurpose owner;
        private static bool MeasureReuse(OutputPurpose purpose) =>
            StartupTrace.Read(4) is 12 or 13 ||
            StartupTrace.Read(4) is 2 or 3 && purpose == OutputPurpose.Playback;
'@
$src=Inject $src '            _device = idle.Take(new(selection, requestMs));' @'
            if (!MeasureReuse(purpose)) idle.Release();
            owner = purpose;
            _device = idle.Take(new(selection, requestMs));
'@
$src=Inject $src '            device.BindPreparedSource(source, selection is null);' @'
            if (StartupTrace.Read(5) == 2)
                throw new MidoraAudioDeviceException("Injected format mismatch after negotiation.");
            device.BindPreparedSource(source, selection is null);
'@
$src=Inject $src '                if (prepared is not null && flushOnStop && !ring.ProducerFaulted &&' @'
                if (prepared is not null && prepared.MeasureReturn && flushOnStop && !ring.ProducerFaulted &&
'@
$src=Inject $src '        public bool ReturnStopped(' '        public bool MeasureReturn => MeasureReuse(owner);
        public bool ReturnStopped('
$src=Inject $src '                        prepared.Dispose();
                        PublishPersistentResponse(' '                        if (prepared.Pending) prepared.Dispose();
                        PublishPersistentResponse('
$slot=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/StoppedOutputSlot.cs')).Replace("`r","")
$slot=Inject $slot '    private long _stopped;' @'
    private long _stopped;
    private long owner, count;
    private static bool Session => StartupTrace.Read(4) is 3 or 13;
    private long Age => (long)_clock.GetElapsedTime(_stopped).TotalMilliseconds;
'@
$src=Inject $src '            owner = purpose;' '            StartupTrace.Flag(30, (int)purpose);
            owner = purpose;'
$src=Inject $src '                        stoppedMetrics = metrics;' '                        StartupTrace.Flag(31, metrics.CallbackCount);
                        stoppedMetrics = metrics;'
$slot=Inject $slot '            Arm(remaining);' '            if (!Session) Arm(remaining);'
$slot=Inject $slot '            _idle = device;' '            _idle = device;
            owner = StartupTrace.Read(30);
            count = StartupTrace.Read(31);
            StartupTrace.Write(56, owner, Environment.TickCount64, count);'
$slot=Inject $slot '                device.CanReserveAgain(request.Selection is null) && !TryExpire())' '                StartupTrace.Read(5) != 1 && device.CanReserveAgain(request.Selection is null) && !TryExpire())'
$slot=Inject $slot '                return device;' '                StartupTrace.Write(57, owner, StartupTrace.Read(30), Age);
                return device;'
$slot=Inject $slot '!_idle.ReuseInvalidated && _clock.GetElapsedTime(_stopped) < Lifetime' '!_idle.ReuseInvalidated && (Session || _clock.GetElapsedTime(_stopped) < Lifetime)'
$slot=Inject $slot '            device.Dispose();' '            StartupTrace.Write(58, device.ReuseInvalidated ? 2 : !Session && Age >= 5000 ? 1 : StartupTrace.Read(5) == 1 ? 4 : 5, Age, count);
            device.Dispose();'
# Block only the isolated worker between Bind and the final cancellation
# check; wait for its own real Stop command, never guess arrival by delay.
$src=Inject $src '        if (CancelBeforeOutput()) return 0;
        StartupTrace.Write(37, ring.AvailableFrameCount);' @'
        if (StartupTrace.Read(5) == 4)
        {
            StartupTrace.Write(153, output.ConsumedFrameCount, output.CallbackCount);
            if (!SpinWait.SpinUntil(() => control.HasPendingStopCommand(), 15000))
                throw new TimeoutException("The bound-output cancellation was not received.");
        }
        if (CancelBeforeOutput()) return 0;
        StartupTrace.Write(37, ring.AvailableFrameCount);
'@
$src=Inject $src '                boundOutput.Dispose();' '                boundOutput.Dispose();
                StartupTrace.Write(154, boundOutput.ConsumedFrameCount, boundOutput.CallbackCount, boundOutput.CleanupErrorCode);'
# Synthetic long finalization only in the isolated lease stress schedule.
$src=Inject $src '        if (!use.Transferred) output.Dispose();' @'
        if (use.Transferred && StartupTrace.Read(5) == 3)
        {
            StartupTrace.Write(151);
            Thread.Sleep(5600);
            StartupTrace.Write(152);
        }
        if (!use.Transferred) output.Dispose();
'@
$slot=Inject $slot '            if (device.CleanupFaulted)' '            StartupTrace.Write(150, Age, device.CleanupErrorCode);
            if (device.CleanupFaulted)'
[IO.File]::WriteAllText("$dir/StoppedOutputSlot.cs",$slot,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice.BassWasapi'">
  <Compile Remove="Internals/StoppedOutputSlot.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)StoppedOutputSlot.cs" />
</ItemGroup>
'@
} else {
$src=Inject $src '        private BassWasapiOutputDevice? _device;' @'
        private BassWasapiOutputDevice? _device;
        private BassWasapiOutputDevice? idle;
        private long stopped;
        private OutputPurpose owner;
        private static long Mode => StartupTrace.Read(4);
        private static bool Enabled(OutputPurpose kind) => Mode is 2 or 3 or 12 or 13 &&
            (kind == OutputPurpose.Playback || Mode >= 12 && kind == OutputPurpose.Preview);

        public void Poll()
        {
            if (idle == null) return;
            if (idle.DeviceLost || idle.DefaultDeviceChanged || idle.CallbackFaulted || idle.DeviceListChanged)
                Expire(2);
            else if (Mode is 2 or 12 && Environment.TickCount64 - stopped >= 5000)
                Expire(1);
        }
        public void Expire(int reason)
        {
            if (idle == null) return;
            var old = idle;
            idle = null;
            StartupTrace.Write(58, reason, Environment.TickCount64 - stopped, old.CallbackCount);
            old.Dispose();
            if (old.CleanupFaulted) throw new MidoraAudioDeviceException("Idle cleanup failed.");
        }

        private bool Reacquire(SharedAudioWorkerControl control, long generation,
            string? selection, int requestMs, OutputPurpose purpose)
        {
            Poll();
            if (idle == null) return false;
            if (!Enabled(purpose) || _selection != selection || requestMs != _requestMs)
            {
                Expire(3);
                return false;
            }
            int inject = (int)StartupTrace.Read(5);
            try
            {
                if (inject == 1) throw new MidoraAudioDeviceException("Injected invalidation.");
                idle.BindPreparedSource(new SilentSource(idle.Info.AudioFormat), selection is null);
            }
            catch (MidoraAudioDeviceException) { Expire(4); return false; }
            _device = idle;
            idle = null;
            _generation = generation;
            StartupTrace.Write(57, (int)owner, (int)purpose, Environment.TickCount64 - stopped);
            control.PublishPrepared(_device.Info.AudioFormat.SampleRate, checked((int)_device.ActualBufferFrameCount));
            return true;
        }

        public sealed class Use(BassWasapiOutputDevice output, PreparedOutput? slot) : IDisposable
        {
            private bool retired;
            public bool Retain => slot != null && Enabled(slot.owner);
            public void Complete(long at)
            {
                if (!Retain || output.DeviceLost || output.DefaultDeviceChanged || output.CallbackFaulted ||
                    output.CleanupFaulted || output.DeviceListChanged || at == 0) return;
                long callbacks = output.CallbackCount;
                output.Park(new SilentSource(output.Info.AudioFormat));
                slot!.stopped = at;
                slot.idle = output;
                retired = true;
                StartupTrace.Write(56, (int)slot.owner, at, callbacks);
            }
            public void Dispose() { if (!retired) output.Dispose(); }
        }
'@
$src=Inject $src '            BassWasapiOutputDeviceFactory factory = new(new BassWasapiAudioOutputDeviceSettings(requestMs));' @'
            if (Reacquire(control, generation, selection, requestMs, purpose)) { owner = purpose; return; }
            owner = purpose;
            BassWasapiOutputDeviceFactory factory = new(new BassWasapiAudioOutputDeviceSettings(requestMs));
'@
$src=Inject $src '            device.BindPreparedSource(source, selection is null);' @'
            if (StartupTrace.Read(5) == 2)
                throw new MidoraAudioDeviceException("Injected format mismatch after negotiation.");
            device.BindPreparedSource(source, selection is null);
'@
$src=Inject $src '            var output = _device;' '            Expire(5);
            var output = _device;'
$src=Inject $src '            if (!control.TryDequeue(out AudioWorkerControlCommand command))' '            prepared.Poll();
            if (!control.TryDequeue(out AudioWorkerControlCommand command))'
$src=Inject $src '                        prepared.Dispose();
                        PublishPersistentResponse(
                            control,
                            exchangeDirectory,
                            generation,
                            new(true, 0, 0, string.Empty));' '                        if (prepared.Pending) prepared.Dispose();
                        PublishPersistentResponse(
                            control,
                            exchangeDirectory,
                            generation,
                            new(true, 0, 0, string.Empty));'
$src=Inject $src '                    case AudioWorkerControlCommandKind.PitchAuditionNoteOn:' '                    case AudioWorkerControlCommandKind.PitchAuditionNoteOn:
                        prepared.Expire(6);'
$src=Inject $src '                                string[] probeArgs = ["probe", control.Name, nativeDirectory, request[0], request[1]];' '                                prepared.Expire(7);
                                string[] probeArgs = ["probe", control.Name, nativeDirectory, request[0], request[1]];'
$src=Inject $src '        using BassWasapiOutputDevice output = OpenOutput();' '        BassWasapiOutputDevice output = OpenOutput();
        using var use = new PreparedOutput.Use(output, prepared);
        long resetAt = 0;'
$src=Inject $src '                output.Stop(flushOnStop);' '                output.Stop(flushOnStop);
                if (flushOnStop) resetAt = Environment.TickCount64;'
$src=Inject $src '        output.Dispose();
        if (!output.DeviceLost && (output.CallbackFaulted || output.CleanupFaulted' '        if (!use.Retain) output.Dispose();
        if (!output.DeviceLost && (output.CallbackFaulted || output.CleanupFaulted'
$src=Inject $src '            GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));
        return 0;
    }

    private static void ConsumePrioritizedStop' '            GetRenderingAllocatedBytes(renderWorker, rollingSource, renderer));
        use.Complete(resetAt);
        return 0;
    }

    private static void ConsumePrioritizedStop'
}
$was=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/BassWasapiOutputDevice.cs')).Replace("`r","")
if (!$dx2) {
$was=Inject $was '    public void Start()' @'
    internal void Park(IAudioRenderSource placeholder)
    {
        ThrowIfDisposed();
        SetCurrentDeviceOrThrow();
        if (BASSWASAPI.Lock(1) == 0) ThrowBassWasapiError("BASS_WASAPI_Lock(park)");
        try
        {
            if (_isStarted || _timeline.Enabled || CallbackFaulted || DeviceLost || BASSWASAPI.IsStarted() != 0)
                throw new MidoraAudioDeviceException("Output not quiescent at retirement.");
            _timeline.Reset(0);
            Volatile.Write(ref _audioRenderSource, placeholder);
            _callbackCount = _callbackAllocatedBytes = _lastCallbackFrameCount = 0;
        }
        finally { if (BASSWASAPI.Lock(0) == 0) ThrowBassWasapiError("BASS_WASAPI_Unlock(park)"); }
    }

    public void Start()
'@
}
# DH: isolate fresh endpoint lookup by the most recently resolved index.
# Only the probe can enter this path; never opt a product session into it.
$was=Inject $was '    public void Start()' @'
    private static int lastIndex = -1;
    private static AudioOutputDeviceInfo? lastInfo;

    internal static AudioOutputDeviceInfo? QueryKnownEndpoint(string? requested)
    {
        if (StartupTrace.Read(4) != 21 || lastIndex < 0 || lastInfo is not { } previous ||
            !(requested is null ? previous.IsSystemDefault : requested == previous.Id)) return null;
        BASSWASAPI.BASS_WASAPI_DEVICEINFO endpoint;
        if (BASSWASAPI.GetDeviceInfo((uint)lastIndex, &endpoint) == 0)
        {
            BassWasapiOutputDeviceFactory.ValidateEnumerationTerminalError(BassErrorCode());
            return null;
        }
        if (!BassWasapiOutputDeviceFactory.IsEligibleOutputDevice(endpoint.flags)
            || !string.Equals(Marshal.PtrToStringUTF8((nint)endpoint.id), previous.Id, StringComparison.Ordinal)
            || endpoint.mixfreq != previous.AudioFormat.SampleRate
            || previous.IsSystemDefault != ((endpoint.flags & BASSWASAPI.BASS_DEVICE_DEFAULT) != 0)) return null;
        StartupTrace.Write(76);
        return previous;
    }

    public void Start()
'@
$find=if ($dx2) { '        FindDeviceOrThrow(_info.Id, out var endpoint, out _deviceIndex);' } else { '        FindDeviceOrThrow(_info.Id, out _, out _deviceIndex);' }
$was=Inject $was $find ($find+"`n"+'        if (StartupTrace.Read(4) == 21) { lastIndex = _deviceIndex; lastInfo = _info; }')
$src=Inject $src '        IReadOnlyList<AudioOutputDeviceInfo> devices = factory.GetDevices();
        AudioOutputDeviceInfo? device = requestedDeviceId is null' '        if (BassWasapiOutputDevice.QueryKnownEndpoint(requestedDeviceId) is { } exact) return exact;
        IReadOnlyList<AudioOutputDeviceInfo> devices = factory.GetDevices();
        AudioOutputDeviceInfo? device = requestedDeviceId is null'
if ($dx2) {
    # Preparation thread only. Separate the name/ID enumeration, selected
    # index lookup and actual Init; a slow pitch handoff need not be Free.
    $was=Inject $was '        _mixChannelCount = endpoint.mixchans;' '        StartupTrace.Write(160);
        _mixChannelCount = endpoint.mixchans;'
    $was=Inject $was '            initialized = BASSWASAPI.Init(' '            StartupTrace.Write(161);
            initialized = BASSWASAPI.Init('
    $was=Inject $was '        _isInitialized = true;' '        StartupTrace.Write(162);
        _isInitialized = true;'
}
[IO.File]::WriteAllText("$dir/BassWasapiOutputDevice.cs",$was,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice.BassWasapi'">
  <Compile Remove="Internals/BassWasapiOutputDevice.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)BassWasapiOutputDevice.cs" />
</ItemGroup>
'@
}
if ($src.Contains('PitchAuditionSource?')) {
$src=Inject $src '                    output.Dispose(); // flush, stop callbacks and detach before the decoder is released' '                    output.Dispose(); // flush, stop callbacks and detach before the decoder is released
                    StartupTrace.Write(64, output.CallbackAllocatedBytes, source?.ShortReads ?? 0, output.CallbackCount);'
$src=Inject $src '        public void End() => _source?.End();' '        public void End() { _source?.End(); StartupTrace.Write(63); }'
$src=Inject $src '                _source.Update(pitch, velocity);' '                StartupTrace.Write(60, voices, (long)volumeDecibels, _output.Info.AudioFormat.SampleRate);
                _source.Update(pitch, velocity);'
$pitch=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio/Midora.Audio.Bass/PitchAuditionSource.cs')).Replace("`r","")
$pitch=Inject $pitch '        Interlocked.Exchange(ref _active, next);' '        StartupTrace.Write(61, pitch, velocity, target.Written);
        Interlocked.Exchange(ref _active, next);'
$pitch=Inject $pitch '                Volatile.Write(ref bank.Read, read + copied);' '                if (read == 0 && copied > 0) StartupTrace.Write(62, copied, requestedFrameCount, active);
                Volatile.Write(ref bank.Read, read + copied);'
[IO.File]::WriteAllText("$dir/PitchAuditionSource.cs",$pitch,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
  <Compile Remove="PitchAuditionSource.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)PitchAuditionSource.cs" />
</ItemGroup>
'@
}
[IO.File]::WriteAllText("$dir/Program.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass.Worker'">
  <Compile Remove="Program.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)Program.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio/Midora.Audio.Bass/Internals/BassMidiPort.cs')).Replace("`r","")
$src=Inject $src '            PreloadReferencedPresets();' '            StartupTrace.Write(49);
            PreloadReferencedPresets();
            StartupTrace.Write(50);'
[IO.File]::WriteAllText("$dir/BassMidiPort.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.Audio.Bass'">
  <Compile Remove="Internals/BassMidiPort.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)BassMidiPort.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio-device/Midora.AudioDevice/AudioFrameRingBuffer.cs')).Replace("`r","")
$src=Inject $src '            Interlocked.Increment(ref _underrunCount);' '            StartupTrace.Write(51, read, availableFrames, requestedFrameCount);
            Interlocked.Increment(ref _underrunCount);'
[IO.File]::WriteAllText("$dir/AudioFrameRingBuffer.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice'">
  <Compile Remove="AudioFrameRingBuffer.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)AudioFrameRingBuffer.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio-device/Midora.AudioDevice/AudioRenderAheadWorker.cs')).Replace("`r","")
$src=Inject $src '                AudioPullResult result = _source.PullFrames(_workBuffer, requested);' '                AudioPullResult result = _source.PullFrames(_workBuffer, requested);
                if (result.FrameCount > 0 && _destination.WritePositionFrame == 0) StartupTrace.Write(54, requested, result.FrameCount);'
[IO.File]::WriteAllText("$dir/AudioRenderAheadWorker.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice'">
  <Compile Remove="AudioRenderAheadWorker.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)AudioRenderAheadWorker.cs" />
</ItemGroup>
'@
$src=[IO.File]::ReadAllText((Resolve-Path -LiteralPath 'src/midora-audio-device/Midora.AudioDevice.BassWasapi/Internals/OutputSubmissionTimeline.cs')).Replace("`r","")
$src=Inject $src '        Append(requested, pull.FrameCount);' '        Append(requested, pull.FrameCount);
        StartupTrace.Block(requested, pull.FrameCount, _submitted, _content);'
[IO.File]::WriteAllText("$dir/OutputSubmissionTimeline.cs",$src,[Text.UTF8Encoding]::new($false))
$xml+=@'
<ItemGroup Condition="'$(MSBuildProjectName)' == 'Midora.AudioDevice.BassWasapi'">
  <Compile Remove="Internals/OutputSubmissionTimeline.cs" />
  <Compile Include="$(MSBuildThisFileDirectory)OutputSubmissionTimeline.cs" />
</ItemGroup>
'@
[IO.File]::WriteAllText("$dir/Startup.targets",$xml+"</Project>",[Text.UTF8Encoding]::new($false))
