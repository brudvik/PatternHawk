using System.Diagnostics;
using System.Security.Cryptography;
using PatternHawk.Decoding.Hively;

namespace PatternHawk.Tests.Hively;

/// <summary>
/// Compares the C# port against the original C replayer (hvl_replay.c, HivelyTracker 1.8).
/// The expected hashes were produced by compiling the original C sources with a tiny driver that
/// loads a module with hvl_LoadTune(file, 44100, defstereo) and writes the int16 stereo output of
/// hvl_DecodeFrame until ht_SongEndReached. Set HVLREF_EXE to such a driver
/// (usage: hvlref in out.raw freq defstereo maxticks) to compare sample by sample instead.
/// </summary>
public class HivelyGoldenTests
{
    private const int Frequency = 44100;
    private const int MaxTicks = 6000;

    private static readonly Dictionary<string, string> ExpectedSha256 = new()
    {
        ["ahx_features"] = "00fec41351da57b6e9411b30500cde5d53a974180c86ff08208182e136f260fa", // 860832 bytes
        ["ahx_features_s4"] = "4cef417b8c23feb4491359f39ec215509c6ad3da0c63ff96417f2ba4a2fad41a", // 860832 bytes
        ["ahx_random1"] = "ad9a3d929127018856c3b00d5c3d648b7f8b939fcc4b7a893835a4843bc479ea", // 1788696 bytes
        ["ahx_random10"] = "99db4d18f91576d89401b41b356ce470cde5db67714b0f6e182ac4e73dd7e50c", // 289296 bytes
        ["ahx_random11"] = "9a2ab1ce62961ce2416eaf9b0bc04eacd697a76fe759235e1fdc3caeb4e016ee", // 356328 bytes
        ["ahx_random12"] = "740049f0178c822adb541b84ba5131fcb615d3f858f7b69f08eef703f5c66e91", // 335160 bytes
        ["ahx_random13"] = "68d0cc82ec70fcf4fd2d98cbf7ca5877e19c4ad85d1146230fe3625f093de453", // 1291248 bytes
        ["ahx_random14"] = "44834fab3fea37d81af1fd93f5995922e28a63b084ceda975c40d36c4fd2b538", // 1382976 bytes
        ["ahx_random15"] = "a56276a8d96f243f8ae1fc82bcb0d0ff837aa01301315bba19415d06b1d67f69", // 811440 bytes
        ["ahx_random16"] = "09e43c10531ee46f9d9daf2e93ea7d3cb1efc4e96e5569f637185eb9c3a1f22f", // 1337112 bytes
        ["ahx_random2"] = "dbc2e5c363da4de845ff8cfe0cee75f7607726704b3194ebf077242f7c2e94b3", // 1485288 bytes
        ["ahx_random3"] = "4472ce2b5814b55a2d07f0dd7c9b672718fd0b1d24550e7edeb43c6e1bdbdf8f", // 677376 bytes
        ["ahx_random4"] = "389b74fbe3f0037630c606d6661006abcbbe5ad63ad242565e527daf8e41ce30", // 134064 bytes
        ["ahx_random5"] = "e7ce227f26830857a5c0adeeba7bc24c751909c5fb9859b21fd14a567bed011d", // 702072 bytes
        ["ahx_random6"] = "f0d718f4481c17fc7739188ff414810981a49d11e17447459ee4e7a69ea10b8e", // 292824 bytes
        ["ahx_random7"] = "cc8d4d9adb1e7de04a7fdce40809b887705950930c229e50c97930c616376fa3", // 1668744 bytes
        ["ahx_random8"] = "2cffc8f70301f0bfefe8a45bafa2cafab6ef35ade424214477e8f969f84f1efc", // 303408 bytes
        ["ahx_random9"] = "077459887e5e6e02321994f6593e67cfbb57629d8e71f28413d08b656dde9da7", // 1171296 bytes
        ["ahx_v0_sm2"] = "449d7ae619e7ef84d7266e4a19958d716736db82dd7705d777610b9672bada97", // 169344 bytes
        ["hvl_features"] = "af742eae9503ef46af0d87f40f17a8294c9bde087c149d70257efe9a9a700120", // 804384 bytes
        ["hvl_random1"] = "781fb70087e774549ac9afc2ac13cb5defb6f9f8898e3ca491e6dd67b8418b45", // 1093680 bytes
        ["hvl_random10"] = "e5ee0d05f2e9ca7f219c8d7301ce55e4d83e11e767f337c6562b1f5f88aa6e5c", // 1337112 bytes
        ["hvl_random11"] = "25f4d6fa0e63c65edeb846d9c777bd03647d105a5573422153a77de77d88162c", // 232848 bytes
        ["hvl_random12"] = "f526a32c99f9f1b260bc8199e751cbb8f7bb564c9fa289bc6bb4377940b35204", // 313992 bytes
        ["hvl_random13"] = "13e0c5e10f71aa3da794900cf7393510b2771e5bf744af02d5da253cab477b02", // 317520 bytes
        ["hvl_random14"] = "16df5b354a72386660b7315470d8e8ab340585e978633c50aa32a097cff9821e", // 934920 bytes
        ["hvl_random15"] = "240c3429a5658baf0c79f326c939483a006bed91c1713b74a140c9e2e6e5ccdd", // 264600 bytes
        ["hvl_random16"] = "e6e0c563dc1afe82d2a503b5f409df50b6909c42b3e6e5eaed2782779cfeb856", // 91728 bytes
        ["hvl_random2"] = "9699cb3d8198a53ec208c4d3f0330e4afee76de1415d44982e065941e0ef4cfa", // 564480 bytes
        ["hvl_random3"] = "2401c9288a158a464c990f72d5ed2c955e1bc9b9a30b7ab0c6285c0d06061140", // 398664 bytes
        ["hvl_random4"] = "dc3a77a46cef8570062d4742a9ba1c0be2a54c77d7055cc3eda1b977821a3fa4", // 345744 bytes
        ["hvl_random5"] = "dba5600fb30b993210489a7203f2e96127126acb757f483adfd354ee622cf581", // 95256 bytes
        ["hvl_random6"] = "3a801ad550a8029560bec548597f05ee6af695001cb14ee5ca4dc5e1744d82f7", // 246960 bytes
        ["hvl_random7"] = "4fc6f0078dd515a7e1ebc10f3eef902e439a4c3cb6342b57909e9add9b9eb492", // 864360 bytes
        ["hvl_random8"] = "546a06b2c50d6489fc8f1b29e5053b63b0a212ce2403b0a6de950838a0b6def8", // 508032 bytes
        ["hvl_random9"] = "99c42fbba875f2617475ada02217da33145389427c41f1d8aea4fc10c8b0d0a2", // 169344 bytes
    };

