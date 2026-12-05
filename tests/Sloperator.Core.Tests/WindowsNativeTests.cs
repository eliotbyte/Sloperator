#if WINDOWS
using Sloperator.Platform.Windows;
using Xunit;

namespace Sloperator.Core.Tests;

/// <summary>Native calls whose Windows entry point is used by the desktop chrome.</summary>
public class WindowsNativeTests
{
    [Fact]
    public void The_system_menu_post_message_call_resolves_without_a_window()
    {
        // A null handle and message zero are harmless, but the PostMessageW entry point must still resolve.
        var error = Record.Exception(() => Native.PostMessage(nint.Zero, 0, 0, 0));
        Assert.Null(error);
    }
}
#endif
