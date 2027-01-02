#Requires -Version 7.2
<#
.SYNOPSIS
Silent edit correctness gates. Quick needs no private MIDI; Full adds command,
history, mixed selection, presentation, persistence and clipboard suites.
#>
[CmdletBinding()]
param(
    [ValidateSet('Quick','Full')][string] $Suite = 'Quick',
    [string] $Midi,
    [ValidateRange(1,20)][int] $Repeat = 1
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use Windows x64.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$fixture = '948fdddfff2f050c1b4e70f240b6138e5ba10939030a82286e149ddcb93e6249'
if ($Midi) {
    $Midi = (Resolve-Path -LiteralPath $Midi).Path
    if ((Get-FileHash -LiteralPath $Midi -Algorithm SHA256).Hash -ne $fixture) { throw 'Not the expected 9KX2 fixture.' }
}

$groups = @(
    @{
        Name = 'Presentation'; Project = 'src/midora-desktop/Midora.Desktop.Presentation.Tests'
        Required = @('CompressedMidoraIdSetTests')
        Full = @('WorkspaceSelectionDiagnosticsTests','WorkspaceSelectionScalabilityTests',
            'WorkspaceTimelineSelectionContextTests','TimelineEventContextGestureTests','TimelineA3GestureTests',
            'TimelineRenderingTests.OverviewThumbKeepsBothResizeZonesAndTheMiddleEvenAtMinimumWidth',
            'TimelineRenderingTests.OverviewFrozenWindowIsReversibleAcrossTheInt64AxisWithoutPerMoveAllocation',
            'TimelineRenderingTests.OverviewWiderThanMusicKeepsItsRightGripAtReleaseUntilTheSourceChanges',
            'TimelineRenderingTests.OverviewNavigationCancelsRestoresAndKeepsItsSummaryWhileZooming',
            'TimelineA3GestureTests.TimeRangePixelsStayInsideTheLowerBandAtEveryDpi',
            'TimelineA3GestureTests.TimeRangePreviewRepaintsOnlyWhenTheSnappedRangeChanges',
            'TimelineA3GestureTests.TimeRangeGripDoesNotPaintOverArrangementBarNumbers',
            'TimelineA3GestureTests.TimeRangeBoundsAreStableAcrossInt64WithoutPerMoveAllocation',
            'TimelineA3GestureTests.TimeRangeDragsCommitOnlyOnReleaseAndKeepRulerNavigation')
    }
    @{
        Name = 'Desktop'; Project = 'src/midora-desktop/Midora.Desktop.Tests'
        Required = @('EditSelectionCorrectnessTests','SegmentStripCommandTests',
            'TimelineObjectListTests.SameTickDirectListDistinguishesInterleavedAndRebuiltOnsets',
            'TimelineObjectListTests.SameTickListVisibilityAndFilteringDoNotChangeEditingOrRestoreOldOrder',
            'SegmentStripPersistenceTests.ActiveSiblingAndColdCopyRetainPerTrackAndPerSegmentValues',
            'ClipboardSelectionRoutingTests.StripClipboardUsesOnlyItsOwnTrackSelectionAndUnsnappedPlacement',
            'ClipboardSelectionRoutingTests.StripClipboardAcrossProjectsReviewsLossAndRechecksFrozenDestination',
            'SelectionPresentationLifecycleTests.CollisionSelectionSurvivesDeferredViewsAndRejectsOldMarquee',
            'WpfInteractionRegressionTests.FirstEditBookmarksLargePersistentSelectionWithoutCopyingEveryId',
            'WpfInteractionRegressionTests.SelectionHistoryCapturesThePostRebuildSelectionForRedo')
        Full = @('SelectionPresentationLifecycleTests','TimelineObjectSelectionTests','SegmentStripEditTests',
            'SegmentStripPersistenceTests','SegmentStripTests','SegmentTrackNavigationTests','WorkspaceNavigationRoundTripTests',
            'OverviewAxisTests','TimelineLoopTests','SegmentStripTests.LocatePianoOnlyCentersTheCurrentCroppedSegmentOnce',
            'WpfInteractionRegressionTests','PureMidiPagedPresentationTests','SelectionUiFailureReproductionTests',
            'ClipboardSelectionRoutingTests','Stage4DesktopSelectionIntegrationTests',
            'TimelineObjectListTests','InstrumentChangeListTests','WorkspaceStateB1Tests',
            'EditingFeedbackTests.MidiOrderFeedbackOnlyForPublishedChanges',
            # TimelineObjectFilterTests.cs shares the TimelineObjectListTests partial class.
            'TimelineObjectListTests.InvalidTermsRejectTheWholeFilter',
            'TimelineObjectListTests.RangesAreInclusiveStartOnlyAndDoNotReduceLargeTicksToDoubles',
            'TimelineObjectListTests.BendListLabelAndFilterUseTheSameSignedScale',
            'TimelineObjectListTests.TypedFilterFollowsDisplayDomainsAndRequiresRealFields',
            'TimelineObjectListTests.FilterMatchesReferenceSortThroughSparseAndDensePagesAndLocatesByIdentity',
            'TimelineObjectListTests.FilteringMillionRowsSupportsDeepSeekSelectionAndCancellationWithBoundedIndex',
            'TimelineGenerationIntegrationTests','TimelineTypedSelectionSourceMappingTests',
            'SelectionReadOptimizationTests','TimelineCommandTargetTests','InstrumentChangeSelectionStateTests')
    }
    @{
        Name = 'Application'; Project = 'src/midora-core/Midora.Application.Tests'
        Required = @('ExactTimelineCollisionPolicyTests','MixedTimelineSelectionCommandsTests',
            'DirectMidiOrderTests.NewProgramAndBankAlwaysReachFirstOnset',
            'DirectMidiOrderTests.ExistingInterleaveSurvivesVelocityAndGateChangesAndRangeStarts',
            'DirectMidiOrderTests.TwoProgramChangesMustNotMoveAheadOfBothNotes',
            'DirectMidiOrderTests.QuantizationWinnerUsesPublishedOrderNotNewOrOriginalOrder',
            'PagedTimelineCacheConcurrencyTests')
        Full = @(
            'BoundedDirectMidiNoteEditTests','BoundedDirectMidiEventEditTests','BoundedDirectMidiAppendTests',
            'InstrumentChangeTests.SplitFreshMidiRootsCannotReviveMovedGroupsOnTheLeft',
            'BoundedDirectMidiSplitJoinTests','BoundedDirectMidiSegmentTransformTests','BoundedEditRoundTripTests',
            'BoundedLogicalNoteCommandTests','BoundedPointCommandTests','BoundedEditStorageTests',
            'ProjectAdvancedTimelineEditCommandsTests','ProjectAdvancedTimelineEditIntegrationTests',
            'ProjectAdvancedTimelineRootSwapProductionTests','ProjectBatchTimelineEditCommandsTests',
            'ProjectTimelineSelectionReaderTests','ProjectTimelineReadPreparationTests',
            'ProjectTimelineOwnerRevisionGateTests','ProjectStage4TimelineChangeSetTests',
            'ProjectSelectionTransformEditCommandsTests','ProjectMultiOwnerAdvancedEditCommandsTests',
            'DirectBulkEditTests','DirectMidiOrderTests','DirectMidiPlacementScaleTests','DirectMidiOrderLocalityTests',
            'MusicTimelineTests.SameTickWholeTrackRoundingKeepsEarlierChordBeforeLaterReleases',
            'DirectMidiOrderTests.SameIdentityAndValuesNewOrderInvalidatesRangeAudioAndExportButNotOldLeases',
            'DirectMidiOrderTests.PresetIndexLosesOnlySupersededOnsetsAndKeepsPendingBankAcrossRanges',
            'DirectMidiOrderTests.GlobalTrackOrderBeatsLocalOrderAcrossEveryConsumer',
            'DirectMidiOrderTests.AcceptanceFixturesCompileAndPreserveSourceOrderAcrossPackageLoad',
            'DirectMidiOrderTests.LaterEditsUsePublishedOrdersEvenAfterSavingAndReopening',
            'DirectMidiOrderTests.UnsafeSecondReleaseDoesNotPublishFirstOwnerOrLeakFallback',
            'DirectMidiOrderTests.UnsafeInstrumentLandingIsAtomicEvenAfterOverwritingProgram',
            'DirectMidiOrderTests.DuplicateWinnersPrecedePlacementAndIgnoreSelectionEnumeration',
            'DirectMidiOrderTests.DirectCompetitionDenseBitmapAndSpillAgreeOnFirstAttack',
            'DirectMidiOrderTests.DirectCompetitionDoesNotDependOnOtherKindsOfPadding',
            'DirectMidiOrderTests.DirectCompetitionKeepsLaneTotalsThroughRetargetAndSameLaneCorrection',
            'DirectMidiOrderTests.DirectCompetitionUsesOriginalClockBeforeExplicitOrder',
            'DirectMidiOrderTests.DirectCompetitionUsesOriginalRawOffTieNotNewVelocity',
            'DirectMidiOrderTests.DirectCompetitionUsesSourceIdentityAtTheOrderLimitAcrossRuns',
            'DirectMidiOrderTests.SelectionProbeCannotContributeASecondWarningOrRetainProvisionalPages',
            'DirectMidiOrderTests.OrdinaryCreationPermutationsAgreeAtFirstAttackNotJustEndOfTick',
            'DirectMidiOrderTests.SelectionProbeRewindsOnlyTheDiscardedPlanAndKeepsPublishedPages',
            'DirectMidiOrderTests.ChannelPatchVerifiesEveryOrderedIndexIndependently',
            'DirectMidiOrderTests.CompetitionAndPlacementDoNotDependOnIrrelevantContentOrSelectionOrder',
            'PureMidiContentPackTests.UnsortedStartKeysFindEveryUnisonAcrossEndpointPagesExactlyOnce',
            'PureMidiContentPackTests.UnsortedEventClocksKeepSelectorsOrdinalsAndWarmHitsAcrossPages',
            'DirectMidiOrderTests.CancellingResidentOutputStopsWithinOneBlockEvenWithEqualOrders',
            'DirectMidiOrderTests.UnindexedEventQueriesUseTheTransactionBudget',
            'DirectMidiOrderTests.RawChordRetainsOriginalOffPriorityWhenDraggedAndRaised',
            'DirectMidiOrderTests.RawNoteVelocityCrossingZeroDoesNotMoveItsExistingSlot',
            'DirectMidiOrderTests.EqualOrderRawPairsStayInSourceOrderAcrossSpilledPages',
            'DirectMidiOrderTests.OpaqueArrivalKeepsBytesAndSourceOrderEvenAtTheOrderLimit',
            'DirectMidiOrderTests.OrderIsIndependentOfPageCutAndEnumerationEvenAtTheLongLimit',
            'BoundedEditStorageTests.MidiIndexesShareOnlyOneEditsLeaseAndIndependentlyReleaseFilesAndQuota',
            'BoundedEditStorageTests.ParallelIndexDisposalsCannotRetireTheNextGenerationsLease',
            'BoundedEditStorageTests.IndexOpenFailureKeepsTheActiveOwnerAndUnwindsSpillBudget',
            'DirectBulkEditTests.DenseLandingPreservesHolesTiedResidentsAndSurvivingSelection',
            'BoundedEditSortAdaptiveBufferTests',
            'TimelineGenerationCommandTests','TimelineGenerationRoundTripTests',
            'ProjectMixedArrangementSegmentEditCommandsTests','SegmentConversionPlacementAndHistoryTests',
            'ProjectDocumentSessionTests','PagedSelectionAndEditTransactionTests','ProjectClipboardStorageTests',
            'ProjectObjectClipboardPureMidiTests','ProjectObjectClipboardTests','MusicTimelineTests',
            'ConductorBatchEditCommandsTests','BoundedBulkProgressRepairTests')
    }
)
if ($Suite -eq 'Full') {
    $groups += @{
        Name = 'Compiler'; Project = 'src/midora-core/Midora.Compiler.Tests'
        Required = @('PureMidiSegmentDirectoryTests'); Full = @('TimelineObjectListCandidateTests')
    }
}
# A suite may grow. Removing a release case or a complete group needs review.
$minimums = @{
    'TimelineObjectListTests.SameTickDirectListDistinguishesInterleavedAndRebuiltOnsets' = 2
    'EditingFeedbackTests.MidiOrderFeedbackOnlyForPublishedChanges' = 2
    'TimelineObjectListTests.InvalidTermsRejectTheWholeFilter' = 8
    'TimelineObjectListTests.BendListLabelAndFilterUseTheSameSignedScale' = 4
    'DirectMidiOrderTests.NewProgramAndBankAlwaysReachFirstOnset' = 4
    'DirectMidiOrderTests.QuantizationWinnerUsesPublishedOrderNotNewOrOriginalOrder' = 3
    'DirectMidiPlacementScaleTests' = 7
    'DirectMidiOrderLocalityTests' = 1
    'MusicTimelineTests.SameTickWholeTrackRoundingKeepsEarlierChordBeforeLaterReleases' = 1
    'DirectMidiOrderTests.GlobalTrackOrderBeatsLocalOrderAcrossEveryConsumer' = 2
    'DirectMidiOrderTests.LaterEditsUsePublishedOrdersEvenAfterSavingAndReopening' = 4
    'DirectMidiOrderTests.UnsafeSecondReleaseDoesNotPublishFirstOwnerOrLeakFallback' = 2
    'DirectMidiOrderTests.UnsafeInstrumentLandingIsAtomicEvenAfterOverwritingProgram' = 6
    'DirectMidiOrderTests.DuplicateWinnersPrecedePlacementAndIgnoreSelectionEnumeration' = 4
    'DirectMidiOrderTests.DirectCompetitionDenseBitmapAndSpillAgreeOnFirstAttack' = 2
    'DirectMidiOrderTests.DirectCompetitionDoesNotDependOnOtherKindsOfPadding' = 4
    'DirectMidiOrderTests.DirectCompetitionKeepsLaneTotalsThroughRetargetAndSameLaneCorrection' = 1
    'DirectMidiOrderTests.DirectCompetitionUsesOriginalClockBeforeExplicitOrder' = 4
    'DirectMidiOrderTests.DirectCompetitionUsesOriginalRawOffTieNotNewVelocity' = 2
    'DirectMidiOrderTests.DirectCompetitionUsesSourceIdentityAtTheOrderLimitAcrossRuns' = 2
    'DirectMidiOrderTests.CompetitionAndPlacementDoNotDependOnIrrelevantContentOrSelectionOrder' = 12
    'DirectMidiOrderTests.SelectionProbeCannotContributeASecondWarningOrRetainProvisionalPages' = 2
    'DirectMidiOrderTests.OrdinaryCreationPermutationsAgreeAtFirstAttackNotJustEndOfTick' = 2
    'DirectMidiOrderTests.SelectionProbeRewindsOnlyTheDiscardedPlanAndKeepsPublishedPages' = 4
    'DirectMidiOrderTests.ChannelPatchVerifiesEveryOrderedIndexIndependently' = 8
    'DirectMidiOrderTests.CancellingResidentOutputStopsWithinOneBlockEvenWithEqualOrders' = 2
    'DirectMidiOrderTests.UnindexedEventQueriesUseTheTransactionBudget' = 2
    'DirectMidiOrderTests.RawChordRetainsOriginalOffPriorityWhenDraggedAndRaised' = 4
    'DirectMidiOrderTests.RawNoteVelocityCrossingZeroDoesNotMoveItsExistingSlot' = 4
    'DirectMidiOrderTests.EqualOrderRawPairsStayInSourceOrderAcrossSpilledPages' = 2
    'DirectMidiOrderTests.OpaqueArrivalKeepsBytesAndSourceOrderEvenAtTheOrderLimit' = 2
    'DirectBulkEditTests.DenseLandingPreservesHolesTiedResidentsAndSurvivingSelection' = 2
    'BoundedEditSortAdaptiveBufferTests' = 15
    'TimelineObjectListCandidateTests' = 4
    'EditSelectionCorrectnessTests' = 37
    'PureMidiSegmentDirectoryTests' = 6
    'SegmentStripCommandTests' = 11
    'SegmentStripPersistenceTests.ActiveSiblingAndColdCopyRetainPerTrackAndPerSegmentValues' = 2
    'WpfInteractionRegressionTests.FirstEditBookmarksLargePersistentSelectionWithoutCopyingEveryId' = 2
    'MixedTimelineSelectionCommandsTests' = 22
    'ExactTimelineCollisionPolicyTests' = 14
    'ClipboardSelectionRoutingTests.StripClipboardUsesOnlyItsOwnTrackSelectionAndUnsnappedPlacement' = 4
    'ClipboardSelectionRoutingTests.StripClipboardAcrossProjectsReviewsLossAndRechecksFrozenDestination' = 2
    'SelectionPresentationLifecycleTests.CollisionSelectionSurvivesDeferredViewsAndRejectsOldMarquee' = 2
    'PagedTimelineCacheConcurrencyTests' = 8
    'CompressedMidoraIdSetTests' = 13
    'TimelineA3GestureTests.TimeRangePixelsStayInsideTheLowerBandAtEveryDpi' = 7
    'TimelineA3GestureTests.TimeRangeDragsCommitOnlyOnReleaseAndKeepRulerNavigation' = 3
    'OverviewAxisTests' = 3
    'TimelineLoopTests' = 4
    'SegmentStripTests.LocatePianoOnlyCentersTheCurrentCroppedSegmentOnce' = 2
}
function Test-Group($group, [string] $directory, [switch] $UseMidi) {
    $patterns = @($group.Required)
    if ($Suite -eq 'Full') { $patterns += $group.Full }
    $filter = '(' + (($patterns | ForEach-Object { "FullyQualifiedName~.$_" }) -join '|') + ')&Category!=Interactive'
    # Legacy opt-ins return early if no fixture was supplied. Do not count
    # those as passes or inherit a caller's path from the environment.
    if (!$UseMidi) { $filter += '&FullyQualifiedName!~.OptIn' }
    $trx = Join-Path $directory ($group.Name + '.trx')
    Write-Host ("Testing " + $group.Name)
    $arguments = @('test', $group.Project, '-c', 'Release', '-m:1', '-nr:false', '-v:q',
        '--no-build', '-e', 'MIDORA_INTERACTIVE_TESTS=0', '-e', 'MIDORA_REALTIME_AUDIO_TESTS=0',
        # Heavy TRACK variants are separate, guarded performance runs.
        '-e', 'MIDORA_TEST_TRACK_SPLIT=0', '-e', 'MIDORA_TEST_TRACK_NAVIGATION=0',
        '-e', 'MIDORA_TEST_TRACK_TRANSFER=0', '-e', 'MIDORA_TEST_TRACK_COPY_ONLY=0',
        '--filter', $filter, '--logger', "trx;LogFileName=$($group.Name).trx", '--results-directory', $directory)
    if ($UseMidi) { $arguments += @('-e', "MIDORA_UI_SAMPLE_MIDI_PATH=$Midi") }
    & dotnet @arguments | Out-Host
    $code = $LASTEXITCODE
    if (!(Test-Path -LiteralPath $trx -PathType Leaf)) { throw "No TRX: $trx (exit $code)" }
    $doc = [xml](Get-Content -Encoding utf8 -Raw -LiteralPath $trx)
    $cases = @($doc.TestRun.Results.UnitTestResult)
    $status = $doc.TestRun.ResultSummary.Counters
    $groupCounts = [ordered]@{}
    $bad = [Collections.Generic.List[string]]::new()
    foreach ($pattern in $patterns) {
        $match = '\.' + [regex]::Escape($pattern) + '(?:\.|\(|$)'
        $count = @($cases | Where-Object { $_.testName -cmatch $match -and $_.outcome -eq 'Passed' }).Count
        $groupCounts[$pattern] = $count
        $min = if ($minimums.ContainsKey($pattern)) { $minimums[$pattern] } else { 1 }
        if ($count -lt $min) { $bad.Add("$pattern ($count/$min)") }
    }
    $summary = [ordered]@{
        Name = $group.Name; Trx = $trx; Passed = [int]$status.passed; Total = [int]$status.total
        NotExecuted = @($cases | Where-Object outcome -eq 'NotExecuted').Count
        Failed = [int]$status.failed; ExitCode = $code
        CasesByFilter = $groupCounts; Missing = $bad
    }
    $report.Runs.Add($summary)
    if ($code -or $summary.Passed -ne $summary.Total -or $summary.Passed -ne $cases.Count -or
        $summary.NotExecuted -or $summary.Failed -or $bad.Count) {
        throw "Failure, unexpected skip or missing coverage in $trx : $($bad -join ', ')"
    }
}

function Test-Fixture([string] $directory) {
    $target = Join-Path $directory '9KX2'
    Write-Host 'Testing 9KX2 / MIDI Out #23 in an isolated process...'
    & dotnet $probe guard $target $Midi | Out-Host
    $code = $LASTEXITCODE
    if ($code) {
        $log = Join-Path $target 'child.stderr.log'
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 15 | Out-Host }
        throw "9KX2 probe failed (exit $code)"
    }
    $guard = Get-Content -LiteralPath (Join-Path $target 'guard.jsonl') -Tail 1 | ConvertFrom-Json
    $last = Get-Content -LiteralPath (Join-Path $target 'child.stdout.log') -Tail 1 | ConvertFrom-Json
    if ($guard.kind -ne 'guard-complete' -or $guard.exitCode -ne 0 -or $null -ne $guard.stopReason -or
        !$last.complete -or $last.operations -ne 17 -or $last.survivors -ne 84 -or !$last.privateClipboard) {
        throw "9KX2 incomplete or wrong baseline: $target"
    }
    $report.Runs.Add([ordered]@{Name = '9KX2'; Directory = $target; Outcome = $last; Memory = $guard})
}

