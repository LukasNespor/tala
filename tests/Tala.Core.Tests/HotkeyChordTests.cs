using Tala.Core.Input;
using Xunit;

namespace Tala.Core.Tests;

public class HotkeyChordTests
{
    private const Key LCtrl = Key.LeftCtrl, RCtrl = Key.RightCtrl, LAlt = Key.LeftAlt, RAlt = Key.RightAlt, T = Key.Other, Del = Key.Other;

    private static HotkeyChord CtrlAlt() => HotkeyChord.Parse(["Ctrl", "Alt"]);

    [Theory]
    [InlineData(LCtrl, LAlt)]
    [InlineData(LAlt, LCtrl)]
    [InlineData(RCtrl, RAlt)]
    [InlineData(LCtrl, RAlt)]
    public void Ctrl_alt_in_any_order_and_side_presses(Key first, Key second)
    {
        var chord = CtrlAlt();
        Assert.Equal(HotkeyTransition.None, chord.KeyDown(first));
        Assert.Equal(HotkeyTransition.Pressed, chord.KeyDown(second));
    }

    [Fact]
    public void Releasing_either_key_releases_once()
    {
        var chord = CtrlAlt();
        chord.KeyDown(LCtrl);
        chord.KeyDown(LAlt);

        Assert.Equal(HotkeyTransition.Released, chord.KeyUp(LAlt));
        Assert.Equal(HotkeyTransition.None, chord.KeyUp(LCtrl));
    }

    [Fact]
    public void Auto_repeat_does_not_press_again()
    {
        var chord = CtrlAlt();
        chord.KeyDown(LCtrl);
        chord.KeyDown(LAlt);

        Assert.Equal(HotkeyTransition.None, chord.KeyDown(LCtrl));
        Assert.Equal(HotkeyTransition.None, chord.KeyDown(LAlt));
        Assert.True(chord.IsActive);
    }

    [Fact]
    public void Other_key_during_chord_releases_and_blocks_until_chord_is_released()
    {
        var chord = CtrlAlt();
        chord.KeyDown(LCtrl);
        chord.KeyDown(LAlt);

        // Ctrl+Alt+T: a shortcut, not dictation.
        Assert.Equal(HotkeyTransition.Released, chord.KeyDown(T));
        chord.KeyUp(T);

        // Auto-repeat of held modifiers must not start recording again.
        Assert.Equal(HotkeyTransition.None, chord.KeyDown(LCtrl));

        chord.KeyUp(LAlt);
        chord.KeyUp(LCtrl);
        chord.KeyDown(LCtrl);
        Assert.Equal(HotkeyTransition.Pressed, chord.KeyDown(LAlt));
    }

    [Fact]
    public void Other_key_alone_does_nothing()
    {
        var chord = CtrlAlt();
        Assert.Equal(HotkeyTransition.None, chord.KeyDown(T));
        Assert.Equal(HotkeyTransition.None, chord.KeyUp(T));
    }

    [Fact]
    public void Missed_key_up_is_pruned_by_physical_state()
    {
        var chord = CtrlAlt();
        var physical = new HashSet<Key>();

        // Ctrl+Alt+Del: the secure desktop gets the key releases, the hook does not see them.
        physical.Add(LCtrl);
        chord.KeyDown(LCtrl, physical.Contains);
        physical.Add(LAlt);
        chord.KeyDown(LAlt, physical.Contains);
        Assert.Equal(HotkeyTransition.Released, chord.KeyDown(Del, physical.Contains));
        physical.Clear();

        // After returning: Ctrl alone must not trigger the chord because of a "stuck" Alt.
        physical.Add(LCtrl);
        Assert.Equal(HotkeyTransition.None, chord.KeyDown(LCtrl, physical.Contains));
        physical.Add(LAlt);
        Assert.Equal(HotkeyTransition.Pressed, chord.KeyDown(LAlt, physical.Contains));
    }

    [Fact]
    public void Single_key_chord()
    {
        var chord = HotkeyChord.Parse(["RCtrl"]);
        Assert.True(chord.IsSingleKey);
        Assert.Equal(HotkeyTransition.None, chord.KeyDown(LCtrl));
        Assert.Equal(HotkeyTransition.Pressed, chord.KeyDown(RCtrl));
        Assert.Equal(HotkeyTransition.Released, chord.KeyUp(RCtrl));
    }

    [Theory]
    [InlineData("F13", Key.F13)]
    [InlineData("f1", Key.F1)]
    [InlineData("F24", Key.F24)]
    [InlineData("Apps", Key.Menu)]
    [InlineData("RWin", Key.RightMeta)]
    [InlineData("LMeta", Key.LeftMeta)]
    public void Parses_named_and_function_keys(string name, Key key)
    {
        var chord = HotkeyChord.Parse([name]);
        Assert.Equal(HotkeyTransition.Pressed, chord.KeyDown(key));
    }

    [Theory]
    [InlineData("Ctrl", "Hyper")]
    [InlineData("F25")]
    [InlineData("163")]
    [InlineData("0xA3")]
    [InlineData(" ")]
    public void Rejects_unknown_or_empty_keys(params string[] keys) =>
        Assert.Throws<FormatException>(() => HotkeyChord.Parse(keys));
}
