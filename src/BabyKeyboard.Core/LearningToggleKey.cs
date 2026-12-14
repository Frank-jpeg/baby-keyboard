namespace BabyKeyboard.Core;

/// <summary>Identifies numpad zero without confusing it with the dedicated Insert key or main-row zero.</summary>
public static class LearningToggleKey
{
    public static bool IsNumpadZero(PhysicalKey key) =>
        !key.Extended && key.ScanCode == 0x52 && key.VirtualKey is 0x60 or 0x2D;
}
