namespace SteelplayBridge;

/// <summary>When a touchpad region "presses" (DS4Windows TouchpadButtonMode).</summary>
public enum TouchButtonMode
{
    /// <summary>Region fires when the finger lifts (DS4Windows default; 22 of the imported profiles).</summary>
    Release,
    /// <summary>Region is held while the touchpad is physically clicked.</summary>
    Click,
    /// <summary>Region is held while a finger touches it.</summary>
    Touch
}

[Flags]
public enum TouchGestures
{
    None = 0,
    TouchLeft = 1 << 0, TouchRight = 1 << 1, TouchMulti = 1 << 2, TouchUpper = 1 << 3,
    SwipeLeft = 1 << 4, SwipeRight = 1 << 5, SwipeUp = 1 << 6, SwipeDown = 1 << 7
}

/// <summary>
/// Turns raw touchpad contacts into the DS4Windows touch "buttons" and swipes (DS4Control/Mouse.cs):
/// left/right split at 2/5 of the 1920-wide pad, multi = two fingers, upper = click with no finger on
/// the sensor, swipe = one finger travelling more than 300 units from where it landed.
/// </summary>
public sealed class TouchGestureTracker
{
    public const int SplitX = 1920 * 2 / 5;
    public const int SwipeDistance = 300;
    /// <summary>Release-mode regions are momentary; hold them long enough for a 60 Hz game to see.</summary>
    public static readonly TimeSpan ReleasePulse = TimeSpan.FromMilliseconds(50);

    private TouchPoint firstTouch;
    private TouchPoint lastTouch;
    private bool touching;
    private bool clickWasPressed;
    private bool sawMulti;
    private bool swiped;
    private bool clickedWithoutTouch;
    private TouchGestures swipes;
    private TouchGestures pulse;
    private TimeSpan pulseUntil;

    public TouchButtonMode Mode { get; set; } = TouchButtonMode.Release;

    public TouchGestures Update(TouchpadState touch, bool clickPressed, TimeSpan now)
    {
        var active = touch.AnyActive;
        if (active && !touching)
        {
            firstTouch = touch.Primary;
            sawMulti = swiped = false;
            swipes = TouchGestures.None;
        }
        if (active)
        {
            lastTouch = touch.Primary;
            if (touch.Count > 1) sawMulti = true;
            else if (!swiped)
            {
                // First swipe direction(s) latch for the rest of the touch, like DS4Windows.
                var dx = lastTouch.X - firstTouch.X;
                var dy = lastTouch.Y - firstTouch.Y;
                if (dx > SwipeDistance) swipes |= TouchGestures.SwipeRight;
                if (dx < -SwipeDistance) swipes |= TouchGestures.SwipeLeft;
                if (dy > SwipeDistance) swipes |= TouchGestures.SwipeDown;
                if (dy < -SwipeDistance) swipes |= TouchGestures.SwipeUp;
                swiped = swipes != TouchGestures.None;
            }
        }
        if (clickPressed && !active) clickedWithoutTouch = true;

        var result = active ? swipes : TouchGestures.None;
        switch (Mode)
        {
            case TouchButtonMode.Click when clickPressed:
                result |= Region(touch, active);
                break;
            case TouchButtonMode.Touch when active || clickPressed:
                result |= Region(touch, active);
                break;
            case TouchButtonMode.Release:
                var fingerLifted = touching && !active;
                var clickReleased = clickWasPressed && !clickPressed && !active;
                if (fingerLifted || clickReleased)
                {
                    // A swipe is its own gesture: don't also fire the region under the finger.
                    var region = sawMulti ? TouchGestures.TouchMulti
                        : swiped ? TouchGestures.None
                        : fingerLifted ? (lastTouch.X < SplitX ? TouchGestures.TouchLeft : TouchGestures.TouchRight)
                        : clickedWithoutTouch ? TouchGestures.TouchUpper
                        : TouchGestures.None;
                    if (region != TouchGestures.None) { pulse = region; pulseUntil = now + ReleasePulse; }
                    clickedWithoutTouch = false;
                }
                if (pulse != TouchGestures.None && now < pulseUntil) result |= pulse;
                else pulse = TouchGestures.None;
                break;
        }

        if (!clickPressed && Mode != TouchButtonMode.Release) clickedWithoutTouch = false;
        touching = active;
        clickWasPressed = clickPressed;
        return result;
    }

    public void Reset()
    {
        touching = clickWasPressed = sawMulti = swiped = clickedWithoutTouch = false;
        swipes = pulse = TouchGestures.None;
    }

    private static TouchGestures Region(TouchpadState touch, bool active) =>
        !active ? TouchGestures.TouchUpper
        : touch.Count > 1 ? TouchGestures.TouchMulti
        : touch.Primary.X < SplitX ? TouchGestures.TouchLeft : TouchGestures.TouchRight;
}
