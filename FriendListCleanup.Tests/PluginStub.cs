using System;

namespace FriendListCleanup;

/// <summary>Stands in for the plugin's entry point, which needs Dalamud. Only the log is used by the code under test.</summary>
internal static class Plugin
{
    internal static readonly StubLog Log = new();

    internal sealed class StubLog
    {
        public void Information(string message) { }
        public void Warning(string message) { }
        public void Warning(Exception ex, string message) { }
    }
}
