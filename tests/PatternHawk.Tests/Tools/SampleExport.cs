using PatternHawk.Tests.Hively;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Tools;

/// <summary>
/// Developer helper: writes the generated test modules to a folder so they can be opened in the app.
/// Runs only when PATTERNHAWK_EXPORT_SAMPLES names a folder:
///   $env:PATTERNHAWK_EXPORT_SAMPLES='C:\temp\ph'; dotnet test --filter SampleExport
/// </summary>
public class SampleExport
{
    [Fact]
    public void Export_generated_modules()
    {
        var dir = Environment.GetEnvironmentVariable("PATTERNHAWK_EXPORT_SAMPLES");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);

        File.WriteAllBytes(Path.Combine(dir, "square_test.mod"), ModBuilder.Simple("Square Test"));
        File.WriteAllBytes(Path.Combine(dir, "features.ahx"), HivelyTestModules.AhxFeatures().Build());
        File.WriteAllBytes(Path.Combine(dir, "features.hvl"), HivelyTestModules.HvlFeatures().Build());
        File.WriteAllBytes(Path.Combine(dir, "subsongs.ahx"), HivelyTestModules.AhxV0SpeedMultiplier().Build());
        for (var i = 0; i < 3; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, $"random{i}.ahx"), HivelyTestModules.Random(100 + i, ahx: true).Build());
            File.WriteAllBytes(Path.Combine(dir, $"random{i}.hvl"), HivelyTestModules.Random(200 + i, ahx: false).Build());
        }
    }
}
