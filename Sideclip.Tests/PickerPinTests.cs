using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sideclip.History;
using Sideclip.Picker;
using Sideclip.Tray;

namespace Sideclip.Tests;

public sealed class PickerPinTests
{
    private static void Sta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static object? Call(object instance, string name, params object?[] args) =>
        instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, args);

    private static string SourceRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory.Parent is not null && !File.Exists(Path.Combine(directory.FullName, "App.xaml.cs")))
                directory = directory.Parent;
            return directory.FullName;
        }
    }

    private static ClipEntry Text(string text, bool pinned = false)
    {
        var entry = new ClipEntry(text, false, "test.exe");
        entry.IsPinned = pinned;
        return entry;
    }

    private static string[] RowTexts(PickerWindow picker) =>
        ((ListBox)picker.FindName("List")!).Items.Cast<FrameworkElement>()
            .Select(row => ((ClipEntry)row.Tag).TryGetText() ?? "<image>").ToArray();

    private static bool HasPin(FrameworkElement row) =>
        ((Grid)row).Children.OfType<TextBlock>()
            .Any(block => block.Text == PickerPinRules.PinnedGlyph || block.Text == PickerPinRules.UnpinnedGlyph);

    [Fact]
    public void Sort_PutsPinnedFirst_AndKeepsStoreOrderInsideEachGroup()
    {
        var a = Text("a"); var b = Text("b"); var c = Text("c", pinned: true); var d = Text("d"); var e = Text("e", pinned: true);
        var sorted = PickerPinRules.Sort(new[] { a, b, c, d, e });
        Assert.Equal(new[] { c, e, a, b, d }, sorted);
    }

    [Fact]
    public void Secrets_CannotBePinned_ByRules_OrByTheChord()
    {
        var secret = new ClipEntry("hunter2-not-real", true, "test.exe");
        Assert.False(PickerPinRules.CanPin(secret));
        Assert.True(PickerPinRules.CanPin(Text("plain")));
        Assert.True(PickerKeyMapping.IsPinChord(Key.P, ModifierKeys.Control));
        Assert.False(PickerKeyMapping.IsPinChord(Key.P, ModifierKeys.None));
        Assert.False(PickerKeyMapping.IsPinChord(Key.P, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.False(PickerKeyMapping.IsPinChord(Key.P, ModifierKeys.Control | ModifierKeys.Windows));
        Assert.False(PickerKeyMapping.IsPinChord(Key.V, ModifierKeys.Control));
        Assert.Equal(PickerCommitAction.None, PickerKeyMapping.Resolve(Key.P, ModifierKeys.Control, Text("a"), true));
    }

    [Fact]
    public void OnlyPinnedClipsAskBeforeDelete()
    {
        Assert.True(PickerPinRules.NeedsDeleteConfirm(Text("a", pinned: true)));
        Assert.False(PickerPinRules.NeedsDeleteConfirm(Text("a")));
    }

    [Fact]
    public void Picker_ListsPinnedFirst_ShowsNoPinOnSecrets_AndMarksPinnedRows() => Sta(() =>
    {
        var plain1 = Text("plain-1"); var pinned = Text("pinned-1", pinned: true); var plain2 = Text("plain-2");
        var secret = new ClipEntry("hunter2-not-real", true, "test.exe");
        var picker = new PickerWindow(new[] { secret, plain1, pinned, plain2 }, IntPtr.Zero, (_, _) => { });
        Assert.Equal(new[] { "pinned-1", "hunter2-not-real", "plain-1", "plain-2" }, RowTexts(picker));
        var rows = ((ListBox)picker.FindName("List")!).Items.Cast<FrameworkElement>().ToArray();
        Assert.True(HasPin(rows[0]));
        Assert.False(HasPin(rows[1]), "no pin control on a secret row");
        Assert.True(HasPin(rows[2]));
        var pinGlyph = ((Grid)rows[0]).Children.OfType<TextBlock>().Single(b => b.Text == PickerPinRules.PinnedGlyph);
        var plainGlyph = ((Grid)rows[2]).Children.OfType<TextBlock>().Single(b => b.Text == PickerPinRules.UnpinnedGlyph);
        Assert.NotEqual(((System.Windows.Media.SolidColorBrush)pinGlyph.Foreground).Color,
            ((System.Windows.Media.SolidColorBrush)plainGlyph.Foreground).Color);
        picker.Close();
    });

    [Fact]
    public void TogglePin_PinsReordersKeepsSelectionAndRaisesPinChanged() => Sta(() =>
    {
        var a = Text("a"); var b = Text("b"); var c = Text("c");
        var picker = new PickerWindow(new[] { a, b, c }, IntPtr.Zero, (_, _) => { });
        var raised = new List<ClipEntry>();
        picker.PinChanged += raised.Add;
        var list = (ListBox)picker.FindName("List")!;
        list.SelectedIndex = 2; // c
        Call(picker, "TogglePin", c);
        Assert.True(c.IsPinned);
        Assert.Equal(new[] { "c", "a", "b" }, RowTexts(picker));
        Assert.Equal(0, list.SelectedIndex);
        Assert.Same(c, ((FrameworkElement)list.SelectedItem).Tag);
        Assert.Equal(new[] { c }, raised);

        Call(picker, "TogglePin", c); // unpin: back to its natural place
        Assert.False(c.IsPinned);
        Assert.Equal(new[] { "a", "b", "c" }, RowTexts(picker));
        Assert.Equal(2, list.SelectedIndex);
        picker.Close();
    });

    [Fact]
    public void TogglePin_IgnoresSecrets() => Sta(() =>
    {
        var secret = new ClipEntry("hunter2-not-real", true, "test.exe");
        var picker = new PickerWindow(new[] { secret }, IntPtr.Zero, (_, _) => { });
        var raised = 0;
        picker.PinChanged += _ => raised++;
        Call(picker, "TogglePin", secret);
        Assert.False(secret.IsPinned);
        Assert.Equal(0, raised);
        picker.Close();
    });

    [Fact]
    public void Delete_UnpinnedIsImmediate_PinnedAsksFirst() => Sta(() =>
    {
        var plain = Text("plain"); var pinned = Text("pinned", pinned: true);
        var picker = new PickerWindow(new[] { plain, pinned }, IntPtr.Zero, (_, _) => { });
        var deleted = new List<ClipEntry>();
        picker.Deleted += deleted.Add;
        var bar = (FrameworkElement)picker.FindName("DeleteConfirmBar")!;

        Call(picker, "RequestDelete", plain);
        Assert.Equal(new[] { plain }, deleted);
        Assert.Equal(Visibility.Collapsed, bar.Visibility);

        Call(picker, "RequestDelete", pinned);
        Assert.Equal(Visibility.Visible, bar.Visibility);
        Assert.Equal(new[] { plain }, deleted);                    // not deleted yet
        Assert.Equal(PickerPinRules.DeletePinnedPrompt, ((TextBlock)picker.FindName("DeleteConfirmText")!).Text);

        Call(picker, "CancelDeleteConfirm");                       // Keep
        Assert.Equal(Visibility.Collapsed, bar.Visibility);
        Assert.Equal(new[] { plain }, deleted);
        Assert.Equal(new[] { "pinned" }, RowTexts(picker));

        Call(picker, "RequestDelete", pinned);
        Call(picker, "ConfirmDelete");                              // Delete pinned clip
        Assert.Equal(new[] { plain, pinned }, deleted);
        Assert.Empty(RowTexts(picker));
        picker.Close();
    });

    [Fact]
    public void ClearInPicker_RaisesCleared_AndLeavesPinnedRows() => Sta(() =>
    {
        var picker = new PickerWindow(new[] { Text("x"), Text("p", pinned: true), Text("y") }, IntPtr.Zero, (_, _) => { });
        var cleared = 0;
        picker.Cleared += () => cleared++;
        Call(picker, "ClearAll");
        Assert.Equal(1, cleared);
        Assert.Equal(new[] { "p" }, RowTexts(picker));
        picker.Close();
    });

    [Fact]
    public void Labels_AreAsciiAndHonest()
    {
        Assert.Equal("Clear history (keeps pinned)", TrayMenuModel.ClearHistoryLabel);
        foreach (var text in new[]
        {
            TrayMenuModel.ClearHistoryLabel, PickerPinRules.PinLine, PickerPinRules.DeletePinnedPrompt,
            PickerPinRules.TipFor(Text("a")), PickerPinRules.TipFor(Text("a", pinned: true))
        })
        {
            Assert.True(PickerNoArmHelp.IsAscii(text), text);
            Assert.DoesNotContain("\u2026", text);
        }
        Assert.Equal(PickerPinRules.PinLine, PickerNoArmHelp.PinLine);
        Assert.Contains("Ctrl+P", PickerNoArmHelp.PinLine);
        var tray = File.ReadAllText(Path.Combine(SourceRoot, "Tray", "TrayService.cs"));
        Assert.Contains("TrayMenuModel.ClearHistoryLabel", tray);
        Assert.DoesNotContain("\"Clear history\"", tray);
        var xaml = File.ReadAllText(Path.Combine(SourceRoot, "Picker", "PickerWindow.xaml"));
        Assert.Contains("ToolTip=\"" + TrayMenuModel.ClearHistoryLabel + "\"", xaml);
        Assert.Contains("Sideclip 0.3.0", xaml); // visible version label is unchanged
    }

    [Fact]
    public void NewSources_AreAsciiOnly()
    {
        foreach (var file in new[] { "Picker\\PickerPinRules.cs", "Picker\\PickerWindow.xaml", "Picker\\PickerWindow.xaml.cs",
                                     "History\\ClipHistoryStore.cs", "History\\ClipEntry.cs", "History\\PersistedClip.cs" })
        {
            var text = File.ReadAllText(Path.Combine(SourceRoot, file));
            Assert.True(PickerNoArmHelp.IsAscii(text), file);
        }
    }

    [Fact]
    public void Wiring_UserFacingClearGoesThroughClearHistory_AndDeleteIsConfirmedByThePicker()
    {
        var app = File.ReadAllText(Path.Combine(SourceRoot, "App.xaml.cs"));
        Assert.Contains("_history?.ClearHistory();", app);
        Assert.DoesNotContain("_history?.ClearAll()", app);
        Assert.DoesNotContain("ClearNonSecrets", app);
        Assert.Contains("RemoveEntry(entry, confirmedPinnedDelete: true)", app);
        Assert.Contains("_picker.PinChanged +=", app);
    }
}