    /// <summary>Renders like the reference driver: whole hvl_DecodeFrame calls until the song ends.</summary>
    internal static byte[] RenderPort(byte[] module, int frequency, int defStereo, int maxTicks)
    {
        var tune = HvlTune.Parse(module, (uint)frequency, defStereo);
        int samples = tune.SamplesPerTick;
        var tick = new short[samples * 2];
        using var output = new MemoryStream();
        int ticks = 0;
        while (tune.SongEndReached == 0 && ticks < maxTicks)
        {
            for (int i = 0; i < tune.SpeedMultiplier; i++)
            {
                tune.PlayIrq();
                tune.MixChunk(samples, tick, 0);
                foreach (var s in tick)
                {
                    output.WriteByte((byte)s);
                    output.WriteByte((byte)(s >> 8));
                }
            }
            ticks += tune.SpeedMultiplier;
        }
        return output.ToArray();
    }

    public static TheoryData<string> Names() => new(HivelyTestModules.GoldenSet().Select(m => m.Name));

    [Theory]
    [MemberData(nameof(Names))]
    public void Port_matches_reference_hash(string name)
    {
        var (_, data, defStereo) = HivelyTestModules.GoldenSet().Single(m => m.Name == name);
        var pcm = RenderPort(data, Frequency, defStereo, MaxTicks);

        var dump = Environment.GetEnvironmentVariable("HVL_GOLDEN_DUMP");
        if (!string.IsNullOrEmpty(dump))
        {
            Directory.CreateDirectory(dump);
            File.WriteAllBytes(Path.Combine(dump, name + (data[0] == 'T' ? ".ahx" : ".hvl")), data);
            File.WriteAllBytes(Path.Combine(dump, name + ".port.raw"), pcm);
        }

        Assert.True(pcm.Length > 0);
        Assert.Equal(ExpectedSha256[name], Convert.ToHexStringLower(SHA256.HashData(pcm)));
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Port_matches_reference_executable(string name)
    {
        var exe = Environment.GetEnvironmentVariable("HVLREF_EXE");
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return; // optional: needs the compiled C replayer

        var (_, data, defStereo) = HivelyTestModules.GoldenSet().Single(m => m.Name == name);
        var dir = Directory.CreateTempSubdirectory("hvlgolden");
        try
        {
            var module = Path.Combine(dir.FullName, "in.mod");
            var raw = Path.Combine(dir.FullName, "out.raw");
            File.WriteAllBytes(module, data);
            using (var p = Process.Start(new ProcessStartInfo(exe, [module, raw, Frequency.ToString(), defStereo.ToString(), MaxTicks.ToString()]) { RedirectStandardOutput = true })!)
            {
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                Assert.Equal(0, p.ExitCode);
            }

            var expected = File.ReadAllBytes(raw);
            var actual = RenderPort(data, Frequency, defStereo, MaxTicks);
            Assert.Equal(expected.Length, actual.Length);
            int first = -1;
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i]) { first = i; break; }
            }
            Assert.True(first < 0, $"First difference at byte {first} (stereo frame {first / 4}, tick {first / 4 / (Frequency / 50)}).");
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
