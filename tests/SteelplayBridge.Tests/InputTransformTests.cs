using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class InputTransformTests
{
    [TestMethod]
    public void StickTransformAppliesDeadzoneAntiDeadzoneCurveSensitivityRotationInvertAndClamp()
    {
        var transform = new StickTransform
        {
            DeadZone = 0.20f,
            AntiDeadZone = 0.10f,
            Curve = 2.0f,
            Sensitivity = 1.50f,
            RotationDegrees = 90,
            InvertX = true
        };

        var (x, y) = transform.Apply(0.60f, 0.00f);

        Assert.AreEqual(0.00f, x, 0.001f);
        Assert.AreEqual(0.488f, y, 0.001f);
    }

    [TestMethod]
    public void StickTransformReturnsNeutralInsideDeadzone()
    {
        var transform = new StickTransform { DeadZone = 0.25f };

        var (x, y) = transform.Apply(0.10f, 0.10f);

        Assert.AreEqual(0.00f, x, 0.001f);
        Assert.AreEqual(0.00f, y, 0.001f);
    }

    [TestMethod]
    public void TriggerTransformAppliesDeadzoneAntiDeadzoneCurveSensitivityAndClamp()
    {
        var transform = new TriggerTransform
        {
            DeadZone = 0.20f,
            AntiDeadZone = 0.10f,
            Curve = 2.0f,
            Sensitivity = 2.0f
        };

        Assert.AreEqual(0.00f, transform.Apply(0.10f), 0.001f);
        Assert.AreEqual(0.453f, transform.Apply(0.50f), 0.001f);
        Assert.AreEqual(1.00f, transform.Apply(1.00f), 0.001f);
    }
}
