namespace Midora.AudioRender.Tests;

public sealed class AudioRenderOutputPlannerTests
{
    [Fact]
    public void WholeMixAppendsWaveExtensionAndLegalizesTheFrozenFileName()
    {
        string directory = AudioRenderTestProject.CreateOwnedDirectory();
        try
        {
            AudioRenderFrozenOutputPlan plan = AudioRenderOutputPlanner.PlanWholeMix(
                Path.Combine(directory, "CON"));

            AudioRenderPlannedTarget target = Assert.IsType<AudioRenderPlannedTarget>(plan.Target);
            Assert.True(plan.Succeeded);
            Assert.Equal("_CON.wav", target.FileName);
            Assert.Equal(Path.Combine(directory, "_CON.wav"), target.FullPath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WholeMixRejectsMisleadingExtensionAndForbiddenProjectPath()
    {
        string directory = AudioRenderTestProject.CreateOwnedDirectory();
        try
        {
            string projectPath = Path.Combine(directory, "Project.midora");
            AudioRenderFrozenOutputPlan badExtension = AudioRenderOutputPlanner.PlanWholeMix(
                Path.Combine(directory, "audio.flac"));
            AudioRenderFrozenOutputPlan forbidden = AudioRenderOutputPlanner.PlanWholeMix(
                projectPath + ".wav",
                [projectPath + ".wav"]);

            Assert.False(badExtension.Succeeded);
            Assert.False(forbidden.Succeeded);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("Résumé", "Saved", "Résumé.wav")]
    [InlineData("  ", "Saved", "Saved.wav")]
    [InlineData(null, null, "Midora Render.wav")]
    public void MixNameNeverDependsOnTrackOrder(string? name, string? stem, string expected) =>
        Assert.Equal(expected, AudioRenderOutputPlanner.SuggestWholeMixFileName(name, stem));

    [Fact]
    public void ExistingTargetsAreFrozenSeparatelyFromOverwriteAuthorization()
    {
        string directory = AudioRenderTestProject.CreateOwnedDirectory();
        try
        {
            string path = Path.Combine(directory, "Mix.wav");
            AudioRenderFrozenOutputPlan before = AudioRenderOutputPlanner.PlanWholeMix(path);
            File.WriteAllText(path, "existing");
            AudioRenderFrozenOutputPlan after = AudioRenderOutputPlanner.PlanWholeMix(path);

            Assert.False(before.RequiresOverwriteAuthorization);
            Assert.False(before.Target!.ExistedAtFreeze);
            Assert.True(after.RequiresOverwriteAuthorization);
            Assert.True(after.Target!.ExistedAtFreeze);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WholeMixRejectsInvalidPathDirectoryTargetAndInvalidForbiddenPath()
    {
        string directory = AudioRenderTestProject.CreateOwnedDirectory();
        try
        {
            string directoryTarget = Path.Combine(directory, "mix.wav");
            Directory.CreateDirectory(directoryTarget);

            AudioRenderFrozenOutputPlan invalidPath = AudioRenderOutputPlanner.PlanWholeMix("\0");
            AudioRenderFrozenOutputPlan targetIsDirectory =
                AudioRenderOutputPlanner.PlanWholeMix(directoryTarget);
            AudioRenderFrozenOutputPlan invalidForbidden = AudioRenderOutputPlanner.PlanWholeMix(
                Path.Combine(directory, "valid.wav"),
                ["\0"]);

            Assert.False(invalidPath.Succeeded);
            Assert.Null(invalidPath.Target);
            Assert.False(targetIsDirectory.Succeeded);
            Assert.Contains(targetIsDirectory.Diagnostics,
                value => value.Message.Contains("existing directory", StringComparison.Ordinal));
            Assert.False(invalidForbidden.Succeeded);
            Assert.Contains(invalidForbidden.Diagnostics,
                value => value.Message.Contains("forbidden output target path is invalid", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