Push-Location $root
try {
    $folder = Join-Path $root ('.tmp/EditCorrectness/' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $folder
    $output = Join-Path $folder 'results.json'
    $report = [ordered]@{
        Schema = 1; Suite = $Suite; Complete = $false; Repeat = $Repeat
        StartedUtc = [DateTime]::UtcNow.ToString('o'); Commit = (git rev-parse HEAD)
        Changed = @(git status --porcelain -- src eng); SDK = (dotnet --version)
        Runs = [Collections.Generic.List[object]]::new(); Product = [ordered]@{}
    }
    Write-Host "Report: $output"
    try {
        foreach ($project in $groups.Project) {
            & dotnet build $project -c Release -m:1 -nr:false -v:q
            if ($LASTEXITCODE) { throw "Build failed: $project" }
        }
        $bin = 'bin/Release/net10.0-windows/win-x64'
        $desktop = "src/midora-desktop/Midora.Desktop/$bin"
        $testDir = "src/midora-desktop/Midora.Desktop.Tests/$bin"
        $probe = "eng/EditCorrectnessProbe/$bin/Midora.Desktop.Tests.dll"
        if ($Midi) {
            & dotnet build eng/EditCorrectnessProbe -c Release -m:1 -nr:false -v:q
            if ($LASTEXITCODE) { throw 'Probe build failed.' }
            $report.Fixture = $fixture
            $report.ProbeSha256 = (Get-FileHash -LiteralPath $probe).Hash
        }
        foreach ($name in 'Midora','Midora.Application','Midora.Compiler','Midora.Domain','Midora.Desktop.Presentation','Midora.Playback') {
            $hash = (Get-FileHash -LiteralPath "$desktop/$name.dll").Hash
            if ((Get-FileHash -LiteralPath "$testDir/$name.dll").Hash -ne $hash -or
                ($Midi -and (Get-FileHash -LiteralPath (Join-Path (Split-Path $probe) "$name.dll")).Hash -ne $hash)) {
                throw "Release binary mismatch: $name"
            }
            $report.Product[$name] = $hash
        }
        $layers = @{
            'Midora.Desktop.Presentation' = "src/midora-desktop/Midora.Desktop.Presentation.Tests/$bin"
            'Midora.Application' = 'src/midora-core/Midora.Application.Tests/bin/Release/net10.0'
        }
        if ($Suite -eq 'Full') {
            $layers['Midora.Compiler'] = 'src/midora-core/Midora.Compiler.Tests/bin/Release/net10.0'
        }
        foreach ($name in $layers.Keys) {
            $loaded = (Get-FileHash -LiteralPath (Join-Path $layers[$name] "$name.dll")).Hash
            if ($loaded -ne $report.Product[$name]) { throw "Test binary mismatch: $name" }
        }
        for ($i = 1; $i -le $Repeat; $i++) {
            $directory = Join-Path $folder "run-$i"
            foreach ($group in $groups) { Test-Group $group $directory }
            if ($Midi) {
                Test-Fixture $directory
                if ($Suite -eq 'Full') {
                    Test-Group @{
                        Name = 'PagedViews'; Project = 'src/midora-desktop/Midora.Desktop.Tests'
                        Required = @(
                            'WpfInteractionRegressionTests.OptInImportedPagedMidiRendersThroughTheWpfTimelineSurface',
                            'SelectionUiFailureReproductionTests.OptIn9KX2ExistingViewportHighlightsCompletedMillionNoteMarqueeWithoutPanning',
                            'PureMidiPagedPresentationTests.OptInImportedSampleKeepsSmallSelectionBoundedAfterLargeFlip',
                            'PureMidiPagedPresentationTests.OptInImportedSampleStreamsExactLargeMarqueeBeyondDecodedCache',
                            'PureMidiPagedPresentationTests.OptInImportedSampleProvidesArrangementAndEditorItemsFromPagedContent')
                        Full = @()
                    } $directory -UseMidi
                }
            }
        }
        $total = 0
        $fixtures = 0
        foreach ($item in $report.Runs) {
            if ($item.Name -eq '9KX2') { $fixtures++ }
            else { $total += $item.Passed }
        }
        $report.Passed = $total
        $report.FixtureRuns = $fixtures
        Write-Host "Passed $total tests. 9KX2 runs: $fixtures."
        $report.Complete = $true
    }
    catch {
        $report.Error = $_.Exception.Message
        throw
    }
    finally {
        $report.FinishedUtc = [DateTime]::UtcNow.ToString('o')
        $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $output -Encoding utf8
    }
}
finally { Pop-Location }
