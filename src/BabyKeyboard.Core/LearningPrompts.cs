namespace BabyKeyboard.Core;

/// <summary>English letter names and number words for the optional early-learning mode.</summary>
public static class LearningPrompts
{
    private static readonly string[] LetterNames =
    [
        "ay", "bee", "see", "dee", "ee", "eff", "gee", "aitch", "eye", "jay",
        "kay", "ell", "em", "en", "oh", "pee", "cue", "ar", "ess", "tee",
        "you", "vee", "double-u", "ex", "why", "zee"
    ];
    private static readonly string[] NumberNames =
        ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>Returns an English spoken name for A–Z and the main/numpad digits, or null for other keys.</summary>
    public static string? ForKey(PhysicalKey key)
    {
        if (key.VirtualKey is >= 0x41 and <= 0x5A) return LetterNames[key.VirtualKey - 0x41];
        if (key.VirtualKey is >= 0x30 and <= 0x39) return NumberNames[key.VirtualKey - 0x30];
        if (!key.Extended && key.VirtualKey is >= 0x61 and <= 0x69)
            return NumberNames[key.VirtualKey - 0x60];

        // With Num Lock off, numpad 1–9 arrive as navigation VKs; zero arrives as Insert.
        if (!key.Extended && key.VirtualKey == 0x2D && key.ScanCode == 0x52) return null;
        var preset = SoundPresets.FromNumpad(key);
        if (preset is { } sound) return NumberNames[(int)sound + 1];
        return null;
    }
}
