using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Ds4Windows;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class Ds4ImportTests
{
    private static XDocument Profile(string control, string keyTypes = "", string shift = "<ShiftControl />") => XDocument.Parse(
        $"<DS4Windows app_version=\"3.5\" config_version=\"5\"><Control>{control}{keyTypes}</Control>{shift}</DS4Windows>");

    [TestMethod]
    public void ConvertsTogglesDelaysAndReleasesLikeDs4Windows()
    {
        var notes = new List<string>();
        // Cross down, 94 ms, Cross up, 0 ms delay, Square down (never released), 50 ms tail.
        var steps = Ds4ProfileImporter.ConvertSteps("261/394/261/300/263/350", notes);

        CollectionAssert.AreEqual(new[]
        {
            new RecordedMacroStep("ButtonDown", "VirtualButtonSouth", 0),
            new RecordedMacroStep("Wait", "", 94),
            new RecordedMacroStep("ButtonUp", "VirtualButtonSouth", 0),
            new RecordedMacroStep("ButtonDown", "VirtualButtonWest", 0),
            new RecordedMacroStep("Wait", "", 50),
            new RecordedMacroStep("ButtonUp", "VirtualButtonWest", 0)
        }, steps);
        Assert.IsEmpty(notes);
    }

    [TestMethod]
    public void MapsEveryGamepadCodeWithDs4StickOrientation()
    {
        var expected = new Dictionary<int, string>
        {
            [261] = "VirtualButtonSouth", [262] = "VirtualButtonEast", [263] = "VirtualButtonWest", [264] = "VirtualButtonNorth",
            [265] = "Start", [266] = "Back", [267] = "DPadUp", [268] = "DPadDown", [269] = "DPadLeft", [270] = "DPadRight",
            [272] = "LeftShoulder", [273] = "RightShoulder", [274] = "LeftTrigger", [275] = "RightTrigger",
            [276] = "LeftStick", [277] = "RightStick",
            [278] = "LeftStickRight", [279] = "LeftStickLeft", [280] = "LeftStickDown", [281] = "LeftStickUp",
            [282] = "RightStickRight", [283] = "RightStickLeft", [284] = "RightStickDown", [285] = "RightStickUp"
        };
        foreach (var (code, action) in expected)
        {
            var steps = Ds4ProfileImporter.ConvertSteps($"{code}/310/{code}", []);
            Assert.AreEqual(action, steps[0].Action, $"code {code}");
            var analog = code is 274 or 275 or (>= 278 and <= 285);
            Assert.AreEqual(analog ? OutputKind.Analog : OutputKind.VirtualButton, ProfileCompiler.ParseAction(action).Kind, action);
        }
    }

    private static readonly string[] ExpectedKinds = ["ButtonDown", "Wait", "Wait", "ButtonUp"];

    [TestMethod]
    public void SkipsKeyboardAndEffectsWithNotesAndSplitsLongDelays()
    {
        var notes = new List<string>();
        var steps = Ds4ProfileImporter.ConvertSteps("65/264/12300/65/1000255000/264", notes);

        CollectionAssert.AreEqual(ExpectedKinds, steps.Select(x => x.Kind).ToArray());
        Assert.AreEqual(12000, steps.Where(x => x.Kind == "Wait").Sum(x => x.DurationMs));
        Assert.IsTrue(steps.Where(x => x.Kind == "Wait").All(x => x.DurationMs <= 10000));
        Assert.IsTrue(notes.Any(x => x.Contains("keyboard A", StringComparison.Ordinal)));
        Assert.IsTrue(notes.Any(x => x.Contains("lightbar/rumble", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void RejectsNonNumericMacroValues()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => Ds4ProfileImporter.ConvertSteps("261/-5/261", []));
        Assert.ThrowsExactly<InvalidDataException>(() => Ds4ProfileImporter.ConvertSteps("261/abc", []));
    }

    [TestMethod]
    public void ImportsSourcesHoldModeAndUnassignedControls()
    {
        var document = Profile(
            "<Macro><LYNeg>264/330/264</LYNeg><RXNeg>262/350/262</RXNeg><TouchLeft>261/320/261</TouchLeft><GyroXPos>263/320/263</GyroXPos><L2></L2><Share>268/340/268</Share></Macro>",
            "<KeyType><LYNeg>Macro</LYNeg><RXNeg>MacroHoldMacro</RXNeg><TouchLeft>Macro</TouchLeft><GyroXPos>Macro</GyroXPos><L2>Macro</L2><Share>Macro</Share></KeyType>");

        var result = Ds4ProfileImporter.Import("Arcade", "Arcade.xml", document);

        Assert.AreEqual(4, result.AssignedCount);
        Assert.AreEqual(1, result.UnassignedCount);
        Assert.AreEqual(1, result.SkippedCount);
        Assert.AreEqual(RecordedMacro.PlayOnce, result.Profile.ButtonMacros["LeftStickUp"].Playback);
        Assert.IsTrue(result.Profile.ButtonMacros["RightStickLeft"].RepeatsWhileHeld);
        Assert.IsTrue(result.Profile.ButtonMacros.ContainsKey("Back"));
        Assert.IsTrue(result.Profile.ButtonMacros.ContainsKey("TouchLeft"), "touchpad macros are real triggers now");
        Assert.IsTrue(result.Profile.UnassignedMacros.ContainsKey("DS4 GyroXPos"), "gyro is not supported as a trigger yet");
        Assert.IsEmpty(ProfileValidator.Validate(result.Profile));
        _ = ProfileCompiler.Compile(result.Profile);
    }

    [TestMethod]
    public void ShiftLayerMacrosAreReportedNotImported()
    {
        var document = Profile("<Macro><L3>261/320/261</L3></Macro>", "",
            "<ShiftControl><Macro><R3>262/320/262</R3></Macro></ShiftControl>");

        var result = Ds4ProfileImporter.Import("x", "x.xml", document);

        Assert.AreEqual(1, result.AssignedCount);
        Assert.IsNull(result.Macros.Single(x => x.Ds4Control == "Shift+R3").Macro);
    }

    [TestMethod]
    public void RejectsNonDs4DocumentsAndDtds()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => Ds4ProfileImporter.Import("x", "x", XDocument.Parse("<Profile/>")));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(path, "<!DOCTYPE x [<!ENTITY e \"boom\">]><DS4Windows><Control/></DS4Windows>");
        try { Assert.ThrowsExactly<XmlException>(() => Ds4ProfileImporter.ImportFile(path)); }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void ImportNeverModifiesDs4FilesEvenWhileDs4WindowsHoldsThemOpen()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "Training.xml");
            File.WriteAllText(path, Profile("<Macro><L3>261/320/261</L3><PS>271/65/320/65/271</PS></Macro>").ToString());
            var before = SHA256.HashData(File.ReadAllBytes(path));
            var written = File.GetLastWriteTimeUtc(path);

            // DS4Windows may have the profile open for writing; we must still read without blocking it.
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                var results = Ds4ProfileImporter.ImportFolder(folder);
                Assert.AreEqual(2, results.Single().AssignedCount); // L3 + PS
            }

            CollectionAssert.AreEqual(before, SHA256.HashData(File.ReadAllBytes(path)));
            Assert.AreEqual(written, File.GetLastWriteTimeUtc(path));
            CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(folder));
        }
        finally { Directory.Delete(folder, true); }
    }

    [TestMethod]
    public void UnreadableFileIsReportedWithoutStoppingTheFolder()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.xml"), "not xml");
            File.WriteAllText(Path.Combine(folder, "b.xml"), Profile("<Macro><L3>261/320/261</L3></Macro>").ToString());

            var results = Ds4ProfileImporter.ImportFolder(folder);

            Assert.HasCount(2, results);
            Assert.AreEqual(1, results[1].AssignedCount);
            StringAssert.StartsWith(results[0].Macros.Single().Notes.Single(), "Not imported:");
        }
        finally { Directory.Delete(folder, true); }
    }

    [TestMethod]
    public void ImportedProfilesRoundTripThroughTheLibrary()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var library = new ProfileLibrary(root);
            var imported = Ds4ProfileImporter.Import("Practice Mode", "x", Profile(
                "<Macro><RXPos>275/400/275</RXPos><TouchUpper>261/310/261</TouchUpper><SwipeUp>261/310/261</SwipeUp><GyroZNeg>262/310/262</GyroZNeg></Macro>",
                "<KeyType><RXPos>MacroHoldMacro</RXPos></KeyType>"));

            library.Save("Practice Mode", imported.Profile);
            var name = library.UniqueName("Practice Mode");
            var loaded = library.LoadOrCreate("Practice Mode");

            Assert.AreEqual("Practice Mode (2)", name);
            Assert.IsTrue(loaded.ButtonMacros["RightStickRight"].RepeatsWhileHeld);
            Assert.AreEqual("RightTrigger", loaded.ButtonMacros["RightStickRight"].Steps[0].Action);
            Assert.HasCount(1, loaded.UnassignedMacros);
            Assert.IsTrue(loaded.ButtonMacros.ContainsKey("TouchUpper"));
            Assert.IsTrue(loaded.ButtonMacros.ContainsKey("SwipeUp"));
            CollectionAssert.Contains(library.List().ToArray(), "Practice Mode");
            Assert.AreEqual("a_b", ProfileLibrary.SafeName("a/b"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void MigrationCopiesOneCleanSetAndReimportDetectsUnchangedProfiles()
    {
        var oldRoot = Directory.CreateTempSubdirectory().FullName;
        var newRoot = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var old = new ProfileLibrary(oldRoot);
            var sample = Ds4ProfileImporter.Import("Sample", "x", Profile("<Macro><L3>261/320/261</L3></Macro>")).Profile;
            old.Save("Sample", sample);
            old.Save("Sample (2)", sample); // identical duplicate from a second import
            var different = Ds4ProfileImporter.Import("Arcade", "x", Profile("<Macro><R3>262/320/262</R3></Macro>")).Profile;
            old.Save("Arcade", sample);
            old.Save("Arcade (2)", different); // a real variant must be kept

            var library = new ProfileLibrary(newRoot);
            var copied = library.MigrateFrom(oldRoot);

            Assert.AreEqual(3, copied);
            Assert.IsTrue(library.Exists("Sample"));
            Assert.IsFalse(library.Exists("Sample (2)"));
            Assert.IsTrue(library.Exists("Arcade (2)"));
            Assert.AreEqual(0, library.MigrateFrom(oldRoot), "second run copies nothing");
            Assert.IsTrue(old.Exists("Sample (2)"), "old folder is left untouched");
            Assert.IsTrue(library.IsIdentical("Sample", Ds4ProfileImporter.Import("Sample", "other path", Profile("<Macro><L3>261/320/261</L3></Macro>")).Profile));
            Assert.IsFalse(library.IsIdentical("Sample", different));
        }
        finally { Directory.Delete(oldRoot, true); Directory.Delete(newRoot, true); }
    }

    [TestMethod]
    public void ImportsTouchpadModeClickPassthroughAndPsOutputs()
    {
        var document = XDocument.Parse("<DS4Windows><TouchpadButtonMode>Click</TouchpadButtonMode><TouchpadClickPassthru>False</TouchpadClickPassthru>"
            + "<Control><Macro><PS>271/320/271/286/320/286</PS></Macro></Control><ShiftControl /></DS4Windows>");

        var profile = Ds4ProfileImporter.Import("x", "x", document).Profile;

        Assert.AreEqual("Click", profile.TouchpadButtonMode);
        Assert.AreEqual("Unassigned", profile.PrimaryMappings["Touchpad"]);
        CollectionAssert.AreEqual(PsMacroActions, profile.ButtonMacros["Guide"].Steps.Where(x => x.Kind != "Wait").Select(x => x.Action).ToArray());
        Assert.IsEmpty(ProfileValidator.Validate(profile));
    }

    private static readonly string[] PsMacroActions = ["Guide", "Guide", "Touchpad", "Touchpad"];

    [TestMethod]
    public void UpgradeMovesParkedTouchMacrosAndKeepsUserEdits()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var ds4 = Path.Combine(folder, "Arcade.xml");
            File.WriteAllText(ds4, "<DS4Windows><TouchpadButtonMode>Release</TouchpadButtonMode><Control><Macro>"
                + "<L3>261/320/261</L3><TouchLeft>262/330/262</TouchLeft></Macro></Control><ShiftControl /></DS4Windows>");
            var old = Ds4ProfileImporter.ImportFile(ds4).Profile;
            // Simulate a profile made by the previous version: touch macro parked, user tuned L3.
            old.UnassignedMacros["DS4 TouchLeft"] = old.ButtonMacros["TouchLeft"] with { SourceButton = "DS4 TouchLeft" };
            old.ButtonMacros.Remove("TouchLeft");
            old.PrimaryMappings.Remove("Touchpad");
            old.ButtonMacros["LeftStick"] = old.ButtonMacros["LeftStick"] with { RepeatCount = 3 };

            Assert.IsTrue(Ds4ProfileImporter.Upgrade(old, ds4));

            Assert.IsTrue(old.ButtonMacros.ContainsKey("TouchLeft"));
            Assert.IsEmpty(old.UnassignedMacros);
            Assert.AreEqual(3, old.ButtonMacros["LeftStick"].RepeatCount, "user edits survive");
            Assert.AreEqual("Unassigned", old.PrimaryMappings["Touchpad"]);
            Assert.IsFalse(Ds4ProfileImporter.Upgrade(old, ds4), "second upgrade is a no-op");
        }
        finally { Directory.Delete(folder, true); }
    }

    [TestMethod]
    public void OlderProfilesWithoutNewFieldsStillLoad()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            ProfileStore.Save(path, BridgeProfile.CreateDefault());
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            json.Remove("UnassignedMacros"); json.Remove("MacroSpeedPercent"); json.Remove("Description");
            File.WriteAllText(path, json.ToJsonString());

            var loaded = ProfileStore.Load(path);

            Assert.AreEqual(100, loaded.MacroSpeedPercent);
            Assert.IsEmpty(loaded.UnassignedMacros);
        }
        finally { File.Delete(path); File.Delete(path + ".bak"); }
    }

    [TestMethod]
    public void ValidatorRejectsBadPlaybackAndSpeed()
    {
        var profile = BridgeProfile.CreateDefault();
        profile.MacroSpeedPercent = 1000;
        profile.ButtonMacros["South"] = new RecordedMacro("South", [new("ButtonDown", "DPadUp", 0)], Playback: "Forever");

        var errors = ProfileValidator.Validate(profile);

        Assert.IsTrue(errors.Any(x => x.Contains("MacroSpeedPercent", StringComparison.Ordinal)));
        Assert.IsTrue(errors.Any(x => x.Contains("playback", StringComparison.Ordinal)));
    }
}
